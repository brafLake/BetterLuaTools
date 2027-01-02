<#
.SYNOPSIS
    Builds the two DLLs BetterOnlineFix has of its own. Needs the VS 2022 C++ tools and git.
      - version.dll, the early loader, from version.c
      - photon_universal.dll, from the source of uc-online2 (LukeWarmSodas) plus photon-connect.patch
#>
param([string]$OutputDir = '')

$ErrorActionPreference = 'Stop'
if (-not $OutputDir) { $OutputDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'build\loader' }
$vcvars = @(
    @("${env:ProgramFiles(x86)}\Microsoft Visual Studio\2022\BuildTools", "$env:ProgramFiles\Microsoft Visual Studio\2022\Community",
      "$env:ProgramFiles\Microsoft Visual Studio\2022\Professional", "$env:ProgramFiles\Microsoft Visual Studio\2022\Enterprise") |
        ForEach-Object { Join-Path $_ 'VC\Auxiliary\Build\vcvars64.bat' } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
if ($vcvars.Count -eq 0) { throw 'vcvars64.bat (VS 2022 C++ tools) not found.' }

# Built in a folder of its own: only the DLL comes out. /Brepro: the same source and compiler give the same file.
$work = Join-Path ([IO.Path]::GetTempPath()) ('loader-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work, $OutputDir | Out-Null

# The release whose other parts BetterOnlineFix uses. A commit names one exact set of files.
$photonSource = 'https://github.com/LukeWarmSodas/uc-online2.git'
$photonCommit = '72c10a4a5328327a7c2ce1d61cbb5335af7bbcfe'
function Invoke-Git([string[]]$GitArgs) {
    & git -C (Join-Path $work 'uc') -c core.autocrlf=false @GitArgs | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "git $($GitArgs[0]) failed (exit $LASTEXITCODE)." }
}
$oldPath = $env:PATH
try {
    Copy-Item -Path (Join-Path $PSScriptRoot 'version.*') -Destination $work
    @('@echo off', ('call "' + $vcvars[0] + '" >nul 2>nul'), 'cd /d "%~dp0"',
      'rc /nologo /fo version.res version.rc || exit /b 1',
      ('cl /nologo /W4 /WX /O1 /GS /MT /guard:cf /Brepro version.c version.res /LD /Fe:version.dll ' +
       '/link /DEF:version.def /guard:cf /DYNAMICBASE /NXCOMPAT /Brepro || exit /b 1')) |
        Set-Content -LiteralPath (Join-Path $work 'build.cmd') -Encoding ASCII
    & git init -q (Join-Path $work 'uc') | Out-Host
    for ($try = 1; ; $try++) {
        try { Invoke-Git @('fetch', '-q', '--depth', '1', $photonSource, $photonCommit); break }
        catch { if ($try -ge 3) { throw }; Start-Sleep -Seconds (5 * $try) }
    }
    Invoke-Git @('checkout', '-q', $photonCommit)
    Invoke-Git @('apply', '--ignore-whitespace', (Join-Path $PSScriptRoot 'photon-connect.patch'))
    @('@echo off', ('call "' + $vcvars[0] + '" >nul 2>nul'), 'cd /d "%~dp0uc\plugins\photon_universal"',
      ('cl /nologo /O2 /MT /EHsc /MP /utf-8 /GS /guard:cf /Brepro /DNDEBUG /D_WINDOWS /D_USRDLL /D_CRT_SECURE_NO_WARNINGS ' +
       '/I. /I..\..\include /I..\..\include\sdk photon_universal_plugin.cpp il2cpp_runtime.cpp mono_runtime.cpp ' +
       '/LD /Fe:photon_universal.dll /link /LTCG /LIBPATH:..\..\lib libMinHook.x64.lib /guard:cf /DYNAMICBASE /NXCOMPAT /Brepro || exit /b 1')) |
        Set-Content -LiteralPath (Join-Path $work 'build-photon.cmd') -Encoding ASCII
    # Some folders people have in PATH break vcvars64.bat.
    $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
    & "$env:SystemRoot\System32\cmd.exe" /d /c (Join-Path $work 'build.cmd') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "version.dll was not built (exit $LASTEXITCODE)." }
    & "$env:SystemRoot\System32\cmd.exe" /d /c (Join-Path $work 'build-photon.cmd') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "photon_universal.dll was not built (exit $LASTEXITCODE)." }
    Copy-Item -LiteralPath (Join-Path $work 'version.dll'), (Join-Path $work 'uc\plugins\photon_universal\photon_universal.dll') -Destination $OutputDir -Force
} finally {
    $env:PATH = $oldPath
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
foreach ($name in 'version.dll', 'photon_universal.dll') {
    $dll = Join-Path $OutputDir $name
    Write-Host "[ok] $name ($((Get-Item -LiteralPath $dll).Length) bytes, sha256 $((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLowerInvariant()))"
}
