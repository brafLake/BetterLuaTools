#Requires -Version 5.1
<#
    BetterLuaTools - assembles the end-user release zip: dist\BetterLuaTools-v<Version>.zip

    The zip contains everything install.ps1 / uninstall.ps1 / Instalar.cmd / Desinstalar.cmd need:
    the built DLLs, the frontends, the BST patch + build script, tests, docs and licenses - and
    deliberately NO backup\ folder (backups are created on the target machine from its own originals).

    Build first:
      dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build
      powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [string]$OutDir = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $root 'dist' }

$files = @(
    'install.ps1',
    'uninstall.ps1',
    'Instalar.cmd',
    'Desinstalar.cmd',
    'README.md',
    'README.pt-BR.md',
    'README.es.md',
    'README.zh-CN.md',
    'README.ru.md',
    'THIRD-PARTY-NOTICES.md',
    'CHANGELOG.md',
    'LICENSE',
    'doc\ARCHITECTURE.md',
    'doc\INSTALL.md',
    'doc\BUILD.md',
    'doc\AUDIT.md',
    'doc\LuaTools-README.original.md',
    'licenses\GPL-3.0.txt',
    'build\LuaTools.dll',
    'build\bst\OpenSteamTool.dll',
    'build\bst\dwmapi.dll',
    'frontend\luatools.js',
    'frontend\luatools-bpm.js',
    'bst\btl-hotadd.patch',
    'bst\build-bst-release.ps1',
    'scripts\Test-InstallScripts.ps1'
)

$missing = @($files | Where-Object { -not (Test-Path -LiteralPath (Join-Path $root $_) -PathType Leaf) })
if ($missing.Count -gt 0) {
    throw ("Arquivos ausentes para o pacote (compile o LuaTools e o BST antes): " + ($missing -join ', '))
}

$stage = Join-Path ([IO.Path]::GetTempPath()) ('BetterLuaTools-dist-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $stage | Out-Null
try {
    foreach ($f in $files) {
        $dst = Join-Path $stage $f
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
        Copy-Item -LiteralPath (Join-Path $root $f) -Destination $dst -Force
    }
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    $zip = Join-Path $OutDir ('BetterLuaTools-v' + $Version + '.zip')
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    $size = [math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 2)
    Write-Host "[ok] $zip ($size MB, $($files.Count) arquivos)"
} finally {
    try { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}