# Run with Windows PowerShell 5.1 or PowerShell 7. Only synthetic files are used.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$patch = Join-Path $repo 'packaging/patch-steam.ps1'
$restore = Join-Path $repo 'packaging/restore-steam.ps1'
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($patch, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw "Patch parse failed: $errors" }
$function = $ast.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Save-OtherSteamLoader' }, $true)
if (-not $function) { throw 'Save-OtherSteamLoader was not found' }
. ([scriptblock]::Create($function.Extent.Text))
function Write-Log([string]$Message) { }
function Assert-Synthetic([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

# Exercise the actual loader restoration block without executing the restore script.
$restoreText = [IO.File]::ReadAllText($restore)
$start = $restoreText.IndexOf('        $loader = Join-Path', [StringComparison]::Ordinal)
$end = $restoreText.IndexOf('        $tomlDst = Join-Path', $start, [StringComparison]::Ordinal)
if ($start -lt 0 -or $end -le $start) { throw 'Restore loader block not found' }
$restoreLoader = [scriptblock]::Create($restoreText.Substring($start, $end - $start))

$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$root = Join-Path $temp ('btl-steamtools-test-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    foreach ($scenario in @('first', 'same', 'newer', 'failed-archive')) {
        $caseDir = Join-Path $root $scenario
        $steamRoot = Join-Path $caseDir 'steam'
        $BackupDir = Join-Path $caseDir 'backup/steam-bst-original'
        $archiveDir = Split-Path -Parent $BackupDir
        [IO.Directory]::CreateDirectory($steamRoot) | Out-Null
        [IO.Directory]::CreateDirectory($BackupDir) | Out-Null
        $loader = Join-Path $steamRoot 'xinput1_4.dll'
        $backup = Join-Path $BackupDir 'xinput1_4.dll'
        [IO.File]::WriteAllText($loader, 'loader-v2')
        if ($scenario -eq 'same') { [IO.File]::WriteAllText($backup, 'loader-v2') }
        if ($scenario -in @('newer', 'failed-archive')) { [IO.File]::WriteAllText($backup, 'loader-v1') }
        $failed = $false
        try {
            $destination = if ($scenario -eq 'failed-archive') { Join-Path $caseDir 'missing/archive' } else { $archiveDir }
            Save-OtherSteamLoader -LoaderPath $loader -BackupPath $backup -ArchiveDir $destination
        } catch {
            $failed = $true
            if ($scenario -ne 'failed-archive') { throw }
        }
        if ($scenario -eq 'failed-archive') {
            Assert-Synthetic $failed 'An inaccessible archive must fail safely'
            Assert-Synthetic (([IO.File]::ReadAllText($loader)) -eq 'loader-v2') 'Source lost on failure'
            Assert-Synthetic (([IO.File]::ReadAllText($backup)) -eq 'loader-v1') 'Old backup lost on failure'
            continue
        }
        Assert-Synthetic (-not [IO.File]::Exists($loader)) 'Source was not removed after backup'
        Assert-Synthetic (([IO.File]::ReadAllText($backup)) -eq 'loader-v2') 'Latest loader was not backed up'
        $archives = @(Get-ChildItem -LiteralPath $archiveDir -Filter 'xinput1_4.previous-*.dll' -File)
        if ($scenario -eq 'newer') {
            Assert-Synthetic ($archives.Count -eq 1) 'Expected one preserved earlier backup'
            Assert-Synthetic (([IO.File]::ReadAllText($archives[0].FullName)) -eq 'loader-v1') 'Earlier backup changed'
        } else {
            Assert-Synthetic ($archives.Count -eq 0) 'Unexpected duplicate archive'
        }
        . $restoreLoader
        Assert-Synthetic (([IO.File]::ReadAllText($loader)) -eq 'loader-v2') 'Restore did not use the latest loader'
    }
    'SteamTools backup tests passed'
} finally {
    $full = [IO.Path]::GetFullPath($root)
    if ([IO.Path]::GetDirectoryName($full) -ine $temp -or [IO.Path]::GetFileName($full) -notmatch '^btl-steamtools-test-[0-9a-f]{32}$') {
        throw 'Unexpected temporary cleanup path'
    }
    [IO.Directory]::Delete($full, $true)
}
