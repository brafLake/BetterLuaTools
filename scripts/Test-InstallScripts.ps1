#Requires -Version 5.1
<# Isolated integration checks. All process and network operations are mocked. #>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('LuaToolsModTest-' + [guid]::NewGuid().ToString('N'))
$oldLocal = $env:LOCALAPPDATA
$oldRoaming = $env:APPDATA
$oldTestFlag = $env:BETTERLUATOOLS_TEST
$env:BETTERLUATOOLS_TEST = '1'   # scripts use mocked Start-Process instead of ShellExecute

function Get-Process { param($Name) }
function Start-Process { param($FilePath, $ArgumentList, $WorkingDirectory) }
function Start-Sleep { param($Milliseconds, $Seconds) }
function Invoke-WebRequest { [pscustomobject]@{ Content = 'mock' } }
function Assert-TestCondition {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}
function Write-TestFile {
    param([string]$Path, [string]$Content)
    [IO.File]::WriteAllText($Path, $Content)
}

try {
    $project = Join-Path $tempRoot 'project'
    $current = Join-Path $tempRoot 'local\LuaTools\current'
    $modDir = Join-Path $tempRoot 'roaming\LuaToolsGui\bpm-mod'
    $env:LOCALAPPDATA = Join-Path $tempRoot 'local'
    $env:APPDATA = Join-Path $tempRoot 'roaming'
    foreach ($dir in @($project, (Join-Path $project 'build'), (Join-Path $project 'frontend'), $current)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    foreach ($script in @('install.ps1', 'uninstall.ps1')) {
        Copy-Item -LiteralPath (Join-Path $root $script) -Destination $project
    }
    $install = Join-Path $project 'install.ps1'
    $uninstall = Join-Path $project 'uninstall.ps1'
    $dll = Join-Path $current 'LuaTools.dll'
    $backup = Join-Path $project 'backup\LuaTools.dll.original'
    Write-TestFile (Join-Path $project 'build\LuaTools.dll') 'modified'
    Write-TestFile (Join-Path $project 'frontend\luatools.js') 'frontend'
    Write-TestFile (Join-Path $project 'frontend\luatools-bpm.js') 'bpm'
    Write-TestFile $dll 'original'
    Write-TestFile (Join-Path $current 'LuaTools.exe') 'mock executable'

    & $install -SkipSteamTools
    Assert-TestCondition ($LASTEXITCODE -eq 2) 'Missing version must stop installation.'
    Assert-TestCondition ((Get-Content -LiteralPath $dll -Raw) -eq 'original') 'Version guard changed the DLL.'
    Write-TestFile (Join-Path $current 'sq.version') '<package xmlns="http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd"><metadata><version>1.3.4</version></metadata></package>'
    & $install -SkipSteamTools
    Assert-TestCondition ((Get-Content -LiteralPath $backup -Raw) -eq 'original') 'Original DLL was not backed up.'
    Assert-TestCondition ((Get-Content -LiteralPath $dll -Raw) -eq 'modified') 'Modified DLL was not installed.'
    & $install -SkipSteamTools
    Assert-TestCondition ((Get-Content -LiteralPath $backup -Raw) -eq 'original') 'Reinstall overwrote the original backup.'
    Write-TestFile (Join-Path $modDir 'user-file.txt') 'keep'
    & $uninstall -SkipSteamTools
    Assert-TestCondition ((Get-Content -LiteralPath $dll -Raw) -eq 'original') 'Original DLL was not restored.'
    Assert-TestCondition (Test-Path -LiteralPath (Join-Path $modDir 'user-file.txt')) 'Uninstall removed an unrelated file.'
    Assert-TestCondition (-not (Test-Path -LiteralPath (Join-Path $modDir 'luatools.js'))) 'Uninstall left a mod frontend.'

    Write-TestFile $dll 'independently updated'
    $failed = $false
    try { & $uninstall -SkipSteamTools } catch { $failed = $true }
    Assert-TestCondition $failed 'Uninstall must protect an independently changed DLL.'
    Assert-TestCondition ((Get-Content -LiteralPath $dll -Raw) -eq 'independently updated') 'Uninstall replaced an unknown DLL.'
    & $uninstall -SkipSteamTools -Force
    Assert-TestCondition ((Get-Content -LiteralPath $dll -Raw) -eq 'original') 'Forced uninstall did not restore the backup.'

    Write-TestFile $dll 'independently updated'
    $updatedHash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
    & $install -SkipSteamTools
    $snapshot = Join-Path (Join-Path $project 'backup') ("LuaTools.dll.preinstall-" + $updatedHash)
    Assert-TestCondition ((Get-Content -LiteralPath $snapshot -Raw) -eq 'independently updated') 'Updated DLL was not preserved.'
    Assert-TestCondition ((Get-Content -LiteralPath $backup -Raw) -eq 'original') 'Existing original backup was overwritten.'

    Remove-Item -LiteralPath $backup
    Write-TestFile $dll 'modified'
    $failed = $false
    try { & $install -SkipSteamTools } catch { $failed = $true }
    Assert-TestCondition $failed 'Installing over a mod without an original backup must fail.'
    Assert-TestCondition (-not (Test-Path -LiteralPath $backup)) 'A modified DLL was backed up as original.'
    # Restore the LuaTools mock state so the BetterSteamTools tests below can run the full installer.
    Write-TestFile $dll 'original'
    Write-TestFile $backup 'original'
    # -- BetterSteamTools (hot-add) install/uninstall against a mocked Steam folder --
    $steamMock = Join-Path $tempRoot 'steam'
    $bstSrcDir = Join-Path $project 'build\bst'
    $bstBackupDir = Join-Path $project 'backup\steam-bst-original'
    foreach ($dir in @($steamMock, $bstSrcDir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    Write-TestFile (Join-Path $steamMock 'steam.exe') 'steam exe'
    Write-TestFile (Join-Path $steamMock 'OpenSteamTool.dll') 'ost original'
    Write-TestFile (Join-Path $steamMock 'dwmapi.dll') 'dwm original'
    Write-TestFile (Join-Path $steamMock 'opensteamtool.toml') "[stats]`r`nenable_api = true`r`n`r`n[lua]`r`npaths = [`"config/stplug-in`"]`r`n"
    Write-TestFile (Join-Path $bstSrcDir 'OpenSteamTool.dll') 'ost mod'
    Write-TestFile (Join-Path $bstSrcDir 'dwmapi.dll') 'dwm mod'

    & $install -SteamDir $steamMock
    Assert-TestCondition ((Get-Content -LiteralPath (Join-Path $steamMock 'OpenSteamTool.dll') -Raw) -eq 'ost mod') 'BST OpenSteamTool.dll not installed.'
    Assert-TestCondition ((Get-Content -LiteralPath (Join-Path $steamMock 'dwmapi.dll') -Raw) -eq 'dwm mod') 'BST dwmapi.dll not installed.'
    Assert-TestCondition ((Get-Content -LiteralPath (Join-Path $bstBackupDir 'OpenSteamTool.dll') -Raw) -eq 'ost original') 'BST OpenSteamTool.dll backup missing.'
    Assert-TestCondition ((Get-Content -LiteralPath (Join-Path $bstBackupDir 'dwmapi.dll') -Raw) -eq 'dwm original') 'BST dwmapi.dll backup missing.'
    $toml = Get-Content -LiteralPath (Join-Path $steamMock 'opensteamtool.toml') -Raw
    Assert-TestCondition ($toml -match '(?m)^enabled = false\s*$') 'opensteamtool.toml did not get [update] enabled = false.'
    Assert-TestCondition ($toml -match '(?m)^enable_api = true\s*$') 'opensteamtool.toml lost its existing content.'
    & $install -SteamDir $steamMock
    Assert-TestCondition ((Get-Content -LiteralPath (Join-Path $bstBackupDir 'OpenSteamTool.dll') -Raw) -eq 'ost original') 'BST reinstall overwrote the original backup.'
    Write-TestFile (Join-Path $steamMock 'opensteamtool.toml') "[stats]`r`nenable_api = true`r`n`r`n[update]`r`nenabled = true`r`n`r`n[lua]`r`npaths = [`"config/stplug-in`"]`r`n"
    & $install -SteamDir $steamMock
    $toml = Get-Content -LiteralPath (Join-Path $steamMock 'opensteamtool.toml') -Raw
    Assert-TestCondition ($toml -match '(?m)^enabled = false\s*$') 'BST toml [update] enabled=true was not disabled.'
    Assert-TestCondition ($toml -notmatch '(?m)^enabled = true\s*$') 'BST toml still has enabled = true.'
    Assert-TestCondition (([regex]::Matches($toml, '(?m)^\[update\]\s*$')).Count -eq 1) 'BST toml got a duplicate [update] section.'
    & $uninstall -SkipSteamTools -Force
    & $uninstall -SteamDir $steamMock
    Assert-TestCondition ((Get-Content -LiteralPath (Join-Path $steamMock 'OpenSteamTool.dll') -Raw) -eq 'ost original') 'BST uninstall did not restore OpenSteamTool.dll.'
    Assert-TestCondition ((Get-Content -LiteralPath (Join-Path $steamMock 'dwmapi.dll') -Raw) -eq 'dwm original') 'BST uninstall did not restore dwmapi.dll.'
    Assert-TestCondition ((Get-Content -LiteralPath (Join-Path $steamMock 'opensteamtool.toml') -Raw) -eq "[stats]`r`nenable_api = true`r`n`r`n[lua]`r`npaths = [`"config/stplug-in`"]`r`n") 'BST uninstall did not restore opensteamtool.toml.'
    & $install -SteamDir $steamMock
    Write-TestFile (Join-Path $steamMock 'dwmapi.dll') 'dwm unknown'
    $failed = $false
    try { & $uninstall -SteamDir $steamMock } catch { $failed = $true }
    Assert-TestCondition $failed 'BST uninstall must protect an independently changed DLL.'
    & $uninstall -SteamDir $steamMock -Force
    Assert-TestCondition ((Get-Content -LiteralPath (Join-Path $steamMock 'dwmapi.dll') -Raw) -eq 'dwm original') 'BST forced uninstall did not restore dwmapi.dll.'

    # -- TOML editor edge cases + pre-flight/no-side-effect checks (audit) --
    $backupDir = Join-Path $project 'backup'
    $backupDll = Join-Path $backupDir 'LuaTools.dll.original'
    function New-SteamMock([string]$Dir, [string]$Toml = '<none>') {
        New-Item -ItemType Directory -Path $Dir -Force | Out-Null
        Write-TestFile (Join-Path $Dir 'steam.exe') 'steam exe'
        Write-TestFile (Join-Path $Dir 'OpenSteamTool.dll') 'ost original'
        Write-TestFile (Join-Path $Dir 'dwmapi.dll') 'dwm original'
        if ($Toml -ne '<none>') { Write-TestFile (Join-Path $Dir 'opensteamtool.toml') $Toml }
    }

    # 1) commented key before the real one must not be touched
    $case1 = Join-Path $tempRoot 'steam-toml-comment'
    New-SteamMock $case1 "[stats]`r`nenable_api = true`r`n`r`n[update]`r`n# enabled = true`r`nenabled = true`r`n"
    & $install -SteamDir $case1
    $t1 = [IO.File]::ReadAllText((Join-Path $case1 'opensteamtool.toml'))
    Assert-TestCondition ($t1 -match '(?m)^# enabled = true\r?$') 'TOML: comment line was modified.'
    Assert-TestCondition ($t1 -match '(?m)^enabled = false\r?$') 'TOML: real key under a comment was not disabled.'
    Assert-TestCondition ($t1 -notmatch '(?m)^enabled = true\r?$') 'TOML: real key stayed true.'
    Assert-TestCondition (([regex]::Matches($t1, '(?m)^\[update\]\r?$')).Count -eq 1) 'TOML: duplicate [update] section.'

    # 2) key in another section + string value containing enabled = true + [update] header with comment + no enabled key
    $case2 = Join-Path $tempRoot 'steam-toml-mixed'
    New-SteamMock $case2 "[stats]`nnota = `"enabled = true`"`nenabled = true`n`n[update] # config`nfoo = 1`n`n[lua]`npaths = [`"config/stplug-in`"]`n"
    & $install -SteamDir $case2
    $t2 = [IO.File]::ReadAllText((Join-Path $case2 'opensteamtool.toml'))
    Assert-TestCondition ($t2.Contains("enabled = true`n`n[update]")) 'TOML: unrelated enabled key in [stats] was changed.'
    Assert-TestCondition ($t2.Contains('nota = "enabled = true"')) 'TOML: string value was corrupted.'
    Assert-TestCondition ($t2 -match '(?m)^enabled = false\n') 'TOML: missing enabled = false inserted in [update].'
    Assert-TestCondition (([regex]::Matches($t2, '(?m)^\[update\]')).Count -eq 1) 'TOML: [update] # config header was duplicated.'
    Assert-TestCondition (-not $t2.Contains("`r")) 'TOML: LF line endings were not preserved.'

    # 3) [Update] case-insensitive + CRLF preserved
    $case3 = Join-Path $tempRoot 'steam-toml-case'
    New-SteamMock $case3 "[stats]`r`nenable_api = true`r`n`r`n[Update]`r`nenabled = true # keep`r`n"
    & $install -SteamDir $case3
    $t3 = [IO.File]::ReadAllText((Join-Path $case3 'opensteamtool.toml'))
    Assert-TestCondition ($t3 -match '(?m)^enabled = false # keep\r?$') 'TOML: [Update] section was not edited (case-insensitive).'
    Assert-TestCondition (([regex]::Matches($t3, '(?m)^\s*\[\s*Update\s*\]\r?$')).Count -eq 1) 'TOML: duplicate section created.'

    # 4) generated-from-scratch toml is removed by uninstall (no original existed)
    $tomlBakPath = Join-Path $bstBackupDir 'opensteamtool.toml'
    $tomlMarkerPath = Join-Path $bstBackupDir 'opensteamtool.toml.created'
    if (Test-Path -LiteralPath $tomlBakPath) { Remove-Item -LiteralPath $tomlBakPath -Force }
    if (Test-Path -LiteralPath $tomlMarkerPath) { Remove-Item -LiteralPath $tomlMarkerPath -Force }
    $case4 = Join-Path $tempRoot 'steam-toml-generated'
    New-SteamMock $case4
    & $install -SteamDir $case4
    Assert-TestCondition (Test-Path -LiteralPath (Join-Path $case4 'opensteamtool.toml')) 'TOML: from-scratch opensteamtool.toml was not created.'
    Assert-TestCondition (Test-Path -LiteralPath $tomlMarkerPath) 'TOML: created marker missing.'
    & $uninstall -SteamDir $case4
    Assert-TestCondition (-not (Test-Path -LiteralPath (Join-Path $case4 'opensteamtool.toml'))) 'TOML: generated opensteamtool.toml was not removed by uninstall.'

    # 5) read-only toml is rejected in pre-flight (no DLL replaced, Steam not touched)
    $case5 = Join-Path $tempRoot 'steam-toml-readonly'
    New-SteamMock $case5 "[stats]`r`n`r`n[update]`r`nenabled = true`r`n"
    Set-ItemProperty -LiteralPath (Join-Path $case5 'opensteamtool.toml') -Name IsReadOnly -Value $true
    $failed = $false
    try { & $install -SteamDir $case5 } catch { $failed = $true }
    Assert-TestCondition $failed 'Install must reject a read-only opensteamtool.toml.'
    Assert-TestCondition ((Get-Content -LiteralPath (Join-Path $case5 'OpenSteamTool.dll') -Raw) -eq 'ost original') 'Read-only toml failure still replaced the Steam DLL.'
    Set-ItemProperty -LiteralPath (Join-Path $case5 'opensteamtool.toml') -Name IsReadOnly -Value $false

    # 6) invalid -SteamDir fails BEFORE changing LuaTools (install and uninstall)
    $missingSteam = Join-Path $tempRoot 'steam-does-not-exist'
    Write-TestFile $dll 'original'
    Write-TestFile $backup 'original'
    $failed = $false
    try { & $install -SteamDir $missingSteam } catch { $failed = $true }
    Assert-TestCondition $failed 'Install with an invalid -SteamDir must fail.'
    Assert-TestCondition ((Get-Content -LiteralPath $dll -Raw) -eq 'original') 'Invalid -SteamDir still installed the LuaTools DLL.'
    & $install -SteamDir $steamMock
    Assert-TestCondition ((Get-Content -LiteralPath $dll -Raw) -eq 'modified') 'Install to the valid mock Steam failed.'
    $failed = $false
    try { & $uninstall -SteamDir $missingSteam } catch { $failed = $true }
    Assert-TestCondition $failed 'Uninstall with an invalid -SteamDir must fail.'
    Assert-TestCondition ((Get-Content -LiteralPath $dll -Raw) -eq 'modified') 'Invalid -SteamDir uninstall still restored the LuaTools DLL (Steam was touched first).'

    # 7) -Force uninstall snapshots an independently changed LuaTools DLL before restoring
    Write-TestFile $dll 'independent v2'
    $indHash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
    & $uninstall -SkipSteamTools -Force
    $indSnap = Join-Path $backupDir ('LuaTools.dll.preuninstall-' + $indHash)
    Assert-TestCondition ((Get-Content -LiteralPath $indSnap -Raw) -eq 'independent v2') 'Forced uninstall did not preserve the independent LuaTools DLL.'
    Assert-TestCondition ((Get-Content -LiteralPath $dll -Raw) -eq 'original') 'Forced uninstall did not restore the LuaTools DLL.'

    # 8) missing LuaTools backup does not block removing the mod frontends / Steam part
    & $install -SkipSteamTools
    $backupHold = $backupDll + '.hold'
    Move-Item -LiteralPath $backupDll -Destination $backupHold -Force
    $failed = $false
    try { & $uninstall -SkipSteamTools } catch { $failed = $true }
    Assert-TestCondition (-not $failed) 'Uninstall must not abort when the LuaTools original backup is missing.'
    Assert-TestCondition (-not (Test-Path -LiteralPath (Join-Path $modDir 'luatools.js'))) 'Uninstall without backup left the mod frontend.'
    Move-Item -LiteralPath $backupHold -Destination $backupDll -Force

    Write-Host '[ok] Testes isolados de instalacao e desinstalacao concluidos.'
} finally {
    $env:LOCALAPPDATA = $oldLocal
    $env:APPDATA = $oldRoaming
    $env:BETTERLUATOOLS_TEST = $oldTestFlag
    if (Test-Path -LiteralPath $tempRoot) {
        $resolved = (Resolve-Path -LiteralPath $tempRoot).Path
        $expected = [IO.Path]::GetFullPath($tempRoot)
        if ([string]::Equals($resolved, $expected, [StringComparison]::OrdinalIgnoreCase)) {
            [IO.Directory]::Delete($resolved, $true)
        } else { throw "Caminho temporario inesperado: $resolved" }
    }
}
