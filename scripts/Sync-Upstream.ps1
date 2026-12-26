#Requires -Version 5.1
<#
    BetterLuaTools - maintainer helper: rebase this fork onto a newer upstream LuaTools release.

    The fork keeps its modifications as commits on top of upstream madoiscool/LuaTools tags. When
    upstream publishes a new version (e.g. v1.4.0):
      powershell -ExecutionPolicy Bypass -File .\scripts\Sync-Upstream.ps1
      powershell -ExecutionPolicy Bypass -File .\scripts\Sync-Upstream.ps1 -Tag v1.4.0

    The script fetches upstream tags, backs up the current branch, rebases onto the tag, and runs the
    C# tests + JS syntax checks. On conflicts it stops and prints instructions. It never pushes: after
    resolving conflicts (if any) review the diff, rebuild the C++ BetterSteamTools patch if needed,
    bump the fork version and build/publish with scripts\New-VelopackRelease.ps1. The fork's
    Velopack auto-updater delivers the new release to installed users, keeping all mods.
#>
[CmdletBinding()]
param(
    [string]$Tag = '',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'git nao encontrado no PATH.' }

function Invoke-Git([string[]]$GitArgs) {
    & git -C $root @GitArgs
    if ($LASTEXITCODE -ne 0) { throw ("git " + ($GitArgs -join ' ') + " falhou (exit $LASTEXITCODE)") }
}

$dirty = & git -C $root status --porcelain
if ($dirty) { throw 'A arvore de trabalho tem alteracoes nao commitadas. Faca commit/stash antes de sincronizar.' }

Write-Host '[..] git fetch origin --tags'
Invoke-Git @('fetch', 'origin', '--tags', '--prune')

if (-not $Tag) {
    $tags = & git -C $root tag --list 'v*' --sort=-v:refname
    $Tag = @($tags | Where-Object { $_ -match '^v\d+\.\d+(\.\d+)?$' } | Select-Object -First 1)
    if ($Tag.Count -eq 0) { throw 'Nenhum tag upstream vX.Y.Z encontrado. Informe -Tag vX.Y.Z.' }
    $Tag = [string]$Tag
}
& git -C $root rev-parse --verify --quiet "refs/tags/$Tag^{commit}" *> $null
if ($LASTEXITCODE -ne 0) { throw "Tag nao encontrado: $Tag" }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$shortTag = $Tag -replace '[^A-Za-z0-9._-]', '_'
$backup = "betterluatools-before-$shortTag-$stamp"
Invoke-Git @('branch', $backup)
Write-Host "[ok] Backup da branch atual: $backup"

Write-Host "[..] git rebase $Tag"
& git -C $root rebase $Tag
if ($LASTEXITCODE -ne 0) {
    Write-Warning "Rebase parou (conflitos ou erro). Resolva os conflitos, rode 'git rebase --continue' e depois rode os testes/build. Nada foi enviado ao GitHub. Backup: $backup"
    exit 1
}

if (-not $SkipTests) {
    $dotnet = Join-Path $env:LOCALAPPDATA 'dotnet8sdk\dotnet.exe'
    if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) {
        $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $cmd) { throw 'dotnet nao encontrado.' }
        $dotnet = $cmd.Source
    }
    Write-Host '[..] dotnet test'
    & $dotnet test (Join-Path $root 'tests\LuaToolsGui.Tests\LuaToolsGui.Tests.csproj') -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Testes C# falharam apos o rebase. Corrija antes de publicar.' }

    $node = Get-Command node.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($node) {
        & node --check (Join-Path $root 'frontend\luatools.js')
        if ($LASTEXITCODE -ne 0) { throw 'frontend/luatools.js tem erro de sintaxe.' }
        & node --check (Join-Path $root 'frontend\luatools-bpm.js')
        if ($LASTEXITCODE -ne 0) { throw 'frontend/luatools-bpm.js tem erro de sintaxe.' }
    }
}

Write-Host ''
Write-Host "[ok] Branch atual rebased sobre $Tag."
Write-Host 'Proximos passos:'
Write-Host '  1) Revise os conflitos/adaptacoes (especialmente SettingsService, CefInjectorService, LuaInstaller, HttpServerService e frontend/luatools-bpm.js).'
Write-Host '  2) Se o upstream mudou o BetterSteamTools, rode .\bst\build-bst-release.ps1.'
Write-Host '  3) Rode powershell -ExecutionPolicy Bypass -File .\scripts\New-VelopackRelease.ps1 -Version <nova-versao>.'
Write-Host '  4) Atualize CHANGELOG/doc e publique a Release com os 5 assets Velopack (o auto-update do fork entrega aos usuarios).'