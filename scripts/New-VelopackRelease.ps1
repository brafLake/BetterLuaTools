#Requires -Version 5.1
<#
    BetterLuaTools - builds the official-style Velopack release artifacts in dist\:

      BetterLuaTools-win-Setup.exe       one-click, per-user installer (no wizard; %LOCALAPPDATA%\BetterLuaTools)
      BetterLuaTools-win-Portable.zip    portable build (extract and run LuaTools.exe / BetterLuaTools.exe)
      BetterLuaTools-<version>-full.nupkg
      RELEASES
      releases.win.json

    Same tool and layout as the official LuaTools v1.3.4 release (Velopack 1.2.0, packId BetterLuaTools).
    The package contains our published app plus a "btl" payload folder (frontends, patched BST DLLs
    and the Steam patch/restore helper scripts) that the app applies on first launch.

    Requirements:
      dotnet publish runs with %LOCALAPPDATA%\dotnet8sdk\dotnet.exe (or dotnet on PATH).
      vpk 1.2.0: dotnet tool install -g vpk --version 1.2.0
      build\bst\OpenSteamTool.dll and build\bst\dwmapi.dll built beforehand (bst\build-bst-release.ps1).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$OutputDir = '',
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutputDir) { $OutputDir = Join-Path $root 'dist' }
$publishDir = Join-Path $root 'publish'
$stageDir = Join-Path $root 'packaging\stage'

$dotnet = Join-Path $env:LOCALAPPDATA 'dotnet8sdk\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) {
    $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $cmd) { throw 'dotnet nao encontrado (defina %LOCALAPPDATA%\dotnet8sdk\dotnet.exe ou coloque dotnet no PATH).' }
    $dotnet = $cmd.Source
}

$vpkCandidates = @(
    (Join-Path $env:USERPROFILE '.dotnet\tools\vpk.exe'),
    (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\tools\vpk.exe')
)
$vpk = $vpkCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (-not $vpk) {
    $cmd = Get-Command vpk.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { $vpk = $cmd.Source }
}
if (-not $vpk) {
    throw 'vpk (Velopack CLI 1.2.0) nao encontrado. Instale com: dotnet tool install -g vpk --version 1.2.0 --add-source https://api.nuget.org/v3/index.json'
}

$required = @(
    'src\LuaToolsGui\LuaToolsGui.csproj',
    'src\LuaToolsGui\icon.ico',
    'frontend\luatools.js', 'frontend\luatools-bpm.js',
    'build\bst\OpenSteamTool.dll', 'build\bst\dwmapi.dll',
    'packaging\patch-steam.ps1', 'packaging\restore-steam.ps1',
    'LICENSE', 'THIRD-PARTY-NOTICES.md', 'licenses\GPL-3.0.txt'
)
$missing = @($required | Where-Object { -not (Test-Path -LiteralPath (Join-Path $root $_) -PathType Leaf) })
if ($missing.Count -gt 0) { throw ('Arquivos ausentes para o pacote Velopack: ' + ($missing -join ', ')) }

# 1) Publish the app with the release version (keeps exe + satellite resource assemblies aligned).
if (-not $SkipPublish) {
    if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
    Push-Location $root
    try {
        Write-Host "[..] dotnet publish (Version $Version)..."
        & $dotnet publish 'src\LuaToolsGui\LuaToolsGui.csproj' -c Release -o $publishDir "-p:Version=$Version" --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou (exit $LASTEXITCODE)." }
    } finally { Pop-Location }
}
if (-not (Test-Path -LiteralPath (Join-Path $publishDir 'LuaTools.exe') -PathType Leaf)) {
    throw "publish incompleto: falta $publishDir\LuaTools.exe"
}

# 2) Stage: published app + btl payload (frontends, BST DLLs, helper scripts, license texts).
if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
Copy-Item -Path (Join-Path $publishDir '*') -Destination $stageDir -Recurse -Force
Get-ChildItem -LiteralPath $stageDir -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force

foreach ($sub in @('btl\frontend', 'btl\bst', 'btl\loader', 'btl\licenses')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $stageDir $sub) | Out-Null
}
Copy-Item -LiteralPath (Join-Path $root 'frontend\luatools.js') -Destination (Join-Path $stageDir 'btl\frontend\luatools.js') -Force
Copy-Item -LiteralPath (Join-Path $root 'frontend\luatools-bpm.js') -Destination (Join-Path $stageDir 'btl\frontend\luatools-bpm.js') -Force
Copy-Item -LiteralPath (Join-Path $root 'build\bst\OpenSteamTool.dll') -Destination (Join-Path $stageDir 'btl\bst\OpenSteamTool.dll') -Force
Copy-Item -LiteralPath (Join-Path $root 'build\bst\dwmapi.dll') -Destination (Join-Path $stageDir 'btl\bst\dwmapi.dll') -Force
# The DLLs of our own that BetterOnlineFix can put in a game are always built here, from the loader folder.
& (Join-Path $root 'loader\build-loader.ps1') -OutputDir (Join-Path $stageDir 'btl\loader')
Copy-Item -LiteralPath (Join-Path $root 'packaging\patch-steam.ps1') -Destination (Join-Path $stageDir 'btl\patch-steam.ps1') -Force
Copy-Item -LiteralPath (Join-Path $root 'packaging\restore-steam.ps1') -Destination (Join-Path $stageDir 'btl\restore-steam.ps1') -Force
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $stageDir 'btl\LICENSE') -Force
Copy-Item -LiteralPath (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Destination (Join-Path $stageDir 'btl\THIRD-PARTY-NOTICES.md') -Force
Copy-Item -LiteralPath (Join-Path $root 'licenses\GPL-3.0.txt') -Destination (Join-Path $stageDir 'btl\licenses\GPL-3.0.txt') -Force

# A build made on somebody's own computer would carry their folder names, and with them their user name.
if ($env:GITHUB_ACTIONS -ne 'true') {
    $latin = [Text.Encoding]::GetEncoding(28591)
    foreach ($file in Get-ChildItem -LiteralPath $stageDir -Recurse -File -Include *.dll, *.exe, *.json, *.ps1) {
        $bytes = $latin.GetString([IO.File]::ReadAllBytes($file.FullName))
        if ($bytes.IndexOf($env:USERPROFILE, [StringComparison]::OrdinalIgnoreCase) -ge 0) { Write-Warning "$($file.Name) tem o caminho desta maquina: serve para testar aqui, nao para publicar." }
    }
}

# 3) Pack with Velopack (same flags as the official LuaTools release workflow).
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
Get-ChildItem -LiteralPath $OutputDir -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^(BetterLuaTools|LuaTools-|RELEASES$|releases\.win\.json$)' } |
    Remove-Item -Force

$icon = Join-Path $root 'src\LuaToolsGui\icon.ico'
$vpkArgs = @(
    'pack',
    '--packId', 'BetterLuaTools',
    '--packVersion', $Version,
    '--packDir', $stageDir,
    '--mainExe', 'LuaTools.exe',
    '--packTitle', 'BetterLuaTools',
    '--packAuthors', 'brafLake',
    '--icon', $icon,
    '--framework', 'net8-x64-desktop',
    '--channel', 'win',
    '--outputDir', $OutputDir
)
Write-Host "[..] vpk pack (Velopack $Version)..."
# With 'Stop', any line vpk writes to stderr would end the script before its exit code is read.
$ErrorActionPreference = 'Continue'
$packOut = & $vpk @vpkArgs 2>&1
$packExit = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
$packOut | ForEach-Object { $s = "$_"; if ($s.Trim().Length -gt 0) { Write-Host ("    " + $s) } }
if ($packExit -ne 0) { throw "vpk pack falhou (exit $packExit)." }

# 4) Verify artifacts.
$expected = @(
    'BetterLuaTools-win-Setup.exe',
    'BetterLuaTools-win-Portable.zip',
    "BetterLuaTools-$Version-full.nupkg",
    'RELEASES',
    'releases.win.json'
)
$missingOut = @($expected | Where-Object { -not (Test-Path -LiteralPath (Join-Path $OutputDir $_) -PathType Leaf) })
if ($missingOut.Count -gt 0) { throw ('Artefatos Velopack ausentes: ' + ($missingOut -join ', ')) }

Write-Host ''
Get-ChildItem -LiteralPath $OutputDir -File | Where-Object { $expected -contains $_.Name } | Sort-Object Name | ForEach-Object {
    $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLower()
    Write-Host ("[ok] {0} ({1:N2} MB, sha256 {2}...)" -f $_.FullName, ($_.Length / 1MB), $hash.Substring(0, 16))
}
Write-Host ''
Write-Host ("Publish + pacote: {0}" -f $stageDir)