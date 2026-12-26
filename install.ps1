#Requires -Version 5.1
<#
    BetterLuaTools - installer (LuaTools BPM Mod + BetterSteamTools hot-add)
    - Installs the patched LuaTools.dll (built from LuaTools 1.3.4 + mod changes)
    - Installs the modded frontends into %APPDATA%\LuaToolsGui\bpm-mod
      (the patched DLL prefers those files over the plugin files, so LuaTools plugin
       updates/reinstalls don't undo the UI mod)
    - Restarts the LuaTools tray app
    - Installs the patched BetterSteamTools DLLs (OpenSteamTool.dll + dwmapi.dll) into the
      Steam folder so a lua added while Steam is running appears in the library and installs
      WITHOUT restarting (hot-add). The original DLLs are backed up and opensteamtool.toml gets
      [update] enabled = false so the BetterSteamTools self-updater does not replace this build
      (the patched build also has the updater compiled out).
      If Steam is open, it is shut down and relaunched in Big Picture (-gamepadui) so the DLLs load;
      if anything fails after Steam was closed, the installer relaunches Steam before exiting.
      Use -SkipSteamTools to install only the LuaTools part; use -SteamDir to point at a custom folder.
      -Bootstrap (used by Instalar.cmd) first downloads/installs the unmodified official prerequisites
      when missing: LuaTools 1.3.4 (portable zip) and the official BetterSteamTools DLLs for Steam.
#>
[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$SkipSteamTools,
    [string]$SteamDir = '',
    [switch]$Bootstrap
)

$ErrorActionPreference = 'Stop'
$proj = Split-Path -Parent $MyInvocation.MyCommand.Path
$dllSrc = Join-Path $proj 'build\LuaTools.dll'
$jsSrc = Join-Path $proj 'frontend\luatools.js'
$bpmSrc = Join-Path $proj 'frontend\luatools-bpm.js'
$backupDir = Join-Path $proj 'backup'
$backupDll = Join-Path $backupDir 'LuaTools.dll.original'
$appBase = Join-Path $env:LOCALAPPDATA 'LuaTools'
$current = Join-Path $appBase 'current'
$dllDst = Join-Path $current 'LuaTools.dll'
$exe = Join-Path $current 'LuaTools.exe'
$sq = Join-Path $current 'sq.version'
$modDir = Join-Path $env:APPDATA 'LuaToolsGui\bpm-mod'

# ── helpers ─────────────────────────────────────────────────────────────────────
function Test-ReparsePoint([string]$Path) {
    return (Test-Path -LiteralPath $Path) -and
        (((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
}

# Launch LuaTools/Steam as the normal desktop user even when this script is running elevated (the
# BetterLuaTools Setup.exe runs it as administrator). Without this, Start-Process would make the
# restarted LuaTools/Steam inherit administrator rights — and an elevated Steam ignores switches such
# as -gamepadui. explorer.exe is running as the normal (medium-integrity) desktop shell, so asking it
# to open the program/URL makes the child start non-elevated as the logged-in user. Best-effort:
# falls back to Start-Process.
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
                        # Opens Steam (starting it if needed) straight into Big Picture as the user.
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

# Line-based editor for opensteamtool.toml: only the real `enabled` key inside the real [update]
# section is changed. Commented lines, keys of other sections, values in strings and trailing
# comments on the header are left alone (the old regex edited comments or duplicated the section).
# Returns $true when the file did not exist and was created from scratch.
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
        if (-not $m.Success) { continue }
        if ($start -ge 0) { $end = $i; break }
        if ($m.Groups[1].Value.Trim() -ieq 'update') { $start = $i }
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

# ── 0. Optional bootstrap: official prerequisites when missing (-Bootstrap) ─────
# Downloads unmodified official releases straight from GitHub (see THIRD-PARTY-NOTICES.md):
#  - LuaTools 1.3.4 portable zip (MIT) when LuaTools 1.3.4 is not installed;
#  - BetterSteamTools v1.1.1 Release zip (GPL-3.0) when the official DLLs are missing from Steam.
$LuaToolsOfficialUrl = 'https://github.com/madoiscool/LuaTools/releases/download/v1.3.4/LuaTools-win-Portable.zip'
$BstOfficialUrl = 'https://github.com/madoiscool/BetterSteamTools/releases/download/v1.1.1/OpenSteamTool-v1.1.1-Release.zip'

function Get-OfficialFile([string]$Url, [string]$Name) {
    # Bundled prerequisite: the Setup.exe (and a packed payload) ships the official zips under
    # prereq\ next to this script, so the bootstrap works offline. Downloaded only when absent.
    $bundled = Join-Path $PSScriptRoot ('prereq\' + $Name)
    if ((Test-Path -LiteralPath $bundled -PathType Leaf) -and (Get-Item -LiteralPath $bundled).Length -gt 1024) {
        return $bundled
    }
    $dst = Join-Path ([IO.Path]::GetTempPath()) ('BetterLuaTools-bootstrap-' + $Name)
    if (-not (Test-Path -LiteralPath $dst -PathType Leaf) -or (Get-Item -LiteralPath $dst).Length -lt 1024) {
        Write-Host "[..] Baixando $Name (release oficial do GitHub)..."
        try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $dst -TimeoutSec 300
    }
    return $dst
}

function Expand-ZipToTemp([string]$ZipPath) {
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('BetterLuaTools-unzip-' + [guid]::NewGuid().ToString('N'))
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($ZipPath, $tmp)
    return $tmp
}

if ($Bootstrap) {
    # 0a) LuaTools 1.3.4: the official portable zip mirrors the installed layout (LuaTools.exe and
    #     Update.exe at the root, current\ with the app files including sq.version).
    $needsLuaTools = $true
    if ((Test-Path -LiteralPath $exe -PathType Leaf) -and (Test-Path -LiteralPath $sq -PathType Leaf)) {
        try {
            [xml]$vx = Get-Content -LiteralPath $sq -Raw
            if ([string]$vx.package.metadata.version -eq '1.3.4') { $needsLuaTools = $false }
        } catch { }
    }
    if ($needsLuaTools) {
        Get-Process -Name LuaTools -ErrorAction SilentlyContinue | ForEach-Object { try { Stop-Process -Id $_.Id -Force -ErrorAction Stop } catch { } }
        Start-Sleep -Milliseconds 1500
        $zip = Get-OfficialFile -Url $LuaToolsOfficialUrl -Name 'LuaTools-win-Portable.zip'
        Write-Host '[..] Extraindo LuaTools 1.3.4 oficial (portable) para a pasta do app...'
        New-Item -ItemType Directory -Force -Path $appBase, $current | Out-Null
        $unz = Expand-ZipToTemp -ZipPath $zip
        try {
            foreach ($f in @('LuaTools.exe', 'Update.exe')) {
                $s = Join-Path $unz $f
                if (Test-Path -LiteralPath $s -PathType Leaf) { Copy-Item -LiteralPath $s -Destination (Join-Path $appBase $f) -Force }
            }
            $srcCurrent = Join-Path $unz 'current'
            if (Test-Path -LiteralPath $srcCurrent -PathType Container) {
                Copy-Item -Path (Join-Path $srcCurrent '*') -Destination $current -Recurse -Force
            } else {
                Copy-Item -Path (Join-Path $unz '*') -Destination $current -Recurse -Force
            }
        } finally { try { Remove-Item -LiteralPath $unz -Recurse -Force -ErrorAction SilentlyContinue } catch { } }
        Write-Host "[ok] LuaTools 1.3.4 oficial instalado em $current"
    }

    # 0b) Official BetterSteamTools DLLs in Steam (we replace two of them and keep the originals as
    #     backup). Only missing files are filled in.
    if (-not $SkipSteamTools) {
        $bootstrapSteam = Resolve-SteamInstallDir -Explicit $SteamDir
        if ($bootstrapSteam) {
            $bstOfficialNames = @('OpenSteamTool.dll', 'dwmapi.dll')
            $missingOfficial = @($bstOfficialNames | Where-Object { -not (Test-Path -LiteralPath (Join-Path $bootstrapSteam $_) -PathType Leaf) })
            if ($missingOfficial.Count -gt 0) {
                $zip = Get-OfficialFile -Url $BstOfficialUrl -Name 'OpenSteamTool-v1.1.1-Release.zip'
                Write-Host "[..] Extraindo BetterSteamTools oficial v1.1.1 para $bootstrapSteam ($($missingOfficial -join ', '))..."
                $unz = Expand-ZipToTemp -ZipPath $zip
                try {
                    foreach ($n in @('OpenSteamTool.dll', 'dwmapi.dll', 'xinput1_4.dll')) {
                        $dst = Join-Path $bootstrapSteam $n
                        $s = Join-Path $unz $n
                        if ((Test-Path -LiteralPath $s -PathType Leaf) -and -not (Test-Path -LiteralPath $dst -PathType Leaf)) {
                            Copy-Item -LiteralPath $s -Destination $dst -Force
                        }
                    }
                } finally { try { Remove-Item -LiteralPath $unz -Recurse -Force -ErrorAction SilentlyContinue } catch { } }
                Write-Host '[ok] BetterSteamTools oficial instalado na Steam (base para o patch)'
            }
        }
    }
}

# ── 1. Pre-flight: validate EVERYTHING before changing anything ─────────────────
foreach ($f in @($dllSrc, $jsSrc, $bpmSrc, $dllDst, $exe)) {
    if (-not (Test-Path -LiteralPath $f -PathType Leaf)) {
        throw "Arquivo nao encontrado: $f`nRode o instalador a partir da pasta do projeto (com build\ e frontend\) e com o LuaTools 1.3.4 instalado."
    }
}

# Version guard: a missing or unreadable version is also unknown.
$ver = 'desconhecida'
if (Test-Path -LiteralPath $sq) {
    try {
        [xml]$x = Get-Content -LiteralPath $sq -Raw
        $parsedVersion = [string]$x.package.metadata.version
        if ($parsedVersion) { $ver = $parsedVersion }
    } catch { }
}
if ($ver -ne '1.3.4' -and -not $Force) {
    Write-Warning "Versao do LuaTools: $ver. Este mod foi compilado para 1.3.4."
    Write-Warning 'Use -Force para instalar mesmo assim.'
    exit 2
}
Write-Host "[ok] LuaTools $ver detectado em $current"

# Never use the mod itself as the original backup.
$sourceHash = (Get-FileHash -LiteralPath $dllSrc -Algorithm SHA256).Hash
$currentHash = (Get-FileHash -LiteralPath $dllDst -Algorithm SHA256).Hash
$backupHash = $null
if (Test-Path -LiteralPath $backupDll) {
    $backupHash = (Get-FileHash -LiteralPath $backupDll -Algorithm SHA256).Hash
    if ($backupHash -eq $sourceHash) {
        throw "O backup em $backupDll corresponde ao DLL modificado. Restaure um backup original antes de instalar."
    }
} elseif ($currentHash -eq $sourceHash) {
    throw 'O DLL atual ja e o modificado e nao existe backup original. Restaure o LuaTools oficial antes de instalar.'
}

if (Test-ReparsePoint $modDir) { throw "A pasta do mod e um link ou ponto de nova analise: $modDir" }
if (Test-ReparsePoint $backupDir) { throw "A pasta de backup e um link ou ponto de nova analise: $backupDir" }

# ── BetterSteamTools pre-flight (read-only): resolve + validate Steam BEFORE touching LuaTools ──
$bstNames = @('OpenSteamTool.dll', 'dwmapi.dll')
$bstSrcDir = Join-Path $proj 'build\bst'
$bstBackupDir = Join-Path $backupDir 'steam-bst-original'
$tomlCreatedMarkerName = 'opensteamtool.toml.created'
$steamRoot = ''
$doBst = $false
if (-not $SkipSteamTools) {
    $missing = @($bstNames | Where-Object { -not (Test-Path -LiteralPath (Join-Path $bstSrcDir $_) -PathType Leaf) })
    if ($missing.Count -gt 0) {
        Write-Warning "BetterSteamTools nao instalado: faltam arquivos em build\bst ($($missing -join ', '))."
    } else {
        $steamRoot = Resolve-SteamInstallDir -Explicit $SteamDir
        if (-not $steamRoot) {
            Write-Warning 'BetterSteamTools: instalacao da Steam nao encontrada; pulando a parte de hot-add.'
            $steamRoot = ''
        } else {
            # Do not create backup folders until the pre-flight passes, but validate what exists.
            if (Test-ReparsePoint $bstBackupDir) { throw "A pasta de backup do BST e um link ou ponto de nova analise: $bstBackupDir" }
            foreach ($name in $bstNames) {
                $dst = Join-Path $steamRoot $name
                $src = Join-Path $bstSrcDir $name
                $bak = Join-Path $bstBackupDir $name
                $srcHash = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
                if (-not (Test-Path -LiteralPath $dst -PathType Leaf)) {
                    throw "Arquivo da Steam nao encontrado: $dst (o BetterSteamTools oficial precisa estar instalado na Steam)."
                }
                $dstHash = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash
                if (Test-Path -LiteralPath $bak -PathType Leaf) {
                    $bakHash = (Get-FileHash -LiteralPath $bak -Algorithm SHA256).Hash
                    if ($bakHash -eq $srcHash) {
                        throw "O backup $bak corresponde ao DLL modificado. Restaure o backup original antes de instalar."
                    }
                    if ($dstHash -ne $srcHash -and $dstHash -ne $bakHash) {
                        Write-Warning "$name atual difere do mod e do backup; uma copia sera preservada no backup."
                    }
                } elseif ($dstHash -eq $srcHash) {
                    throw "O $dst ja e o DLL modificado e nao existe backup original. Restaure o arquivo oficial antes de instalar."
                }
            }
            $tomlDst = Join-Path $steamRoot 'opensteamtool.toml'
            if (Test-Path -LiteralPath $tomlDst -PathType Leaf) {
                if (((Get-Item -LiteralPath $tomlDst -Force).Attributes -band [IO.FileAttributes]::ReadOnly) -ne 0) {
                    throw "opensteamtool.toml esta marcado como somente leitura: $tomlDst"
                }
            }
            $doBst = $true
        }
    }
}

# ── 2. LuaTools part ────────────────────────────────────────────────────────────
New-Item -ItemType Directory -Force -Path $backupDir, $modDir | Out-Null

# Keep the original DLL for uninstall (only if not already backed up, or if current is known-original).
if (-not (Test-Path -LiteralPath $backupDll)) {
    Copy-Item -LiteralPath $dllDst -Destination $backupDll -Force
    Write-Host "[ok] Backup do LuaTools.dll original: $backupDll"
} elseif ($currentHash -ne $sourceHash -and $currentHash -ne $backupHash) {
    # A manual update or an older mod may have changed the installed DLL.
    # Keep a separate copy without replacing the existing original backup.
    $snapshot = Join-Path $backupDir ("LuaTools.dll.preinstall-" + $currentHash)
    if (-not (Test-Path -LiteralPath $snapshot)) {
        Copy-Item -LiteralPath $dllDst -Destination $snapshot
    }
    Write-Warning "DLL atual difere do mod e do backup. Copia preservada em $snapshot. A desinstalacao usa $backupDll."
}

# Stop only the tray app belonging to this installation.
Get-Process -Name 'LuaTools' -ErrorAction SilentlyContinue | ForEach-Object {
    $processPath = $null
    try { $processPath = $_.Path } catch { }
    if ($processPath -and [string]::Equals($processPath, $exe, [StringComparison]::OrdinalIgnoreCase)) {
        Stop-Process -InputObject $_ -Force -ErrorAction Stop
        if (-not $_.WaitForExit(6000)) { throw "LuaTools nao encerrou: $processPath" }
    }
}
Start-Sleep -Milliseconds 1200

Copy-Item -LiteralPath $dllSrc -Destination $dllDst -Force
Copy-Item -LiteralPath $jsSrc -Destination (Join-Path $modDir 'luatools.js') -Force
Copy-Item -LiteralPath $bpmSrc -Destination (Join-Path $modDir 'luatools-bpm.js') -Force
Write-Host "[ok] LuaTools.dll modificado instalado ($((Get-Item -LiteralPath $dllDst).Length) bytes)"
Write-Host "[ok] Frontends do mod em $modDir"

Start-ProcessLikeUser -FilePath $exe -Arguments '--minimized' -WorkingDirectory $current
Start-Sleep -Seconds 4

$proc = Get-Process -Name 'LuaTools' -ErrorAction SilentlyContinue | Where-Object {
    try { [string]::Equals($_.Path, $exe, [StringComparison]::OrdinalIgnoreCase) } catch { $false }
} | Select-Object -First 1
if ($proc) { Write-Host "[ok] LuaTools rodando (PID $($proc.Id))" } else { Write-Warning "LuaTools nao apareceu na lista de processos." }

try {
    $resp = Invoke-WebRequest -UseBasicParsing -Uri 'http://127.0.0.1:6767/has/0' -TimeoutSec 5
    Write-Host "[ok] Backend local respondendo: $($resp.Content)"
} catch {
    Write-Warning "Backend local (127.0.0.1:6767) nao respondeu: $($_.Exception.Message)"
}

# ── 3. BetterSteamTools part (hot-add) ──────────────────────────────────────────
$steamTouched = $false
if ($doBst) {
    New-Item -ItemType Directory -Force -Path $bstBackupDir | Out-Null
    foreach ($name in $bstNames) {
        $dst = Join-Path $steamRoot $name
        $src = Join-Path $bstSrcDir $name
        $bak = Join-Path $bstBackupDir $name
        $srcHash = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
        $dstHash = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash
        if (Test-Path -LiteralPath $bak -PathType Leaf) {
            $bakHash = (Get-FileHash -LiteralPath $bak -Algorithm SHA256).Hash
            if ($dstHash -ne $srcHash -and $dstHash -ne $bakHash) {
                $snap = Join-Path $bstBackupDir ($name + '.preinstall-' + $dstHash)
                if (-not (Test-Path -LiteralPath $snap)) { Copy-Item -LiteralPath $dst -Destination $snap }
                Write-Warning "$name atual difere do mod e do backup; copia preservada em $snap."
            }
        } else {
            Copy-Item -LiteralPath $dst -Destination $bak -Force
            Write-Host "[ok] Backup de $name original: $bak"
        }
    }
    $tomlDst = Join-Path $steamRoot 'opensteamtool.toml'
    $tomlBak = Join-Path $bstBackupDir 'opensteamtool.toml'
    $tomlCreatedMarker = Join-Path $bstBackupDir $tomlCreatedMarkerName
    $tomlExisted = Test-Path -LiteralPath $tomlDst -PathType Leaf
    # Back up the REAL original TOML only. A TOML created by a previous run (marker present) or the
    # generated file from this run must never become the "original" backup.
    if ($tomlExisted -and -not (Test-Path -LiteralPath $tomlBak -PathType Leaf) -and -not (Test-Path -LiteralPath $tomlCreatedMarker -PathType Leaf)) {
        Copy-Item -LiteralPath $tomlDst -Destination $tomlBak -Force
        Write-Host "[ok] Backup de opensteamtool.toml: $tomlBak"
    }

    $wasRunning = @(Get-Process -Name 'steam' -ErrorAction SilentlyContinue).Count -gt 0
    $stopped = $false
    try {
        if ($wasRunning) {
            $runningApp = Get-RunningSteamAppId
            if ($runningApp -ne 0 -and -not $Force) {
                throw "Ha um jogo aberto na Steam (AppID $runningApp). Feche o jogo antes de instalar o BetterSteamTools (ou use -Force para fechar a Steam mesmo assim)."
            }
            Write-Host '[..] Fechando a Steam para aplicar o BetterSteamTools...'
            Stop-SteamProcesses -SteamRoot $steamRoot
            $stopped = $true
        }

        foreach ($name in $bstNames) {
            Copy-Item -LiteralPath (Join-Path $bstSrcDir $name) -Destination (Join-Path $steamRoot $name) -Force
        }
        $createdNow = Set-BstUpdateDisabled -TomlPath $tomlDst
        if ($createdNow) {
            [IO.File]::WriteAllText($tomlCreatedMarker, "created by BetterLuaTools install`r`n")
        }
        # Clean any leftover *.old files written by copy/antivirus races.
        foreach ($name in ($bstNames + @('opensteamtool.toml'))) {
            Get-ChildItem -LiteralPath $steamRoot -Filter ($name + '.old*') -File -Force -ErrorAction SilentlyContinue |
                ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue }
        }
        $steamTouched = $true
        Write-Host "[ok] BetterSteamTools (hot-add) instalado em $steamRoot"
    } finally {
        # Reopen Steam even if a step above failed (the DLLs can then at least load normally).
        if ($stopped) {
            Start-Sleep -Seconds 4
            Start-ProcessLikeUser -FilePath (Join-Path $steamRoot 'steam.exe') -Arguments '-gamepadui' -WorkingDirectory $steamRoot
            Write-Host '[ok] Steam reiniciada no Big Picture.'
        }
    }
    if (-not $wasRunning -and $steamTouched) {
        Write-Host 'Steam estava fechada; o BetterSteamTools sera carregado no proximo inicio.'
    }
}

Write-Host ''
Write-Host 'Mod instalado. No Big Picture, abra a pagina de um jogo: os botoes do LuaTools aparecem na propria UI da Steam.'
if ($steamTouched) {
    Write-Host 'Hot-add ativo: jogos adicionados pelo LuaTools entram na biblioteca e instalam sem reiniciar a Steam.'
} elseif (-not $SkipSteamTools) {
    Write-Host 'BetterSteamTools nao foi alterado nesta execucao; jogos adicionados a quente dependem dele estar instalado.'
} else {
    Write-Host 'BetterSteamTools ignorado (-SkipSteamTools).'
}