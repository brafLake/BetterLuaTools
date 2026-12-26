#Requires -Version 5.1
<#
    BetterLuaTools - elevated helper: restores the original Steam files saved by patch-steam.ps1.
    Runs when BetterLuaTools is uninstalled (Velopack uninstall hook) so the Steam folder is left
    as it was:
      - OpenSteamTool.dll / dwmapi.dll: restored from backup, or removed when the original was absent.
      - opensteamtool.toml: restored from backup, or removed when BetterLuaTools created it.
    Stops Steam before restoring and relaunches it afterwards in the same mode (Big Picture vs
    desktop) if it was running. Backup directory is removed on success.
    Exit codes: 0 ok/nothing to do, 3 a game is running, 4 Steam not found, 1 error.
#>
[CmdletBinding()]
param(
    [string]$BackupDir = '',
    [string]$LogPath = '',
    [string]$SteamDir = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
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
        if ($v -is [int] -or $v -is [long]) { return [long]$v }
    } catch { }
    return 0
}

function Get-SteamBigPictureMode {
    try {
        $procs = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='steam.exe'" -ErrorAction Stop)
        foreach ($p in $procs) {
            if ($p.CommandLine -and $p.CommandLine -match '(?i)-gamepadui|-bigpicture|-tenfoot') { return $true }
        }
    } catch { }
    return $false
}

function Stop-SteamProcesses([string]$SteamRoot) {
    $steamExe = Join-Path $SteamRoot 'steam.exe'
    try { Start-Process -FilePath $steamExe -ArgumentList '-shutdown' -WorkingDirectory $SteamRoot -Wait } catch { }
    for ($i = 0; $i -lt 40; $i++) {
        if (-not @(Get-Process -Name 'steam' -ErrorAction SilentlyContinue).Count) { break }
        Start-Sleep -Milliseconds 500
    }
    foreach ($pn in @('steam', 'steamwebhelper')) {
        Get-Process -Name $pn -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill() } catch { } }
    }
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

try {
    if (-not (Test-Path -LiteralPath $BackupDir -PathType Container)) {
        Write-Log 'nenhum backup do BetterSteamTools encontrado; nada a restaurar na Steam.'
        exit 0
    }
    $bstNames = @('OpenSteamTool.dll', 'dwmapi.dll')
    $marks = @('opensteamtool.toml', 'opensteamtool.toml.created')
    foreach ($name in $bstNames) { $marks += $name; $marks += ($name + '.absent') }
    $hasState = $false
    foreach ($m in $marks) { if (Test-Path -LiteralPath (Join-Path $BackupDir $m) -PathType Leaf) { $hasState = $true; break } }
    if (-not $hasState) {
        try { Remove-Item -LiteralPath $BackupDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
        Write-Log 'backup do BetterSteamTools vazio; nada a restaurar.'
        exit 0
    }

    # Back to the folder the files came from, whatever Windows has registered now.
    $originFile = Join-Path $BackupDir 'steam-dir.txt'
    if (-not $SteamDir -and (Test-Path -LiteralPath $originFile -PathType Leaf)) {
        $SteamDir = [IO.File]::ReadAllText($originFile).Trim()
    }
    $steamRoot = Resolve-SteamInstallDir -Explicit $SteamDir
    if (-not $steamRoot) {
        Write-Log 'Steam nao encontrada para restaurar o BetterSteamTools.'
        exit 4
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
        foreach ($name in $bstNames) {
            $dst = Join-Path $steamRoot $name
            $bak = Join-Path $BackupDir $name
            $absent = Join-Path $BackupDir ($name + '.absent')
            if (Test-Path -LiteralPath $bak -PathType Leaf) {
                Copy-Item -LiteralPath $bak -Destination $dst -Force
                Write-Log "$name original restaurado."
            } elseif (Test-Path -LiteralPath $absent -PathType Leaf) {
                if (Test-Path -LiteralPath $dst -PathType Leaf) { Remove-Item -LiteralPath $dst -Force }
                Write-Log "$name removido (nao existia antes do BetterLuaTools)."
            }
        }
        $tomlDst = Join-Path $steamRoot 'opensteamtool.toml'
        $tomlBak = Join-Path $BackupDir 'opensteamtool.toml'
        $tomlCreated = Join-Path $BackupDir 'opensteamtool.toml.created'
        if (Test-Path -LiteralPath $tomlCreated -PathType Leaf) {
            if (Test-Path -LiteralPath $tomlDst -PathType Leaf) { Remove-Item -LiteralPath $tomlDst -Force }
            Write-Log 'opensteamtool.toml removido (criado pelo BetterLuaTools).'
        } elseif (Test-Path -LiteralPath $tomlBak -PathType Leaf) {
            Copy-Item -LiteralPath $tomlBak -Destination $tomlDst -Force
            Write-Log 'opensteamtool.toml original restaurado.'
        }
        foreach ($name in ($bstNames + @('opensteamtool.toml'))) {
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