<#
.SYNOPSIS
    Builds version.dll, the early loader of BetterOnlineFix, from version.c. Needs the VS 2022 C++ tools.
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
$oldPath = $env:PATH
try {
    Copy-Item -Path (Join-Path $PSScriptRoot 'version.*') -Destination $work
    @('@echo off', ('call "' + $vcvars[0] + '" >nul 2>nul'), 'cd /d "%~dp0"',
      'rc /nologo /fo version.res version.rc || exit /b 1',
      ('cl /nologo /W4 /WX /O1 /GS /MT /guard:cf /Brepro version.c version.res /LD /Fe:version.dll ' +
       '/link /DEF:version.def /guard:cf /DYNAMICBASE /NXCOMPAT /Brepro || exit /b 1')) |
        Set-Content -LiteralPath (Join-Path $work 'build.cmd') -Encoding ASCII
    # Some folders people have in PATH break vcvars64.bat.
    $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
    & "$env:SystemRoot\System32\cmd.exe" /d /c (Join-Path $work 'build.cmd') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "version.dll was not built (exit $LASTEXITCODE)." }
    Copy-Item -LiteralPath (Join-Path $work 'version.dll') -Destination $OutputDir -Force
} finally {
    $env:PATH = $oldPath
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
$dll = Join-Path $OutputDir 'version.dll'
Write-Host "[ok] version.dll ($((Get-Item -LiteralPath $dll).Length) bytes, sha256 $((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLowerInvariant()))"
