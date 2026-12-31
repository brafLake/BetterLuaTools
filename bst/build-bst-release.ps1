#Requires -Version 5.1
<#
    BetterLuaTools - builds the patched BetterSteamTools (OpenSteamTool.dll) from source.

    - Checks out madoiscool/BetterSteamTools at the pinned $Commit (the one the patch was made against,
      so every build starts from the same source; pass -Commit to move to a newer one), applies
      bst\btl-hotadd.patch and builds Release with CMake (Ninja Multi-Config) + MSVC x64 (VS 2022 Build Tools + Windows SDK).
    - The output is copied to build\bst\OpenSteamTool.dll and build\bst\dwmapi.dll (used by install.ps1).
    - dwmapi.dll, the small loader, is not built: bst\dwmapi.dll is the file of the official v1.1.1 release. We never
      changed its source, and antivirus programs flagged our own build of it, which kept Steam from opening.
    - -Logging compiles diagnostics into the Release build (writes Steam\opensteamtool\*.log); the
      normal Release build has logging compiled out, like upstream.
    - The embedded version is "v1.1.1-btl" and the built-in self-updater is compiled OUT
      (-DOST_ENABLE_UPDATER=OFF): the upstream updater compares version strings against its latest.toml
      and would replace this patched DLL with the official build as soon as upstream releases anything
      newer than v1.1.1.
    - -KeepBuild keeps the source/build tree after the build (default: removed on success). Reusing the
      tree gives incremental builds.
    - Paths with spaces or accented characters work: git is invoked with argument arrays and cmake runs
      directly with the vcvars64 environment captured by `set` (no generated .bat files).

    Requirements: git, VS 2022 Build Tools with MSVC x64 + Windows SDK (vcvars64.bat); CMake and Ninja
    come from the Visual Studio installation. (Ninja on PATH is used as a fallback when present.)
#>
[CmdletBinding()]
param(
    [string]$WorkDir = '',
    [string]$Commit = '67e90424fef164a6b7ddfe4636f2cf47c85ce39a',
    [switch]$Logging,
    [switch]$KeepBuild
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$patch = Join-Path $PSScriptRoot 'btl-hotadd.patch'
$outDir = Join-Path $project 'build\bst'
$proxy = Join-Path $PSScriptRoot 'dwmapi.dll'
$proxyHash = 'ec2667397b85d4215a2be45a5b0709501879fcc17f6b9c2e527c6bd7c3fab8ba'
if (-not (Test-Path -LiteralPath $proxy -PathType Leaf) -or (Get-FileHash -LiteralPath $proxy -Algorithm SHA256).Hash -ne $proxyHash) {
    throw "bst\dwmapi.dll nao e o arquivo original: $proxy"
}
if (-not (Test-Path -LiteralPath $patch -PathType Leaf)) { throw "Patch nao encontrado: $patch" }
if (-not $WorkDir) { $WorkDir = Join-Path $env:TEMP 'betterluatools-bst' }
$WorkDirFull = [System.IO.Path]::GetFullPath($WorkDir)
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'git nao encontrado no PATH.' }

$vcvars = @(
    (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat'),
    (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat'),
    (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\2022\Professional\VC\Auxiliary\Build\vcvars64.bat'),
    (Join-Path $env:ProgramFiles 'Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvars64.bat')
) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (-not $vcvars) { throw 'vcvars64.bat (VS 2022 Build Tools/MSVC) nao encontrado.' }
# ...\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat -> four parents up = ...\2022\BuildTools
$vsRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $vcvars)))
$vsCmakeDir = Join-Path $vsRoot 'Common7\IDE\CommonExtensions\Microsoft\CMake'
$cmake = Join-Path $vsCmakeDir 'CMake\bin\cmake.exe'
if (-not (Test-Path -LiteralPath $cmake -PathType Leaf)) {
    $cmakeCmd = Get-Command cmake.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $cmakeCmd) { throw 'cmake.exe nao encontrado (nem no VS nem no PATH).' }
    $cmake = $cmakeCmd.Source
}
$ninjaDir = Join-Path $vsCmakeDir 'Ninja'

# ── source: init or reuse, then apply the patch on a clean checkout of $Commit ──
# Native commands write progress to stderr; with ErrorActionPreference=Stop PowerShell 5.1 would
# turn that into a terminating NativeCommandError, so run them with 'Continue' and check the exit
# code explicitly. Argument arrays (not a split string) keep paths with spaces intact.
function Invoke-Git {
    param([string]$Directory, [string[]]$GitArgs)
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        # Capture all output so the function returns ONLY the exit code (git prints to stdout and
        # stderr; a bare call would mix those strings into the return value).
        if ($Directory) { $out = & git -C $Directory @GitArgs 2>&1 } else { $out = & git @GitArgs 2>&1 }
        $code = $LASTEXITCODE
        if ($code -ne 0) { $out | ForEach-Object { Write-Host $_ } }
        return $code
    } finally { $ErrorActionPreference = $prev }
}

if (Test-Path -LiteralPath $WorkDirFull) {
    if (-not (Test-Path -LiteralPath (Join-Path $WorkDirFull '.git'))) {
        $nonEmpty = @(Get-ChildItem -LiteralPath $WorkDirFull -Force -ErrorAction SilentlyContinue).Count -gt 0
        if ($nonEmpty) { throw "WorkDir existe e nao e um clone git: $WorkDirFull (remova-o ou passe outro -WorkDir)." }
    }
}
if (-not (Test-Path -LiteralPath (Join-Path $WorkDirFull '.git'))) {
    New-Item -ItemType Directory -Force -Path $WorkDirFull | Out-Null
    if ((Invoke-Git $WorkDirFull @('init')) -ne 0) { throw 'git init do BetterSteamTools falhou.' }
}
# Fetch by URL (not by remote name) so a reused work tree needs no particular remote configured.
$fetchExit = Invoke-Git $WorkDirFull @('fetch', '--depth', '1', 'https://github.com/madoiscool/BetterSteamTools.git', $Commit)
if ($fetchExit -ne 0) { Write-Warning "git fetch falhou (exit $fetchExit); usando o commit local, se existir." }
if ((Invoke-Git $WorkDirFull @('checkout', '-f', '-B', 'btl-build', $Commit)) -ne 0) { throw "git checkout $Commit falhou." }
if ((Invoke-Git $WorkDirFull @('clean', '-fd', '-e', 'build', '-e', 'build-log')) -ne 0) { throw 'git clean falhou.' }
# The upstream tree is LF; a patch checked out as CRLF (core.autocrlf) would not apply, so use an LF copy.
$patchLf = Join-Path ([System.IO.Path]::GetTempPath()) ("btl-hotadd-" + [Guid]::NewGuid().ToString('N') + ".patch")
$utf8 = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($patchLf, [System.IO.File]::ReadAllText($patch, $utf8).Replace("`r`n", "`n"), $utf8)
try {
    if ((Invoke-Git $WorkDirFull @('apply', '--whitespace=nowarn', $patchLf)) -ne 0) { throw "git apply falhou: $patch" }
} finally { Remove-Item -LiteralPath $patchLf -Force -ErrorAction SilentlyContinue }
Write-Host "[ok] Patch aplicado em $WorkDirFull"

# ── vcvars environment + direct cmake invocation ────────────────────────────────
function Get-VcvarsEnvironment {
    param([string]$VcvarsBat)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = Join-Path $env:SystemRoot 'System32\cmd.exe'
    # chcp 65001 makes `set` output UTF-8, so accented paths survive the pipe.
    $psi.Arguments = '/d /s /c "chcp 65001>nul & call "' + $VcvarsBat + '" >nul & set"'
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    # Minimal PATH for the child cmd: the inherited PATH can contain entries like
    # "C:\Program Files (x86)\Steam\ext\bin" whose parentheses break vcvars64.bat's batch parsing.
    $psi.EnvironmentVariables['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot"
    $proc = [System.Diagnostics.Process]::Start($psi)
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    $proc.WaitForExit()
    if ($proc.ExitCode -ne 0) { throw "vcvars64.bat falhou (exit $($proc.ExitCode)): $($errTask.Result)" }
    $envMap = @{}
    foreach ($line in ($outTask.Result -split "`r?`n")) {
        if ($line -match '^([^=]+)=(.*)$') { $envMap[$Matches[1]] = $Matches[2] }
    }
    if (-not $envMap.ContainsKey('INCLUDE') -or -not $envMap.ContainsKey('LIB')) {
        throw 'vcvars64.bat nao exportou INCLUDE/LIB.'
    }
    # Sanitize PATH: drop Steam's ext\bin (parentheses break some VS batch scripts) and put the VS
    # CMake/Ninja dirs first so a clean machine does not depend on Ninja being on the user's PATH.
    $pathParts = @($envMap['PATH'] -split ';' | Where-Object { $_ -and ($_ -notmatch '\\Steam\\ext\\bin') })
    if (Test-Path -LiteralPath $ninjaDir -PathType Container) { $pathParts = @($ninjaDir) + $pathParts }
    if ((Split-Path -Leaf $cmake) -ieq 'cmake.exe') {
        $cmakeDir = Split-Path -Parent $cmake
        if ($cmakeDir) { $pathParts = @($cmakeDir) + $pathParts }
    }
    $envMap['PATH'] = ($pathParts -join ';')
    return $envMap
}

function Format-Arg([string]$a) {
    if ($a -match '[\s"]') { return '"' + ($a -replace '"', '\"') + '"' }
    return $a
}

function Invoke-Tool {
    param([string]$FilePath, [string[]]$ToolArgs, [hashtable]$EnvMap, [string]$LogPath, [string]$Label)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = (($ToolArgs | ForEach-Object { Format-Arg $_ }) -join ' ')
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.WorkingDirectory = $WorkDirFull
    foreach ($k in $EnvMap.Keys) { $psi.EnvironmentVariables[$k] = [string]$EnvMap[$k] }
    $proc = New-Object System.Diagnostics.Process
    $proc.StartInfo = $psi
    [void]$proc.Start()
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    $proc.WaitForExit()
    $text = ($outTask.Result + $errTask.Result)
    try { Add-Content -LiteralPath $LogPath -Value ("=== " + $Label + " (exit " + $proc.ExitCode + ") ===" + [Environment]::NewLine + $text) -Encoding UTF8 } catch { }
    if ($proc.ExitCode -ne 0) {
        Write-Host $text
        throw "$Label falhou (exit $($proc.ExitCode)). Log: $LogPath"
    }
    return $proc.ExitCode
}

$logOn = if ($Logging) { 'ON' } else { 'OFF' }
$toolLog = Join-Path $WorkDirFull 'build-btl.log'
Write-Host '[..] Capturando ambiente do vcvars64...'
$vcEnv = Get-VcvarsEnvironment -VcvarsBat $vcvars
# Fresh configure each time (cache would keep a stale logging/updater setting), then build.
if (-not $KeepBuild) {
    # keep build dir when reusing the work tree would help? Default is a clean, reproducible build.
    $buildDir = Join-Path $WorkDirFull 'build'
    if (Test-Path -LiteralPath $buildDir) { Remove-Item -LiteralPath $buildDir -Recurse -Force }
}
$configureArgs = @('-S', 'src', '-B', 'build', '-G', 'Ninja Multi-Config',
    '-DOPENSTEAMTOOL_VERSION=v1.1.1-btl',
    '-DOST_ENABLE_UPDATER=OFF',
    ('-DOST_PROXY_DLL=' + $proxy.Replace('\', '/')),
    "-DOST_RELEASE_LOGGING=$logOn")
Write-Host '[..] cmake configure...'
[void](Invoke-Tool -FilePath $cmake -ToolArgs $configureArgs -EnvMap $vcEnv -LogPath $toolLog -Label 'cmake configure')
Write-Host '[..] cmake build (Release)...'
[void](Invoke-Tool -FilePath $cmake -ToolArgs @('--build', 'build', '--config', 'Release', '--target', 'OpenSteamTool') -EnvMap $vcEnv -LogPath $toolLog -Label 'cmake build')
Write-Host '[ok] Build concluido'

$rel = Join-Path $WorkDirFull 'build\Release'
$built = Join-Path $rel 'OpenSteamTool.dll'
if (-not (Test-Path -LiteralPath $built -PathType Leaf)) { throw "Saida do build nao encontrada: $built" }
# OpenSteamTool.dll writes its embedded copy into Steam's folder: it has to be that same official file.
$latin = [Text.Encoding]::GetEncoding(28591)
if (-not $latin.GetString([IO.File]::ReadAllBytes($built)).Contains($latin.GetString([IO.File]::ReadAllBytes($proxy)))) {
    throw ('OpenSteamTool.dll must carry, byte for byte, the file given in -DOST_PROXY_DLL (bst\dwmapi.dll, the official one) and ' +
        'write it to the Steam folder when the one there differs. src/CMakeLists.txt has to embed the file OST_PROXY_DLL points to. ' +
        'Embedding the dwmapi target built here is wrong: antivirus programs block it.')
}
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
Copy-Item -LiteralPath (Join-Path $rel 'OpenSteamTool.dll') -Destination (Join-Path $outDir 'OpenSteamTool.dll') -Force
Copy-Item -LiteralPath $proxy -Destination (Join-Path $outDir 'dwmapi.dll') -Force
$ost = Get-Item -LiteralPath (Join-Path $outDir 'OpenSteamTool.dll')
$dwm = Get-Item -LiteralPath (Join-Path $outDir 'dwmapi.dll')
Write-Host "[ok] OpenSteamTool.dll ($($ost.Length) bytes, sha256 $((Get-FileHash -LiteralPath $ost.FullName -Algorithm SHA256).Hash.Substring(0,16))...)"
Write-Host "[ok] dwmapi.dll ($($dwm.Length) bytes, sha256 $((Get-FileHash -LiteralPath $dwm.FullName -Algorithm SHA256).Hash.Substring(0,16))...)"
Write-Host "[ok] Copiados para $outDir"

if ($KeepBuild) {
    Write-Host "[ok] Fontes/build mantidos em $WorkDirFull (-KeepBuild)."
} else {
    try {
        Remove-Item -LiteralPath $WorkDirFull -Recurse -Force -ErrorAction Stop
        Write-Host "[ok] WorkDir temporario removido ($WorkDirFull). Use -KeepBuild para guarda-lo."
    } catch {
        Write-Warning "Nao foi possivel remover $WorkDirFull : $($_.Exception.Message)"
    }
}