#Requires -Version 5.1
<#
    BetterLuaTools - uninstaller
    - Restores the original LuaTools.dll saved by install.ps1 (if the backup exists; otherwise the
      installed DLL is left alone and the rest is still removed)
    - Removes %APPDATA%\LuaToolsGui\bpm-mod (modded frontends)
    - Restores the original Steam files (OpenSteamTool.dll, dwmapi.dll, opensteamtool.toml)
      from backup\steam-bst-original and relaunches Steam when it was open (preserving Big Picture
      when it was running with -gamepadui); if a step fails after Steam was closed, it is relaunched
    - Restarts the LuaTools tray app
    - -Force restores over independently changed files, preserving a .preuninstall-<hash> copy first
#>
[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$SkipSteamTools,
    [string]$SteamDir = ''
)

$ErrorActionPreference = 'Stop'
$proj = Split-Path -Parent $MyInvocation.MyCommand.Path
$backupDir = Join-Path $proj 'backup'
$backupDll = Join-Path $backupDir 'LuaTools.dll.original'
$current = Join-Path $env:LOCALAPPDATA 'LuaTools\current'
$dllDst = Join-Path $current 'LuaTools.dll'
$exe = Join-Path $current 'LuaTools.exe'
$modDir = Join-Path $env:APPDATA 'LuaToolsGui\bpm-mod'
$sourceDll = Join-Path $proj 'build\LuaTools.dll'

# ── helpers ─────────────────────────────────────────────────────────────────────
function Test-ReparsePoint([string]$Path) {
    return (Test-Path -LiteralPath $Path) -and
        (((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
}

# Relaunch LuaTools/Steam as the normal desktop user when this script runs elevated (uninstall from
# BetterLuaTools Setup.exe). explorer.exe runs as the normal desktop shell, so asking it to open the
# program/URL starts the child at medium integrity (see install.ps1). Falls back to Start-Process.
function Start-ProcessLikeUser {
    param([string]$FilePath, [string]$Arguments = '', [string]$WorkingDirectory = '')
    if (-not $WorkingDirectory) { $WorkingDirectory = Split-Path -Parent $FilePath }
    if (-not $env:BETTERLUATOOLS_TEST) {
        $elevated = $false
        try {
            $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
            $elevated = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        } catch { }
        if ($elevated) {
            try {
                $explorer = Join-Path $env:SystemRoot 'explorer.exe'
                if ([IO.Path]::GetFileName($FilePath) -ieq 'steam.exe') {
                    if ($Arguments -match '-gamepadui') {
                        Start-Process -FilePath $explorer -ArgumentList 'steam://open/bigpicture'
                    } else {
                        Start-Process -FilePath $explorer -ArgumentList ('"' + $FilePath + '"')
                    }
                } else {
                    Start-Process -FilePath $explorer -ArgumentList ('"' + $FilePath + '"')
                }
                return
            } catch { }
        }
    }
    $o = @{ FilePath = $FilePath; WorkingDirectory = $WorkingDirectory }
    if ($Arguments) { $o.ArgumentList = $Arguments }
    Start-Process @o
}

function Resolve-SteamInstallDir {
    param([string]$Explicit)
    if ($Explicit) {
        $p = $Explicit.TrimEnd('\')
        if (-not (Test-Path -LiteralPath (Join-Path $p 'steam.exe') -PathType Leaf)) {
            throw "-SteamDir invalido: steam.exe nao encontrado em $p"
        }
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

function Get-SteamRelaunchArgs {
    # Preserve the mode Steam was running in: -gamepadui when it was in Big Picture.
    try {
        $procs = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='steam.exe'" -ErrorAction Stop)
        foreach ($p in $procs) {
            if ($p.CommandLine -and $p.CommandLine -match '(?i)-gamepadui|-bigpicture|-tenfoot') { return '-gamepadui' }
        }
    } catch { }
    return ''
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

function Save-Snapshot([string]$Path, [string]$DestinationDir, [string]$Prefix, [string]$Hash) {
    $snap = Join-Path $DestinationDir ($Prefix + '.preuninstall-' + $Hash)
    if (-not (Test-Path -LiteralPath $snap)) {
        Copy-Item -LiteralPath $Path -Destination $snap
        Write-Warning "Arquivo independente preservado em $snap antes de restaurar."
    }
}

# ── 1. Pre-flight: validate everything BEFORE touching LuaTools or Steam ────────
if ((Test-Path -LiteralPath $modDir) -and (Test-ReparsePoint $modDir)) {
    throw "A pasta do mod e um link ou ponto de nova analise: $modDir"
}
$modFiles = @((Join-Path $modDir 'luatools.js'), (Join-Path $modDir 'luatools-bpm.js'))
foreach ($file in $modFiles) {
    if ((Test-Path -LiteralPath $file) -and -not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "O caminho do frontend nao e um arquivo: $file"
    }
}

$haveBackup = Test-Path -LiteralPath $backupDll -PathType Leaf
$haveExe = Test-Path -LiteralPath $exe -PathType Leaf
$haveDst = Test-Path -LiteralPath $dllDst -PathType Leaf
$backupHash = $null
$currentHash = $null
$sourceHash = $null
if ($haveBackup) {
    $backupHash = (Get-FileHash -LiteralPath $backupDll -Algorithm SHA256).Hash
    if ((Test-Path -LiteralPath $sourceDll -PathType Leaf) -and
        $backupHash -eq (Get-FileHash -LiteralPath $sourceDll -Algorithm SHA256).Hash) {
        throw 'O backup corresponde ao DLL modificado. Restaure um backup original antes de desinstalar.'
    }
    if ((Test-Path -LiteralPath $sourceDll -PathType Leaf)) {
        $sourceHash = (Get-FileHash -LiteralPath $sourceDll -Algorithm SHA256).Hash
    }
    if ($haveDst) {
        $currentHash = (Get-FileHash -LiteralPath $dllDst -Algorithm SHA256).Hash
        if ($currentHash -ne $backupHash -and $currentHash -ne $sourceHash -and -not $Force) {
            throw 'O DLL atual difere do mod e do backup. Verifique a versao instalada antes de usar -Force.'
        }
    }
} else {
    Write-Warning "Backup do DLL original nao encontrado em $backupDll; o LuaTools.dll atual nao sera alterado."
}
if (-not $haveExe) {
    Write-Warning "LuaTools.exe nao encontrado em $exe; o app nao sera encerrado nem reiniciado."
}

$bstBackupDir = Join-Path $backupDir 'steam-bst-original'
$bstNames = @('OpenSteamTool.dll', 'dwmapi.dll')
$tomlCreatedMarkerName = 'opensteamtool.toml.created'
$steamRoot = ''
$steamWasRunning = $false
if (-not $SkipSteamTools) {
    $bstHasAnyBackup = (Test-Path -LiteralPath $bstBackupDir -PathType Container) -and
        (@($bstNames | Where-Object { Test-Path -LiteralPath (Join-Path $bstBackupDir $_) -PathType Leaf }).Count -gt 0)
    if (-not $bstHasAnyBackup) {
        Write-Host '[info] Nenhum backup do BetterSteamTools encontrado; nada a restaurar na Steam.'
    } else {
        $steamRoot = Resolve-SteamInstallDir -Explicit $SteamDir
        if (-not $steamRoot) {
            throw 'Instalacao da Steam nao encontrada para restaurar o BetterSteamTools. Use -SkipSteamTools para ignorar.'
        }
        $modSrcDir = Join-Path $proj 'build\bst'
        # Validate before touching Steam or LuaTools: refuse to overwrite a DLL that is neither our
        # build nor the backup (unless -Force, which preserves a preuninstall snapshot first).
        foreach ($name in $bstNames) {
            $bak = Join-Path $bstBackupDir $name
            if (-not (Test-Path -LiteralPath $bak -PathType Leaf)) { continue }
            $dst = Join-Path $steamRoot $name
            if (-not (Test-Path -LiteralPath $dst -PathType Leaf)) { continue }
            $curHash = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash
            $bakHash = (Get-FileHash -LiteralPath $bak -Algorithm SHA256).Hash
            $modHash = $null
            $modFile = Join-Path $modSrcDir $name
            if (Test-Path -LiteralPath $modFile -PathType Leaf) { $modHash = (Get-FileHash -LiteralPath $modFile -Algorithm SHA256).Hash }
            if ($curHash -ne $bakHash -and $curHash -ne $modHash -and -not $Force) {
                throw "$name atual difere do backup e do build do mod. Verifique a versao instalada antes de usar -Force."
            }
        }
        $steamWasRunning = @(Get-Process -Name 'steam' -ErrorAction SilentlyContinue).Count -gt 0
        if ($steamWasRunning) {
            $runningApp = Get-RunningSteamAppId
            if ($runningApp -ne 0 -and -not $Force) {
                throw "Ha um jogo aberto na Steam (AppID $runningApp). Feche o jogo antes de desinstalar o BetterSteamTools (ou use -Force)."
            }
        }
    }
}

# ── 2. LuaTools part ────────────────────────────────────────────────────────────
Get-Process -Name 'LuaTools' -ErrorAction SilentlyContinue | ForEach-Object {
    $processPath = $null
    try { $processPath = $_.Path } catch { }
    if ($processPath -and $haveExe -and [string]::Equals($processPath, $exe, [StringComparison]::OrdinalIgnoreCase)) {
        Stop-Process -InputObject $_ -Force -ErrorAction Stop
        if (-not $_.WaitForExit(6000)) { throw "LuaTools nao encerrou: $processPath" }
    }
}
Start-Sleep -Milliseconds 1200

if ($haveBackup) {
    New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
    if ($haveDst -and $currentHash -ne $backupHash) {
        # Reached only with -Force (hash check above): preserve the independent DLL first.
        Save-Snapshot -Path $dllDst -DestinationDir $backupDir -Prefix 'LuaTools.dll' -Hash $currentHash
    }
    Copy-Item -LiteralPath $backupDll -Destination $dllDst -Force
    Write-Host "[ok] LuaTools.dll original restaurado ($((Get-Item -LiteralPath $dllDst).Length) bytes)"
}
foreach ($file in $modFiles) {
    if (Test-Path -LiteralPath $file -PathType Leaf) {
        Remove-Item -LiteralPath $file -Force
    }
}
if ((Test-Path -LiteralPath $modDir -PathType Container) -and
    -not (Get-ChildItem -LiteralPath $modDir -Force | Select-Object -First 1)) {
    Remove-Item -LiteralPath $modDir -Force
}
Write-Host "[ok] Frontends do mod removidos de $modDir"

if ($haveExe) {
    Start-ProcessLikeUser -FilePath $exe -Arguments '--minimized' -WorkingDirectory $current
    Start-Sleep -Seconds 3
}

# ── 3. BetterSteamTools part ────────────────────────────────────────────────────
if ($steamRoot) {
    $relaunchArgs = ''
    if ($steamWasRunning) { $relaunchArgs = Get-SteamRelaunchArgs }
    $stopped = $false
    $restoredAny = $false
    try {
        if ($steamWasRunning) {
            Write-Host '[..] Fechando a Steam para restaurar o BetterSteamTools...'
            Stop-SteamProcesses -SteamRoot $steamRoot
            $stopped = $true
        }
        foreach ($name in $bstNames) {
            $bak = Join-Path $bstBackupDir $name
            $dst = Join-Path $steamRoot $name
            if (-not (Test-Path -LiteralPath $bak -PathType Leaf)) {
                Write-Warning "Sem backup de $name; o arquivo da Steam nao foi alterado."
                continue
            }
            if (Test-Path -LiteralPath $dst -PathType Leaf) {
                $curHash = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash
                $bakHash = (Get-FileHash -LiteralPath $bak -Algorithm SHA256).Hash
                if ($curHash -ne $bakHash) {
                    Save-Snapshot -Path $dst -DestinationDir $bstBackupDir -Prefix $name -Hash $curHash
                }
            }
            Copy-Item -LiteralPath $bak -Destination $dst -Force
            $restoredAny = $true
            Write-Host "[ok] $name original restaurado"
        }
        $tomlBak = Join-Path $bstBackupDir 'opensteamtool.toml'
        $tomlDst = Join-Path $steamRoot 'opensteamtool.toml'
        if (Test-Path -LiteralPath $tomlBak -PathType Leaf) {
            Copy-Item -LiteralPath $tomlBak -Destination $tomlDst -Force
            $restoredAny = $true
            Write-Host '[ok] opensteamtool.toml original restaurado'
        } elseif (Test-Path -LiteralPath (Join-Path $bstBackupDir $tomlCreatedMarkerName) -PathType Leaf) {
            # The installer created opensteamtool.toml from scratch (there was no original): remove it
            # instead of leaving a generated config behind for the official DLL.
            if (Test-Path -LiteralPath $tomlDst -PathType Leaf) {
                Remove-Item -LiteralPath $tomlDst -Force
                Write-Host '[ok] opensteamtool.toml criado pelo instalador removido'
            }
        }
        foreach ($name in ($bstNames + @('opensteamtool.toml'))) {
            Get-ChildItem -LiteralPath $steamRoot -Filter ($name + '.old*') -File -Force -ErrorAction SilentlyContinue |
                ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue }
        }
        if ($restoredAny) { Write-Host "[ok] BetterSteamTools removido de $steamRoot" }
    } finally {
        if ($stopped) {
            Start-Sleep -Seconds 4
            Start-ProcessLikeUser -FilePath (Join-Path $steamRoot 'steam.exe') -Arguments $relaunchArgs -WorkingDirectory $steamRoot
            if ($relaunchArgs) { Write-Host '[ok] Steam reiniciada no Big Picture.' } else { Write-Host '[ok] Steam reiniciada.' }
        }
    }
    if (-not $steamWasRunning) {
        Write-Host 'Steam estava fechada; os arquivos originais valem no proximo inicio.'
    }
}

Write-Host '[ok] Mod removido. O plugin oficial do LuaTools (plugin\public\luatools.js) nao foi alterado.'