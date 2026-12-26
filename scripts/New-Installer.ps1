#Requires -Version 5.1
<#
    BetterLuaTools - builds the single-file setup: dist\BetterLuaTools-win-Setup.exe (Inno Setup 6).

    The Setup.exe is the end-user artifact (same idea as the official LuaTools-win-Setup.exe):
      - installs into Program Files\BetterLuaTools, registers in Apps & Features with an uninstaller;
      - bundles the unmodified official prerequisites under {app}\prereq (LuaTools 1.3.4 portable zip,
        BetterSteamTools v1.1.1 Release zip), so the installation works offline;
      - runs install.ps1 -Bootstrap elevated (backups, patched LuaTools.dll + bpm-mod, patched
        OpenSteamTool.dll/dwmapi.dll in Steam, TOML [update] enabled=false, relaunch LuaTools/Steam as
        the normal desktop user);
      - the uninstaller runs uninstall.ps1 first (restores originals) and then removes {app}.

    Build the payload first:
      dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build
      powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1

    Requirements to build the Setup.exe: Inno Setup 6 (ISCC.exe). Install with:
      winget install --id JRSoftware.InnoSetup -e --silent
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root 'dist'
$prereqDir = Join-Path $root 'build\prereq'

$prereqs = @(
    @{ Name = 'LuaTools-win-Portable.zip'; Url = 'https://github.com/madoiscool/LuaTools/releases/download/v1.3.4/LuaTools-win-Portable.zip'; Min = 5000000 },
    @{ Name = 'OpenSteamTool-v1.1.1-Release.zip'; Url = 'https://github.com/madoiscool/BetterSteamTools/releases/download/v1.1.1/OpenSteamTool-v1.1.1-Release.zip'; Min = 500000 }
)

$required = @(
    'install.ps1', 'uninstall.ps1',
    'README.md', 'README.pt-BR.md', 'README.es.md', 'README.zh-CN.md', 'README.ru.md',
    'THIRD-PARTY-NOTICES.md', 'CHANGELOG.md', 'LICENSE', 'licenses\GPL-3.0.txt',
    'doc\ARCHITECTURE.md', 'doc\INSTALL.md', 'doc\BUILD.md', 'doc\AUDIT.md', 'doc\LuaTools-README.original.md',
    'build\LuaTools.dll', 'build\bst\OpenSteamTool.dll', 'build\bst\dwmapi.dll',
    'frontend\luatools.js', 'frontend\luatools-bpm.js',
    'bst\btl-hotadd.patch', 'bst\build-bst-release.ps1',
    'scripts\Test-InstallScripts.ps1',
    'installer\BetterLuaTools.iss'
)
$missing = @($required | Where-Object { -not (Test-Path -LiteralPath (Join-Path $root $_) -PathType Leaf) })
if ($missing.Count -gt 0) {
    throw ("Arquivos ausentes para o instalador (compile o LuaTools e o BST antes): " + ($missing -join ', '))
}

# Official prerequisites bundled for the offline bootstrap (cached in build\prereq, ignored by git).
New-Item -ItemType Directory -Force -Path $prereqDir | Out-Null
try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }
foreach ($p in $prereqs) {
    $dst = Join-Path $prereqDir $p.Name
    if (-not (Test-Path -LiteralPath $dst -PathType Leaf) -or (Get-Item -LiteralPath $dst).Length -lt $p.Min) {
        Write-Host "[..] Baixando prerequisito oficial $($p.Name)..."
        Invoke-WebRequest -UseBasicParsing -Uri $p.Url -OutFile $dst -TimeoutSec 300
    }
    if ((Get-Item -LiteralPath $dst).Length -lt $p.Min) { throw "Prerequisito invalido: $dst" }
}

$iscc = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (-not $iscc) {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) { throw 'ISCC.exe (Inno Setup 6) nao encontrado. Instale com: winget install --id JRSoftware.InnoSetup -e' }

New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$iss = Join-Path $root 'installer\BetterLuaTools.iss'
$output = & $iscc "/DAppVersion=$Version" $iss 2>&1
$isccExit = $LASTEXITCODE
$output | ForEach-Object { $s = "$_"; if ($s -match 'Successful|Error|error|Warning|warning|Output|Reading file') { Write-Host $s } }
if ($isccExit -ne 0) { throw "ISCC falhou (exit $isccExit)." }

$exe = Join-Path $outDir 'BetterLuaTools-win-Setup.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Instalador nao gerado: $exe" }
$f = Get-Item -LiteralPath $exe
Write-Host ("[ok] " + $f.FullName + " (" + [math]::Round($f.Length / 1MB, 2) + " MB, sha256 " + (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.Substring(0, 16) + "...)")