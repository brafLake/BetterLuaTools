#Requires -Version 5.1
<#
    BetterLuaTools - elevated helper: installs the patched BetterSteamTools (hot-add) DLLs into
    Steam and disables the BST self-updater in opensteamtool.toml.

    Called by the app on launch (and from the Portable build) when the Steam folder does not yet
    match the bundled DLLs. Runs elevated (UAC) only when the Steam folder is not writable for the user.
    - Backs up the original OpenSteamTool.dll / dwmapi.dll / opensteamtool.toml to
      %APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original (persistent across app updates;
      used by restore-steam.ps1 on uninstall).
    - If a file did not exist in Steam, records an .absent marker so uninstall removes our copy.
    - Moves the xinput1_4.dll of another unlocker (SteamTools) to the same backup: two of them in one
      Steam do not work. The one that comes with BetterSteamTools starts our DLL and stays.
    - Never touches config\stplug-in, depotcache or the [lua] paths of an existing opensteamtool.toml.
    - Preserves the Steam launch mode (Big Picture vs desktop) when relaunching after the patch.
    Exit codes: 0 ok/already patched, 3 a game is running, 4 Steam not found, 1 other error.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PayloadDir,
    [string]$SteamDir = '',
    # The user's LuaToolsGui folder: with an administrator's password, APPDATA here is that account's.
    [string]$DataDir = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
# Started from PowerShell 7 (even through our app), its modules come first and Get-FileHash does not load.
$env:PSModulePath = "$PSHOME\Modules"
if (-not $DataDir) { $DataDir = Join-Path $env:APPDATA 'LuaToolsGui' }
$logPath = Join-Path $DataDir 'betterluatools.log'

function Write-Log([string]$Message) {
    try {
        $dir = Split-Path -Parent $logPath
        if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        $line = ('[{0}] [patch-steam] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message)
        Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8
    } catch { }
}

function Test-ReparsePoint([string]$Path) {
    return (Test-Path -LiteralPath $Path) -and
        (((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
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

# Ask explorer.exe (running as the normal desktop user) to start Steam, so an elevated relaunch
# cannot start Steam as administrator (elevated Steam ignores -gamepadui / breaks Big Picture).
function Start-SteamLikeUser([string]$SteamRoot, [bool]$BigPicture) {
    $explorer = Join-Path $env:SystemRoot 'explorer.exe'
    if ($BigPicture) {
        Start-Process -FilePath $explorer -ArgumentList 'steam://open/bigpicture'
    } else {
        Start-Process -FilePath $explorer -ArgumentList ('"' + (Join-Path $SteamRoot 'steam.exe') + '"')
    }
}

# Line-based editor for opensteamtool.toml: only the real `enabled` key inside the real [update]
# section is changed. Returns $true when the file did not exist and was created from scratch.
function Set-BstUpdateDisabled([string]$TomlPath) {
    $created = $false
    if (Test-Path -LiteralPath $TomlPath -PathType Leaf) {
        $body = [IO.File]::ReadAllText($TomlPath)
    } else {
        $created = $true
        $body = "[stats]`nenable_api = true`n`n[lua]`npaths = [`"config/stplug-in`"]`n"
    }
    $newline = if ($body -match "`r`n") { "`r`n" } else { "`n" }
    $lines = New-Object System.Collections.Generic.List[string]
    if ($body.Length -gt 0) {
        $raw = @($body -split "`r?`n")
        if ($raw.Count -gt 0 -and $raw[$raw.Count - 1] -eq '' -and $body.EndsWith("`n")) {
            if ($raw.Count -gt 1) { $raw = $raw[0..($raw.Count - 2)] } else { $raw = @() }
        }
        foreach ($l in $raw) { $lines.Add([string]$l) }
    }

    $headerRegex = [regex]'^\s*\[([^\[\]]+)\]\s*(#.*)?$'
    $start = -1
    $end = $lines.Count
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $m = $headerRegex.Match($lines[$i])
        if (-not $m.Success -and $lines[$i] -notmatch '^\s*\[\[') { continue } # [[table]] ends a section too
        if ($start -ge 0) { $end = $i; break }
        if ($m.Success -and $m.Groups[1].Value.Trim() -ieq 'update') { $start = $i }
    }

    if ($start -lt 0) {
        if ($lines.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace($lines[$lines.Count - 1])) { $lines.Add('') }
        $lines.Add('[update]')
        $lines.Add('enabled = false')
    } else {
        $keyRegex = [regex]'^(\s*)enabled\s*=\s*[^#]*(#.*)?$'
        $found = -1
        for ($i = $start + 1; $i -lt $end; $i++) {
            if ($keyRegex.IsMatch($lines[$i])) { $found = $i; break }
        }
        if ($found -ge 0) {
            $line = $lines[$found]
            $indent = ([regex]::Match($line, '^\s*')).Value
            $comment = ''
            $cm = [regex]::Match($line, '#.*$')
            if ($cm.Success) { $comment = ' ' + $cm.Value }
            $lines[$found] = $indent + 'enabled = false' + $comment
        } else {
            $lines.Insert($start + 1, 'enabled = false')
        }
    }

    $text = ($lines -join $newline)
    if ($lines.Count -gt 0) { $text += $newline }
    $dir = Split-Path -Parent $TomlPath
    if ($dir -and -not (Test-Path -LiteralPath $dir -PathType Container)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $tmp = Join-Path $dir ('.opensteamtool.toml.tmp-' + [guid]::NewGuid().ToString('N'))
    [IO.File]::WriteAllText($tmp, $text, (New-Object System.Text.UTF8Encoding($false)))
    try {
        if (Test-Path -LiteralPath $TomlPath -PathType Leaf) {
            try {
                [IO.File]::Replace($tmp, $TomlPath, $null)
            } catch {
                Copy-Item -LiteralPath $tmp -Destination $TomlPath -Force
                Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
            }
        } else {
            Move-Item -LiteralPath $tmp -Destination $TomlPath -Force
        }
    } catch {
        try { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue } catch { }
        throw
    }
    return $created
}

function Test-BstUpdateDisabled([string]$TomlPath) {
    if (-not (Test-Path -LiteralPath $TomlPath -PathType Leaf)) { return $false }
    try {
        $lines = @([IO.File]::ReadAllText($TomlPath) -split "`r?`n")
        $inUpdate = $false
        foreach ($line in $lines) {
            $m = [regex]::Match($line, '^\s*\[([^\[\]]+)\]\s*(#.*)?$')
            if ($m.Success) { $inUpdate = ($m.Groups[1].Value.Trim() -ieq 'update'); continue }
            if ($line -match '^\s*\[\[') { $inUpdate = $false; continue }
            if ($inUpdate -and $line -match '^\s*enabled\s*=\s*false(\s*#.*)?\s*$') { return $true }
        }
    } catch { }
    return $false
}

function Test-FileText([string]$Path, [string]$Text) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    return [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($Path)).Contains($Text)
}

# Any version of our build: the DLL already in Steam may be older or newer than this script.
function Test-OurDll([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    return [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($Path)) -cmatch 'v[0-9]+(\.[0-9]+)*-btl'
}

# Stage on the backup volume so replacement is atomic even when Steam is on another drive.
# Keep older, different loaders outside steam-bst-original, which uninstall removes.
function Save-OtherSteamLoader([string]$LoaderPath, [string]$BackupPath, [string]$ArchiveDir) {
    $stage = Join-Path (Split-Path -Parent $BackupPath) ('.xinput1_4.tmp-' + [guid]::NewGuid().ToString('N'))
    $saved = $false
    try {
        $sourceHash = (Get-FileHash -LiteralPath $LoaderPath -Algorithm SHA256).Hash
        [IO.File]::Copy($LoaderPath, $stage, $false)
        if ((Get-FileHash -LiteralPath $stage -Algorithm SHA256).Hash -ne $sourceHash) {
            throw 'xinput1_4.dll mudou durante a copia; arquivo original mantido.'
        }
        if (Test-Path -LiteralPath $BackupPath -PathType Leaf) {
            $oldHash = (Get-FileHash -LiteralPath $BackupPath -Algorithm SHA256).Hash
            if ($oldHash -ne $sourceHash) {
                $archive = Join-Path $ArchiveDir ('xinput1_4.previous-' + [guid]::NewGuid().ToString('N') + '.dll')
                [IO.File]::Replace($stage, $BackupPath, $archive)
                Write-Log "backup anterior de xinput1_4.dll preservado em $archive"
            }
        } else {
            [IO.File]::Move($stage, $BackupPath)
        }
        if ((Get-FileHash -LiteralPath $BackupPath -Algorithm SHA256).Hash -ne $sourceHash) {
            throw 'backup de xinput1_4.dll nao confirmado; arquivo original mantido.'
        }
        $saved = $true
        if ((Get-FileHash -LiteralPath $LoaderPath -Algorithm SHA256).Hash -ne $sourceHash) {
            throw 'xinput1_4.dll mudou antes da remocao; arquivo original mantido.'
        }
        Remove-Item -LiteralPath $LoaderPath -Force
    } finally {
        # Retain a staged copy on failure when no verified backup exists.
        if ($saved -and (Test-Path -LiteralPath $stage -PathType Leaf)) {
            Remove-Item -LiteralPath $stage -Force -ErrorAction SilentlyContinue
        }
    }
}

try {
    $payload = $PayloadDir.TrimEnd('\')
    $bstNames = @('OpenSteamTool.dll', 'dwmapi.dll')
    foreach ($n in $bstNames) {
        if (-not (Test-Path -LiteralPath (Join-Path $payload $n) -PathType Leaf)) {
            Write-Log "payload incompleto: falta $n em $payload"
            exit 2
        }
    }

    $steamRoot = Resolve-SteamInstallDir -Explicit $SteamDir
    if (-not $steamRoot) {
        Write-Log 'Steam nao encontrada; patch do BetterSteamTools pulado.'
        exit 4
    }

    $backupRoot = Join-Path $DataDir 'betterluatools-backup'
    $bstBackupDir = Join-Path $backupRoot 'steam-bst-original'
    if (Test-ReparsePoint $backupRoot) { Write-Log "backup e link/reparse point: $backupRoot"; exit 1 }

    # The originals go back only to the folder they came from. Backups from before this was recorded are
    # from the folder Windows has registered, the only one the app patched at the time.
    $originFile = Join-Path $bstBackupDir 'steam-dir.txt'
    if (Test-Path -LiteralPath $bstBackupDir -PathType Container) {
        $origin = ''
        if (Test-Path -LiteralPath $originFile -PathType Leaf) { $origin = [IO.File]::ReadAllText($originFile).Trim() }
        if (-not $origin) { $origin = Resolve-SteamInstallDir -Explicit '' }
        $moved = $origin -and -not (Test-Path -LiteralPath (Join-Path $origin 'steam.exe') -PathType Leaf)
        if ($moved) {
            # That Steam is gone, so it was moved here, our DLLs with it: the originals still belong to it.
            [IO.File]::WriteAllText($originFile, $steamRoot)
        } elseif ($origin -and ([IO.Path]::GetFullPath($origin) -ine [IO.Path]::GetFullPath($steamRoot))) {
            [IO.File]::WriteAllText($originFile, $origin)
            $aside = 'steam-bst-original-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
            Rename-Item -LiteralPath $bstBackupDir -NewName $aside
            Write-Log "o backup existente e de outra Steam ($origin); guardado em $aside"
        }
    }

    $tomlDst = Join-Path $steamRoot 'opensteamtool.toml'
    $needWork = $false
    foreach ($name in $bstNames) {
        $src = Join-Path $payload $name
        $dst = Join-Path $steamRoot $name
        $bak = Join-Path $bstBackupDir $name
        $srcHash = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
        if (Test-Path -LiteralPath $dst -PathType Leaf) {
            $dstHash = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash
            if ($dstHash -ne $srcHash) { $needWork = $true }
        } else {
            $needWork = $true
        }
        if (Test-Path -LiteralPath $bak -PathType Leaf) {
            $bakHash = (Get-FileHash -LiteralPath $bak -Algorithm SHA256).Hash
            # dwmapi.dll is the file of the original release, so there the backup may well be the same one.
            if ($bakHash -eq $srcHash -and (Test-OurDll $src)) {
                Write-Log "backup $bak corresponde ao DLL modificado; abortando para nao perder o original."
                exit 1
            }
        }
    }
    if ((Test-Path -LiteralPath $tomlDst -PathType Leaf) -and -not (Test-BstUpdateDisabled $tomlDst)) {
        if (((Get-Item -LiteralPath $tomlDst -Force).Attributes -band [IO.FileAttributes]::ReadOnly) -ne 0) {
            Write-Log "opensteamtool.toml esta somente leitura: $tomlDst"
            exit 1
        }
    }
    if (-not (Test-BstUpdateDisabled $tomlDst)) { $needWork = $true }
    $otherLoader = Join-Path $steamRoot 'xinput1_4.dll'
    $hasOther = (Test-Path -LiteralPath $otherLoader -PathType Leaf) -and -not (Test-FileText $otherLoader 'OpenSteamTool')
    if ($hasOther) { $needWork = $true }

    if (-not $needWork) {
        Write-Log 'BetterSteamTools ja esta atualizado na Steam; nada a fazer.'
        exit 0
    }

    New-Item -ItemType Directory -Force -Path $bstBackupDir | Out-Null
    [IO.File]::WriteAllText($originFile, $steamRoot)

    # The original LuaTools may have put a newer official build in since the backup: that one is what an
    # uninstall has to bring back.
    $steamDll = Join-Path $steamRoot 'OpenSteamTool.dll'
    $official = (Test-Path -LiteralPath $steamDll -PathType Leaf) -and -not (Test-OurDll $steamDll)
    if ($official) {
        foreach ($name in $bstNames) {
            $dst = Join-Path $steamRoot $name
            $bak = Join-Path $bstBackupDir $name
            if (-not (Test-Path -LiteralPath $dst -PathType Leaf) -or -not (Test-Path -LiteralPath $bak -PathType Leaf)) { continue }
            $bakHash = (Get-FileHash -LiteralPath $bak -Algorithm SHA256).Hash
            if ($bakHash -eq (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash) { continue }
            Move-Item -LiteralPath $bak -Destination (Join-Path $bstBackupDir ($name + '.preinstall-' + $bakHash)) -Force
            Copy-Item -LiteralPath $dst -Destination $bak -Force
            Write-Log "backup de $name atualizado para a versao oficial mais nova"
        }
    }

    # Back up originals (or record that the file was absent) BEFORE touching Steam.
    foreach ($name in $bstNames) {
        $src = Join-Path $payload $name
        $dst = Join-Path $steamRoot $name
        $bak = Join-Path $bstBackupDir $name
        $absentMarker = Join-Path $bstBackupDir ($name + '.absent')
        $modMarker = Join-Path $bstBackupDir ($name + '.preexisting-mod')
        $srcHash = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
        if (Test-Path -LiteralPath $dst -PathType Leaf) {
            $dstHash = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash
            if ($dstHash -eq $srcHash) {
                if (-not (Test-Path -LiteralPath $bak -PathType Leaf) -and -not (Test-Path -LiteralPath $absentMarker) -and -not (Test-Path -LiteralPath $modMarker)) {
                    [IO.File]::WriteAllText($modMarker, "file already matched the mod before BetterLuaTools patch`r`n")
                }
            } elseif (-not (Test-Path -LiteralPath $bak -PathType Leaf)) {
                # After an update the DLL here is our previous one: what was there before us is already on record.
                $recorded = (Test-Path -LiteralPath $absentMarker) -or (Test-Path -LiteralPath $modMarker)
                if (-not ($recorded -and (Test-OurDll $dst))) {
                    Copy-Item -LiteralPath $dst -Destination $bak -Force
                    Write-Log "backup de $name original salvo em $bak"
                }
            } else {
                $bakHash = (Get-FileHash -LiteralPath $bak -Algorithm SHA256).Hash
                if ($dstHash -ne $bakHash) {
                    $snap = Join-Path $bstBackupDir ($name + '.preinstall-' + $dstHash)
                    if (-not (Test-Path -LiteralPath $snap)) { Copy-Item -LiteralPath $dst -Destination $snap -Force }
                }
            }
        } else {
            if (-not (Test-Path -LiteralPath $bak -PathType Leaf)) {
                [IO.File]::WriteAllText($absentMarker, "original file was absent`r`n")
            }
        }
    }

    $tomlBak = Join-Path $bstBackupDir 'opensteamtool.toml'
    $tomlCreatedMarker = Join-Path $bstBackupDir 'opensteamtool.toml.created'
    $tomlExisted = Test-Path -LiteralPath $tomlDst -PathType Leaf
    if ($tomlExisted -and -not (Test-Path -LiteralPath $tomlBak -PathType Leaf) -and -not (Test-Path -LiteralPath $tomlCreatedMarker -PathType Leaf)) {
        Copy-Item -LiteralPath $tomlDst -Destination $tomlBak -Force
        Write-Log "backup de opensteamtool.toml salvo em $tomlBak"
    }

    $wasRunning = @(Get-Process -Name 'steam' -ErrorAction SilentlyContinue).Count -gt 0
    $bigPicture = $false
    if ($wasRunning) {
        $runningApp = Get-RunningSteamAppId
        if ($runningApp -ne 0 -and -not $Force) {
            Write-Log "ha um jogo aberto na Steam (AppID $runningApp); patch adiado."
            exit 3
        }
        $bigPicture = Get-SteamBigPictureMode
    }
    $stopped = $false
    try {
        if ($wasRunning) {
            Write-Log 'fechando a Steam para aplicar o BetterSteamTools...'
            Stop-SteamProcesses -SteamRoot $steamRoot
            $stopped = $true
        }
        # Both DLLs or neither: one held by an antivirus must not leave a mixed pair in Steam.
        foreach ($name in $bstNames) {
            $dst = Join-Path $steamRoot $name
            if (Test-Path -LiteralPath $dst -PathType Leaf) {
                # A read-only attribute is not a lock: it is cleared, as Copy-Item -Force always did.
                $item = Get-Item -LiteralPath $dst -Force
                if ($item.IsReadOnly) { $item.IsReadOnly = $false }
                [IO.File]::Open($dst, 'Open', 'ReadWrite', 'None').Dispose()
            }
        }
        foreach ($name in $bstNames) {
            Copy-Item -LiteralPath (Join-Path $payload $name) -Destination (Join-Path $steamRoot $name) -Force
        }
        if ($hasOther) {
            $aside = Join-Path $bstBackupDir 'xinput1_4.dll'
            Save-OtherSteamLoader -LoaderPath $otherLoader -BackupPath $aside -ArchiveDir $backupRoot
            Write-Log 'xinput1_4.dll de outro desbloqueador (SteamTools) guardado no backup'
        }
        $createdNow = Set-BstUpdateDisabled -TomlPath $tomlDst
        if ($createdNow) {
            [IO.File]::WriteAllText($tomlCreatedMarker, "created by BetterLuaTools`r`n")
        }
        foreach ($name in $bstNames) {
            Get-ChildItem -LiteralPath $steamRoot -Filter ($name + '.old*') -File -Force -ErrorAction SilentlyContinue |
                ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue }
        }
        Write-Log "BetterSteamTools aplicado em $steamRoot (dlls + opensteamtool.toml)"
    } finally {
        if ($stopped) {
            Start-Sleep -Seconds 3
            try { Start-SteamLikeUser -SteamRoot $steamRoot -BigPicture $bigPicture } catch { Write-Log "falha ao relancar Steam: $($_.Exception.Message)" }
            if ($bigPicture) { Write-Log 'Steam reiniciada no Big Picture.' } else { Write-Log 'Steam reiniciada.' }
        }
    }
    exit 0
} catch {
    Write-Log ("erro: " + $_.Exception.Message)
    exit 1
}
