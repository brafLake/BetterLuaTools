#Requires -Version 5.1
<#
    BetterLuaTools - elevated helper: restores the original Steam files saved by patch-steam.ps1.
    Runs when BetterLuaTools is uninstalled (Velopack uninstall hook) so the Steam folder is left
    as it was:
      - OpenSteamTool.dll / dwmapi.dll: restored from backup, or removed when the original was absent. Left
        alone when somebody already put another build over ours.
      - xinput1_4.dll of another unlocker: put back.
      - with -PluginDir, the store plugin's loader and the debug-port marker in that Steam: removed.
      - opensteamtool.toml: only our own change ([update] enabled) is undone; what the person wrote in it
        since then stays. Removed when BetterLuaTools created it and nobody changed it.
    The games (config\stplug-in, depotcache) are never touched.
    With a game open it waits for the game to close, up to -WaitMinutes.
    Stops Steam before restoring and relaunches it afterwards in the same mode (Big Picture vs
    desktop) if it was running. Backup directory is removed on success.
    Exit codes: 0 ok/nothing to do, 3 a game is running, 4 Steam not found, 1 error.
#>
[CmdletBinding()]
param(
    [string]$BackupDir = '',
    [string]$LogPath = '',
    [string]$SteamDir = '',
    # The uninstalled program. If it is there after waiting for a game, it was installed again.
    [string]$AppExe = '',
    # The Steam folder whose plugin loader goes as well, when no other LuaTools is left to use it.
    [string]$PluginDir = '',
    [int]$WaitMinutes = 240,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
# Started from PowerShell 7 (even through our app), its modules come first and Get-FileHash does not load.
$env:PSModulePath = "$PSHOME\Modules"
if (-not $LogPath) { $LogPath = Join-Path $env:APPDATA 'LuaToolsGui\betterluatools.log' }
if (-not $BackupDir) { $BackupDir = Join-Path $env:APPDATA 'LuaToolsGui\betterluatools-backup\steam-bst-original' }

function Write-Log([string]$Message) {
    try {
        $dir = Split-Path -Parent $LogPath
        if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        $line = ('[{0}] [restore-steam] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message)
        Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
    } catch { }
}

function Resolve-SteamInstallDir([string]$Explicit) {
    if ($Explicit) {
        $p = $Explicit.TrimEnd('\')
        if (-not (Test-Path -LiteralPath (Join-Path $p 'steam.exe') -PathType Leaf)) { return '' }
        return $p
    }
    $candidates = New-Object System.Collections.Generic.List[string]
    try {
        $p = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction Stop).SteamPath
        if ($p) { $candidates.Add($p) }
    } catch { }
    try {
        $p = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam' -Name InstallPath -ErrorAction Stop).InstallPath
        if ($p) { $candidates.Add($p) }
    } catch { }
    try {
        $p = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Valve\Steam' -Name InstallPath -ErrorAction Stop).InstallPath
        if ($p) { $candidates.Add($p) }
    } catch { }
    $candidates.Add('C:\Program Files (x86)\Steam')
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath (Join-Path $c 'steam.exe') -PathType Leaf)) { return $c.TrimEnd('\') }
    }
    return ''
}

function Get-RunningSteamAppId {
    try {
        $v = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Valve\Steam' -Name RunningAppID -ErrorAction Stop).RunningAppID
        if (($v -is [int] -or $v -is [long]) -and $v -ne 0) { return [long]$v }
    } catch { }
    # A game with an online fix tells Steam it is Spacewar (480), and the value goes back to 0 while it is still
    # open. Steam's overlay runs next to every game, that one included.
    if (@(Get-Process -Name 'gameoverlayui64', 'gameoverlayui' -ErrorAction SilentlyContinue).Count) { return 480 }
    return 0
}

function Get-SteamBigPictureMode {
    # Its window, as Steam itself lists it. The command line only tells how Steam was started.
    try {
        $pages = (Invoke-WebRequest -Uri 'http://127.0.0.1:8080/json' -UseBasicParsing -TimeoutSec 3).Content
        if ($pages -match 'SharedJSContext') { return ($pages -match 'Valve(%20| )Steam(%20| )Gamepad') }
    } catch { }
    try {
        $procs = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='steam.exe'" -ErrorAction Stop)
        foreach ($p in $procs) {
            if ($p.CommandLine -and $p.CommandLine -match '(?i)-gamepadui|-bigpicture|-tenfoot|open/bigpicture') { return $true }
        }
    } catch { }
    return $false
}

# Steam updates itself when it opens, its Windows service included. Closed right then, the service stays half
# updated and Steam asks for maintenance. The same rules as SteamCloser.cs in the app.
function Wait-SteamSettled {
    $row = 0
    for ($i = 0; $i -lt 120 -and $row -lt 6; $i++) {
        $steam = @(Get-Process -Name 'steam' -ErrorAction SilentlyContinue)
        if (-not $steam.Count) { return }
        $since = $null
        try { $since = ($steam | Sort-Object StartTime | Select-Object -First 1).StartTime } catch { }
        if (-not $since -or ((Get-Date) - $since).TotalSeconds -gt 120) { return }
        $service = Get-Service -Name 'Steam Client Service' -ErrorAction SilentlyContinue
        $ready = @(Get-Process -Name 'steamwebhelper' -ErrorAction SilentlyContinue).Count -and
            (-not $service -or $service.Status -eq 'Running')
        if ($ready) { $row++ } else { $row = 0 }
        Start-Sleep -Milliseconds 500
    }
}

function Wait-SteamServiceStopped {
    for ($i = 0; $i -lt 16; $i++) {
        $service = Get-Service -Name 'Steam Client Service' -ErrorAction SilentlyContinue
        if (-not $service -or $service.Status -eq 'Stopped') { return }
        Start-Sleep -Milliseconds 500
    }
}

function Stop-SteamProcesses([string]$SteamRoot) {
    Wait-SteamSettled
    $steamExe = Join-Path $SteamRoot 'steam.exe'
    try { Start-Process -FilePath $steamExe -ArgumentList '-shutdown' -WorkingDirectory $SteamRoot -Wait } catch { }
    for ($i = 0; $i -lt 40; $i++) {
        if (-not @(Get-Process -Name 'steam' -ErrorAction SilentlyContinue).Count) { break }
        Start-Sleep -Milliseconds 500
    }
    foreach ($pn in @('steam', 'steamwebhelper')) {
        Get-Process -Name $pn -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill() } catch { } }
    }
    Wait-SteamServiceStopped
    Start-Sleep -Milliseconds 1200
}

# explorer.exe runs as the normal desktop user, so Steam is not started elevated as well.
function Start-SteamLikeUser([string]$SteamRoot, [bool]$BigPicture) {
    $explorer = Join-Path $env:SystemRoot 'explorer.exe'
    if ($BigPicture) {
        Start-Process -FilePath $explorer -ArgumentList 'steam://open/bigpicture'
    } else {
        Start-Process -FilePath $explorer -ArgumentList ('"' + (Join-Path $SteamRoot 'steam.exe') + '"')
    }
}

# Any version of our build: the DLL in Steam may be older or newer than this script.
function Test-OurDll([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    return [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($Path)) -cmatch 'v[0-9]+(\.[0-9]+)*-btl'
}

# Where [update] and its `enabled` line are; -1 when missing.
function Find-UpdateEnabled([string[]]$Lines) {
    $found = @{ Header = -1; Enabled = -1; End = $Lines.Count }
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        $m = [regex]::Match($Lines[$i], '^\s*\[([^\[\]]+)\]\s*(#.*)?$')
        if ($m.Success -or $Lines[$i] -match '^\s*\[\[') {
            if ($found.Header -ge 0) { $found.End = $i; break }
            if ($m.Success -and $m.Groups[1].Value.Trim() -ieq 'update') { $found.Header = $i }
        } elseif ($found.Header -ge 0 -and $found.Enabled -lt 0 -and $Lines[$i] -match '^\s*enabled\s*=') { $found.Enabled = $i }
    }
    return $found
}

# The current file with [update] enabled as it was in $Before ('' when there was no file).
function Undo-UpdateDisabled([string]$Now, [string]$Before) {
    $newline = if ($Now -match "`r`n") { "`r`n" } else { "`n" }
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($l in @($Now -split "`r?`n")) { $lines.Add([string]$l) }
    $here = Find-UpdateEnabled $lines.ToArray()
    if ($here.Enabled -lt 0) { return $Now }
    $old = @($Before -split "`r?`n")
    $was = Find-UpdateEnabled $old
    if ($was.Enabled -ge 0) {
        $lines[$here.Enabled] = $old[$was.Enabled]
        return ($lines -join $newline)
    }
    $lines.RemoveAt($here.Enabled)
    if ($was.Header -lt 0) {
        $rest = @(for ($i = $here.Header + 1; $i -lt $here.End - 1; $i++) { if ($lines[$i].Trim()) { $lines[$i] } })
        if ($rest.Count -eq 0) {
            $lines.RemoveAt($here.Header)
            if ($here.Header -gt 0 -and -not $lines[$here.Header - 1].Trim()) { $lines.RemoveAt($here.Header - 1) }
        }
    }
    return ($lines -join $newline)
}

try {
    $hasBackup = Test-Path -LiteralPath $BackupDir -PathType Container
    if (-not $hasBackup -and -not $PluginDir) {
        Write-Log 'nenhum backup do BetterSteamTools encontrado; nada a restaurar na Steam.'
        exit 0
    }
    $bstNames = @('OpenSteamTool.dll', 'dwmapi.dll')
    $marks = @('opensteamtool.toml', 'opensteamtool.toml.created')
    foreach ($name in ($bstNames + @('xinput1_4.dll'))) { $marks += $name; $marks += ($name + '.absent') }
    $hasState = $false
    foreach ($m in $marks) { if (Test-Path -LiteralPath (Join-Path $BackupDir $m) -PathType Leaf) { $hasState = $true; break } }
    if (-not $hasState -and $hasBackup) {
        try { Remove-Item -LiteralPath $BackupDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
        Write-Log 'backup do BetterSteamTools vazio; nada a restaurar.'
    }
    if (-not $hasState) {
        if (-not $PluginDir) { exit 0 }
        $SteamDir = $PluginDir
    }

    # Back to the folder the files came from, whatever Windows has registered now.
    $originFile = Join-Path $BackupDir 'steam-dir.txt'
    $recorded = $false
    if (-not $SteamDir -and (Test-Path -LiteralPath $originFile -PathType Leaf)) {
        $SteamDir = [IO.File]::ReadAllText($originFile).Trim()
        $recorded = $true
    }
    $steamRoot = Resolve-SteamInstallDir -Explicit $SteamDir
    # The recorded folder has no Steam any more: it was moved, our DLLs with it. patch-steam.ps1 only rewrites
    # the record when it has something to patch, so a moved Steam may never have been recorded.
    if (-not $steamRoot -and $recorded) {
        $found = Resolve-SteamInstallDir -Explicit ''
        if ($found -and (Test-OurDll (Join-Path $found 'OpenSteamTool.dll'))) { $steamRoot = $found }
    }
    if (-not $steamRoot) {
        Write-Log 'Steam nao encontrada para restaurar o BetterSteamTools.'
        exit 4
    }

    # Nothing comes back to finish this later, so with a game open wait for it.
    $limit = (Get-Date).AddMinutes($WaitMinutes)
    $waited = $false
    while (-not $Force -and (Get-Date) -lt $limit -and @(Get-Process -Name 'steam' -ErrorAction SilentlyContinue).Count -gt 0 -and (Get-RunningSteamAppId) -ne 0) {
        if (-not $waited) { Write-Log 'ha um jogo aberto na Steam; esperando ele fechar para restaurar.'; $waited = $true }
        Start-Sleep -Seconds 15
    }
    if ($waited -and $AppExe -and (Test-Path -LiteralPath $AppExe -PathType Leaf)) {
        Write-Log 'o BetterLuaTools foi instalado de novo; nada a restaurar.'
        exit 0
    }

    $wasRunning = @(Get-Process -Name 'steam' -ErrorAction SilentlyContinue).Count -gt 0
    $bigPicture = $false
    if ($wasRunning) {
        $runningApp = Get-RunningSteamAppId
        if ($runningApp -ne 0 -and -not $Force) {
            Write-Log "ha um jogo aberto na Steam (AppID $runningApp); restauracao adiada (backup mantido em $BackupDir)."
            exit 3
        }
        $bigPicture = Get-SteamBigPictureMode
    }
    $stopped = $false
    try {
        if ($wasRunning) {
            Write-Log 'fechando a Steam para restaurar o BetterSteamTools...'
            Stop-SteamProcesses -SteamRoot $steamRoot
            $stopped = $true
        }
        $steamDll = Join-Path $steamRoot 'OpenSteamTool.dll'
        if ((Test-Path -LiteralPath $steamDll -PathType Leaf) -and -not (Test-OurDll $steamDll)) {
            Write-Log 'a Steam ja tem outra versao do BetterSteamTools; os DLLs ficam como estao.'
            $bstNames = @()
        }
        foreach ($name in $bstNames) {
            $dst = Join-Path $steamRoot $name
            $bak = Join-Path $BackupDir $name
            $absent = Join-Path $BackupDir ($name + '.absent')
            # Up to 1.0.4 an update saved our own previous DLL as "the original" of a file that never existed.
            $ownCopy = (Test-Path -LiteralPath $absent -PathType Leaf) -and (Test-OurDll $bak)
            if ((Test-Path -LiteralPath $bak -PathType Leaf) -and -not $ownCopy) {
                Copy-Item -LiteralPath $bak -Destination $dst -Force
                Write-Log "$name original restaurado."
            } elseif (Test-Path -LiteralPath $absent -PathType Leaf) {
                if (Test-Path -LiteralPath $dst -PathType Leaf) { Remove-Item -LiteralPath $dst -Force }
                Write-Log "$name removido (nao existia antes do BetterLuaTools)."
            }
        }
        $loader = Join-Path $steamRoot 'xinput1_4.dll'
        $loaderBak = Join-Path $BackupDir 'xinput1_4.dll'
        if ((Test-Path -LiteralPath $loaderBak -PathType Leaf) -and -not (Test-Path -LiteralPath $loader)) {
            Copy-Item -LiteralPath $loaderBak -Destination $loader
            Write-Log 'xinput1_4.dll restaurado.'
        }
        $tomlDst = Join-Path $steamRoot 'opensteamtool.toml'
        $tomlBak = Join-Path $BackupDir 'opensteamtool.toml'
        $tomlCreated = Join-Path $BackupDir 'opensteamtool.toml.created'
        $created = Test-Path -LiteralPath $tomlCreated -PathType Leaf
        $before = ''
        if (-not $created -and (Test-Path -LiteralPath $tomlBak -PathType Leaf)) { $before = [IO.File]::ReadAllText($tomlBak) }
        if (Test-Path -LiteralPath $tomlDst -PathType Leaf) {
            $now = [IO.File]::ReadAllText($tomlDst)
            $clean = Undo-UpdateDisabled $now $before
            $ours = "[stats]`nenable_api = true`n`n[lua]`npaths = [`"config/stplug-in`"]"
            if ($created -and ($clean -replace "`r", '').Trim() -eq $ours) {
                Remove-Item -LiteralPath $tomlDst -Force
                Write-Log 'opensteamtool.toml removido (criado pelo BetterLuaTools).'
            } elseif ($before -and $clean -eq $before) {
                Copy-Item -LiteralPath $tomlBak -Destination $tomlDst -Force
                Write-Log 'opensteamtool.toml original restaurado.'
            } elseif ($created -or $before) {
                [IO.File]::WriteAllText($tomlDst, $clean, (New-Object System.Text.UTF8Encoding($false)))
                Write-Log 'opensteamtool.toml mantido com as mudancas da pessoa; so a nossa foi desfeita.'
            }
        } elseif ($before) {
            Copy-Item -LiteralPath $tomlBak -Destination $tomlDst -Force
            Write-Log 'opensteamtool.toml original restaurado.'
        }
        if ($PluginDir) {
            foreach ($name in @('winmm.dll', 'winmm_real.dll')) {
                $file = Join-Path $PluginDir $name
                if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file -Force }
            }
            # A junction to nowhere: deleting it without recursion removes only the link.
            $marker = Join-Path $PluginDir '.cef-enable-remote-debugging'
            if (Test-Path -LiteralPath $marker) { try { [IO.Directory]::Delete($marker) } catch { Write-Log "marcador nao removido: $($_.Exception.Message)" } }
            Write-Log 'plugin da loja removido da Steam.'
        }
        foreach ($name in $bstNames) {
            Get-ChildItem -LiteralPath $steamRoot -Filter ($name + '.old*') -File -Force -ErrorAction SilentlyContinue |
                ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue }
        }
        try { Remove-Item -LiteralPath $BackupDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
        Write-Log 'BetterSteamTools restaurado na Steam.'
    } finally {
        if ($stopped) {
            Start-Sleep -Seconds 3
            try { Start-SteamLikeUser -SteamRoot $steamRoot -BigPicture $bigPicture } catch { Write-Log "falha ao relancar Steam: $($_.Exception.Message)" }
            Write-Log 'Steam reiniciada.'
        }
    }
    exit 0
} catch {
    Write-Log ("erro: " + $_.Exception.Message)
    exit 1
}