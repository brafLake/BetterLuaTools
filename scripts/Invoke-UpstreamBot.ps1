#Requires -Version 5.1
<#
    BetterLuaTools - update bot. Brings new versions of the two projects we are built on into ours:

      madoiscool/LuaTools          the app      -> git merge of the new tag
      madoiscool/BetterSteamTools  the Steam DLL -> bst\btl-hotadd.patch moved to the new tag

    Steps: merge, let an AI resolve conflicts and adapt our code, compile the DLL, run every test,
    give failures back to the AI, have a second read-only AI pass review the result, build the release package.

    This script only prepares: it writes everything to -OutDir and sends nothing. Publishing is done by
    .github\workflows\upstream-bot.yml, in another job, after the package was installed and started on a
    clean Windows. The AI can only read and edit files; commands, git and GitHub are out of its reach.

      .\scripts\Invoke-UpstreamBot.ps1 -CheckOnly    # only say whether there is something new
      .\scripts\Invoke-UpstreamBot.ps1               # prepare the update in %TEMP%\betterluatools-bot\out
      .\scripts\Invoke-UpstreamBot.ps1 -ReleaseNow   # also when upstream has nothing new: release our own work
#>
[CmdletBinding()]
param(
    [string]$Reasoning = 'max',
    [string]$Repository = 'brafLake/BetterLuaTools',
    [string]$BaseBranch = 'betterluatools',
    [string]$AppUpstream = 'https://github.com/madoiscool/LuaTools.git',
    [string]$DllUpstream = 'https://github.com/madoiscool/BetterSteamTools.git',
    [string]$AppTag = '',
    [string]$DllCommit = '',
    [string]$WorkDir = '',
    [string]$OutDir = '',
    [int]$MaxFixes = 4,
    [int]$AiMinutes = 40,
    [switch]$CheckOnly,
    [switch]$ReleaseNow,
    [ValidatePattern('^(\d+\.\d+\.\d+)?$')][string]$Version = ''
)

$ErrorActionPreference = 'Stop'
if (-not $CheckOnly) { . (Join-Path $PSScriptRoot 'AiTask.ps1') } # takes the keys out of the environment
$utf8 = New-Object System.Text.UTF8Encoding($false)
$work = if ($WorkDir) { $WorkDir } else { Join-Path $env:TEMP 'betterluatools-bot' }
$out = if ($OutDir) { $OutDir } else { Join-Path $work 'out' }
$repo = Join-Path $work 'repo'
$src = Join-Path $work 'bst'
$log = Join-Path $work 'bot.log'
New-Item -ItemType Directory -Force -Path $work | Out-Null
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
New-Item -ItemType Directory -Force -Path $out | Out-Null

# Only the AI gets the key. The code we compile and test comes from other people and must not see it.

function Write-Step([string]$Text) {
    Write-Host $Text
    Add-Content -LiteralPath $log -Value ((Get-Date -Format 's') + ' ' + $Text) -Encoding UTF8
}
function Write-Text([string]$Path, [string]$Text) { [IO.File]::WriteAllText($Path, $Text, $utf8) }
function Read-Text([string]$Path) { [IO.File]::ReadAllText($Path, $utf8) }

# Native tools write progress to stderr, which PowerShell 5.1 turns into an error under 'Stop'.
function Invoke-Native([string]$Exe, [string[]]$Arguments, [switch]$AllowFail) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $lines = @(& $Exe @Arguments 2>&1 | ForEach-Object { "$_" }); $code = $LASTEXITCODE }
    finally { $ErrorActionPreference = $prev }
    if ($code -ne 0 -and -not $AllowFail) { throw "$Exe $($Arguments -join ' ') falhou (exit $code): $($lines -join ' ')" }
    return [pscustomobject]@{ Code = $code; Lines = $lines; Text = ($lines -join "`n") }
}
function Invoke-Git([string]$Dir, [string[]]$A, [switch]$AllowFail) {
    # No hooks: nothing written into a work tree may run by itself.
    Invoke-Native 'git' (@('-C', $Dir, '-c', 'core.hooksPath=NUL', '-c', 'core.quotePath=false') + $A) -AllowFail:$AllowFail
}
function Open-Clone([string]$Dir, [string]$Url) {
    if (-not (Test-Path -LiteralPath (Join-Path $Dir '.git'))) {
        [void](Invoke-Native 'git' @('clone', '--quiet', '--no-tags', '-c', 'core.autocrlf=false', $Url, $Dir))
    }
    [void](Invoke-Git $Dir @('config', 'user.name', 'github-actions[bot]'))
    [void](Invoke-Git $Dir @('config', 'user.email', '41898282+github-actions[bot]@users.noreply.github.com'))
}
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
function Get-GitHub([string]$Path) {
    $headers = @{ 'User-Agent' = 'betterluatools-bot'; Accept = 'application/vnd.github+json' }
    if ($env:GH_TOKEN) { $headers.Authorization = "Bearer $env:GH_TOKEN" }
    return Invoke-RestMethod -Uri "https://api.github.com/repos/$Path" -Headers $headers -UseBasicParsing
}
# The release upstream marks as latest. Not the highest tag: BetterSteamTools still carries higher ones from
# the project it was forked from. Loose commits between releases are ignored.
function Get-LatestTag([string]$Url) {
    $tag = [string](Get-GitHub (($Url -replace '^https://github\.com/', '' -replace '\.git$', '') + '/releases/latest')).tag_name
    if ($tag -notmatch '^v?\d+(\.\d+)+$') { throw "Versao inesperada em ${Url}: $tag" }
    return $tag
}
function Limit([string]$Text, [int]$Max) {
    if ($Text.Length -gt $Max) { return $Text.Substring(0, $Max) + "`n[cut here, read the files for the rest]" }
    return $Text
}

# -- Something new? -----------------------------------------------------------------------------------
Open-Clone $repo "https://github.com/$Repository.git"
[void](Invoke-Git $repo @('merge', '--abort') -AllowFail)
[void](Invoke-Git $repo @('fetch', '--quiet', '--no-tags', '--prune', 'origin'))
[void](Invoke-Git $repo @('checkout', '-q', '-f', '-B', 'bot/work', "origin/$BaseBranch"))
[void](Invoke-Git $repo @('clean', '-fdq'))
$base = (Invoke-Git $repo @('rev-parse', 'HEAD')).Text.Trim()

if (-not $AppTag) { $AppTag = Get-LatestTag $AppUpstream }
[void](Invoke-Git $repo @('fetch', '--quiet', '--no-tags', $AppUpstream, "+refs/tags/${AppTag}:refs/btl/app"))
$appNew = (Invoke-Git $repo @('merge-base', '--is-ancestor', 'refs/btl/app', 'HEAD') -AllowFail).Code -ne 0

$buildScript = Join-Path $repo 'bst\build-bst-release.ps1'
$patch = Join-Path $repo 'bst\btl-hotadd.patch'
if ((Read-Text $buildScript) -notmatch "\[string\]\`$Commit = '([0-9a-f]{40})'") { throw 'Commit fixado nao encontrado em build-bst-release.ps1.' }
$pinned = $Matches[1]
Open-Clone $src $DllUpstream
[void](Invoke-Git $src @('fetch', '--quiet', '--tags', '--force', 'origin'))
$dllTag = ''
if (-not $DllCommit) {
    $dllTag = Get-LatestTag $DllUpstream
    $DllCommit = (Invoke-Git $src @('rev-parse', "refs/tags/$dllTag^{commit}")).Text.Trim()
}
if ($DllCommit -notmatch '^[0-9a-f]{40}$') { throw 'Versao do BetterSteamTools invalida.' }
$dllNew = $DllCommit -ne $pinned
$dllName = if ($dllTag) { $dllTag } else { $DllCommit.Substring(0, 7) }

$what = @()
if ($appNew) { $what += "LuaTools $AppTag" }
if ($dllNew) { $what += "BetterSteamTools $dllName" }
if ($env:GITHUB_OUTPUT) { Add-Content -LiteralPath $env:GITHUB_OUTPUT -Value "new=$(($what.Count -gt 0 -or $ReleaseNow).ToString().ToLower())", "title=$($what -join ' + ')" -Encoding Ascii }
if (-not $what -and -not $ReleaseNow) { Write-Step "[ok] Nada novo: LuaTools $AppTag e BetterSteamTools $dllName ja estao no nosso."; return }
$title = if ($what) { $what -join ' + ' } else { 'our own changes' }
Write-Step "[..] Versao nova: $title"
if ($CheckOnly) { return }

# -- The AI -------------------------------------------------------------------------------------------
if ($what) { $aiTool = Find-AiTool }

# What it has to know, in every task: who it is, what must survive, how to work. Plain text, meant to be edited.
$rules = Read-Text (Join-Path $PSScriptRoot 'ai-briefing.md')

# The tool would load configuration found in the code it works on, with the key in reach.
function Remove-AgentConfig([string]$Dir) {
    Get-ChildItem -LiteralPath $Dir -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -in $AiSetup.ignore -and $_.FullName -notmatch '\\\.git\\' } |
        Sort-Object { $_.FullName.Length } -Descending | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
}
function Invoke-Ai([string]$Dir, [string]$Task, [string[]]$Files, [bool]$CanEdit, [string]$MustMatch) {
    Remove-AgentConfig $Dir
    $promptFile = Join-Path $work 'task.md'
    Write-Text $promptFile "$Task`n`n$rules"
    Copy-AiContext $Dir (@($promptFile) + $context + $Files)
    for ($n = 1; $n -le 4; $n++) {
        $source = $AiSources[($n - 1) % $AiSources.Count]
        Write-Step "[..] Chamando a IA (tentativa $n)..."
        $result = Invoke-AiTool -Exe $aiTool -Dir $Dir -Source $source -Reasoning $Reasoning -Title "BetterLuaTools bot: $title" -CanEdit $CanEdit -Minutes $AiMinutes
        Add-Content -LiteralPath (Join-Path $out 'ai.log') -Value "===== $(Get-Date -Format s)`n$($result.Text)" -Encoding UTF8
        # An answer without the line we asked for means it stopped halfway, even when the exit code is 0.
        if ($result.Code -eq 0 -and $result.Text -cmatch $MustMatch) { return $result.Text }
        Write-Step "[!!] Resposta incompleta da IA (tentativa $n, saida $($result.Code))."
        Start-Sleep -Seconds (20 * $n)
    }
    throw "A IA nao deu uma resposta completa. Veja $out\ai.log"
}

# Files the AI changed, whatever was already changed by the merge.
function Get-Tree([string]$Dir) {
    [void](Invoke-Git $Dir @('add', '-A'))
    return (Invoke-Git $Dir @('write-tree')).Text.Trim()
}
function Invoke-Editor([string]$Dir, [string]$Allowed, [string]$Task, [string[]]$Files) {
    Remove-AgentConfig $Dir # before looking: one that upstream brought is not a change the AI made
    $before = if ((Invoke-Git $Dir @('diff', '--name-only', '--diff-filter=U')).Text) {
        [void](Invoke-Git $Dir @('add', '-A')); (Invoke-Git $Dir @('write-tree')).Text.Trim()
    } else { Get-Tree $Dir }
    $answer = Invoke-Ai $Dir ($Task + "`n`nEnd your answer with a line that says exactly: DONE") $Files $true '(?m)^\W*DONE\W*$'
    $after = Get-Tree $Dir
    $touched = @((Invoke-Git $Dir @('diff', '--name-only', $before, $after)).Lines | Where-Object { $_ })
    $outside = @($touched | Where-Object { $_ -notmatch $Allowed })
    if ($outside) { throw "A IA mexeu onde nao podia: $($outside -join ', ')" }
    $left = Invoke-Git $Dir @('grep', '--cached', '-lE', '^(<{7}|>{7}|\|{7})( |$)') -AllowFail
    if ($left.Code -eq 0) { throw "Sobraram marcas de conflito: $($left.Lines -join ', ')" }
    Write-Step "[ok] A IA alterou $($touched.Count) arquivo(s)."
    return $answer
}
$appAllowed = '^(src|frontend|tests|packaging|licenses)/|^(THIRD-PARTY-NOTICES\.md|LuaToolsGui\.sln)$'
$dllAllowed = '^src/'

# What the AI gets besides the folder it works in: how we are built, and everything that is ours.
$architecture = Join-Path $work 'architecture.md'
$oursFile = Join-Path $work 'our-changes.diff'
Copy-Item -LiteralPath (Join-Path $repo 'doc\ARCHITECTURE.md') -Destination $architecture -Force
$old = (Invoke-Git $repo @('merge-base', $base, 'refs/btl/app')).Text.Trim()
Write-Text $oursFile (Limit ("Everything BetterLuaTools changed on top of upstream LuaTools`n`n" +
    (Invoke-Git $repo @('diff', '--stat', $old, $base, '--', 'src', 'frontend', 'tests', 'packaging')).Text + "`n`n" +
    (Invoke-Git $repo @('diff', $old, $base, '--', 'src/*.cs', 'src/*.xaml', 'packaging')).Text) 500000)
$context = @($architecture, $oursFile)

# -- Say hi -----------------------------------------------------------------------------------------------
# Without credit, key or model nothing below can work: find that out in a minute, not after an hour.
if ($what) {
    $hello = Invoke-Ai $repo (@"
Say hi. A new version is out: $title. Do not edit anything yet.
Answer in Brazilian Portuguese, in at most 12 short lines. The first line starts with "OI" and says which update you are
about to work on. Then say in your own words what you will do, step by step, and what of ours you must not lose.
End your answer with a line that says exactly: READY
"@) @() $false '(?ms)^\W*OI\b.*^\W*READY\W*$'
    Write-Step "[ok] A IA respondeu:`n$([regex]::Match($hello, '(?ms)^\W*OI\b.*^\W*READY').Value)"
}

# -- LuaTools: merge the new tag ------------------------------------------------------------------------
$appChanges = Join-Path $work 'app-changes.txt'
$dllChanges = Join-Path $work 'dll-changes.txt'
Remove-Item -LiteralPath $appChanges, $dllChanges -ErrorAction SilentlyContinue
if ($appNew) {
    [void](Invoke-Git $repo @('merge', '--no-ff', '--no-commit', 'refs/btl/app') -AllowFail)
    if (-not (Test-Path -LiteralPath (Join-Path $repo '.git\MERGE_HEAD'))) { throw "O git nao conseguiu juntar o LuaTools $AppTag." }
    # Ours always wins here: automation and documents describe this fork, not upstream.
    foreach ($path in @('.github', 'scripts', 'doc', 'CHANGELOG.md', 'README.md', 'README.es.md', 'README.pt-BR.md', 'README.ru.md', 'README.zh-CN.md', 'CONTRIBUTING.md')) {
        [void](Invoke-Git $repo @('rm', '-r', '-q', '-f', '--ignore-unmatch', '--', $path) -AllowFail)
        [void](Invoke-Git $repo @('checkout', 'HEAD', '--', $path) -AllowFail)
    }
    $conflicts = @((Invoke-Git $repo @('diff', '--name-only', '--diff-filter=U')).Lines | Where-Object { $_ })
    Write-Step "[..] LuaTools $AppTag juntado, conflitos: $(if ($conflicts) { $conflicts -join ', ' } else { 'nenhum' })"
    Write-Text $appChanges (Limit ((Invoke-Git $repo @('log', '--stat', '--format=%h %ad %s', '--date=short', "$old..refs/btl/app")).Text +
        "`n`n" + (Invoke-Git $repo @('diff', $old, 'refs/btl/app', '--', 'src', 'frontend', 'tests')).Text) 600000)
    # A conflict outside the usual folders (.gitignore, LICENSE...) has to be resolved too, or no run ever ends.
    # The repairs and the review below see the same file changed, so they get the same list.
    $appAllowed = (@($appAllowed) + @($conflicts | ForEach-Object { '^' + [regex]::Escape($_) + '$' })) -join '|'
    [void](Invoke-Editor $repo $appAllowed (@"
This folder is BetterLuaTools (C#/.NET 8 WPF app plus JavaScript in frontend/). Upstream LuaTools $AppTag was just
merged into it. The file $AiFolder/app-changes.txt has what upstream changed since our last merge.
$(if ($conflicts) { "Resolve the conflict markers in: " + ($conflicts -join ', ') + "." } else { "Git found no conflicts." })
Then check every upstream change against our own code: renamed or removed members, new parameters, changed meaning,
new texts that need our translations, new updater or download addresses that would bring the original app back.
"@) @($appChanges))
}

# -- BetterSteamTools: move our patch ---------------------------------------------------------------------
$patchLf = Join-Path $work 'current.patch'
Write-Text $patchLf (Read-Text $patch).Replace("`r`n", "`n")
if ($dllNew) {
    [void](Invoke-Git $src @('checkout', '-q', '-f', '--detach', $DllCommit))
    [void](Invoke-Git $src @('clean', '-fdxq'))
    $applied = Invoke-Git $src @('apply', '--3way', '--whitespace=nowarn', $patchLf) -AllowFail
    $conflicts = @((Invoke-Git $src @('diff', '--name-only', '--diff-filter=U')).Lines | Where-Object { $_ })
    if ($applied.Code -ne 0 -and -not $conflicts) { throw "O patch nao pode ser aplicado: $($applied.Text)" }
    Write-Step "[..] Patch no BetterSteamTools $dllName, conflitos: $(if ($conflicts) { $conflicts -join ', ' } else { 'nenhum' })"
    Write-Text $dllChanges (Limit ((Invoke-Git $src @('log', '--stat', '--format=%h %ad %s', '--date=short', "$pinned..$DllCommit") -AllowFail).Text +
        "`n`n" + (Invoke-Git $src @('diff', $pinned, $DllCommit, '--', 'src') -AllowFail).Text) 600000)
    [void](Invoke-Editor $src $dllAllowed (@"
This folder is BetterSteamTools $dllName, a C++ DLL for Windows, with our patch just merged in. In ${AiFolder}: our
patch as it was (current.patch) and what upstream changed (dll-changes.txt).
$(if ($conflicts) { "Resolve the conflict markers in: " + ($conflicts -join ', ') + "." } else { "Git found no conflicts." })
Then check that our code still uses functions, structures and call order that exist and mean the same.
Everything current.patch does has to keep working, also where upstream moved or removed what it relied on.
build-bst-release.ps1 is how the DLL is built and checked: every option it gives to cmake must still have its effect.
"@) @($patchLf, $dllChanges, $buildScript))
}
function Save-Patch {
    if (-not $dllNew) { return }
    [void](Invoke-Git $src @('add', '-A'))
    $file = Join-Path $work 'new.patch'
    [void](Invoke-Git $src @('diff', '--cached', '--no-color', '--no-ext-diff', "--output=$file", $DllCommit, '--', 'src'))
    $text = Read-Text $file
    if ($text.Length -lt 1000) { throw 'O patch novo saiu vazio.' }
    Write-Text $patch $text
    Write-Text $buildScript (Read-Text $buildScript).Replace($pinned, $DllCommit)
}

# -- Checks -----------------------------------------------------------------------------------------------
$dotnet = Join-Path $env:LOCALAPPDATA 'dotnet8sdk\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }
$testCount = { param($text) if ($text -match '(?:Total|Total de testes):\s*(\d+)') { [int]$Matches[1] } else { 0 } }
$testProject = Join-Path $repo 'tests\LuaToolsGui.Tests\LuaToolsGui.Tests.csproj'
# What the AI could get wrong while every test still passes, because tests are files it may edit too.
function Get-BrokenPromise {
    $marks = { param($rev) @((Invoke-Git $repo (@('grep', '-hE', '^\s*(\[(Fact|Theory|InlineData)|test\()') + $rev + @('--', 'tests')) -AllowFail).Lines).Count }
    $before = & $marks @($base); $now = & $marks @()
    if ($now -lt $before) { return "tests were removed: there were $before cases, now $now" }
    $config = Read-Text (Join-Path $repo 'src\LuaToolsGui\AppConfig.cs')
    if ($config -notmatch '(?s)GithubReleasesRepos\s*=\s*\[(.*?)\];' -or @([regex]::Matches($Matches[1], '(?m)^\s*"([^"]+)"') | Where-Object { $_.Groups[1].Value -ne 'https://github.com/brafLake/BetterLuaTools' }).Count -gt 0) {
        return 'AppConfig.GithubReleasesRepos must list only https://github.com/brafLake/BetterLuaTools'
    }
    if ((Read-Text $buildScript) -notmatch 'OST_ENABLE_UPDATER=OFF') { return 'the DLL must be built without its own updater' }
    return ''
}

function Test-All {
    Save-Patch
    Write-Step '[..] Compilando a DLL...'
    $r = Invoke-Native 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $buildScript, '-WorkDir', (Join-Path $work 'build')) -AllowFail
    if ($r.Code -ne 0) { return [pscustomobject]@{ Name = 'DLL build'; Dll = $true; Lines = $r.Lines } }
    Write-Step '[..] Rodando os testes...'
    $env:DOTNET_CLI_UI_LANGUAGE = 'en'
    $r = Invoke-Native $dotnet @('test', $testProject, '-c', 'Release', '--nologo', '-v', 'minimal') -AllowFail
    if ($r.Code -ne 0) { return [pscustomobject]@{ Name = 'C# build and tests'; Dll = $false; Lines = $r.Lines } }
    $script:tests = & $testCount $r.Text
    if ($script:tests -lt 300) { return [pscustomobject]@{ Name = "C# tests: only $($script:tests) ran, there were more than 300"; Dll = $false; Lines = $r.Lines } }
    $broken = Get-BrokenPromise
    if ($broken) { return [pscustomobject]@{ Name = $broken; Dll = $false; Lines = @($broken) } }
    foreach ($js in @('luatools.js', 'luatools-bpm.js')) {
        $r = Invoke-Native 'node' @('--check', (Join-Path $repo "frontend\$js")) -AllowFail
        if ($r.Code -ne 0) { return [pscustomobject]@{ Name = "syntax of frontend/$js"; Dll = $false; Lines = $r.Lines } }
    }
    $suites = @(Get-ChildItem -LiteralPath (Join-Path $repo 'tests') -Filter '*.test.js' -File | ForEach-Object { $_.FullName })
    $r = Invoke-Native 'node' (@('--test') + $suites) -AllowFail
    if ($r.Code -ne 0) { return [pscustomobject]@{ Name = 'JavaScript tests'; Dll = $false; Lines = $r.Lines } }
    $r = Invoke-Native 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repo 'tests\steamtools-backup.test.ps1')) -AllowFail
    if ($r.Code -ne 0) { return [pscustomobject]@{ Name = 'tests/steamtools-backup.test.ps1'; Dll = $false; Lines = $r.Lines } }
    Push-Location $repo
    try { $r = Invoke-Native 'python' @('scripts/check-i18n.py') -AllowFail } finally { Pop-Location }
    if ($r.Code -ne 0) { return [pscustomobject]@{ Name = 'translations (scripts/check-i18n.py)'; Dll = $false; Lines = $r.Lines } }
    return $null
}
$errorsFile = Join-Path $work 'errors.txt'
function Repair {
    for ($try = 1; ; $try++) {
        $failed = Test-All
        if (-not $failed) { Write-Step "[ok] Compilou e passou em $($script:tests) testes."; return }
        Write-Step "[!!] Falhou: $($failed.Name)"
        if ($try -gt $MaxFixes) { throw "Continua falhando depois de $MaxFixes correcoes: $($failed.Name). Veja $errorsFile" }
        $lines = @($failed.Lines | Where-Object { $_ -match 'error|fail|warning C|Assert|Expected|Actual|falhou|\.cs:line' } | Select-Object -Unique -First 120)
        if ($lines.Count -lt 3) { $lines = @($failed.Lines | Select-Object -Last 120) }
        Write-Text $errorsFile ($lines -join "`n")
        if (-not $what) { throw "O nosso proprio codigo nao passou: $($failed.Name). $($lines -join ' ')" }
        $dir = $repo; $allowed = $appAllowed; $files = @($errorsFile, $appChanges, $dllChanges)
        if ($failed.Dll) {
            if (-not $dllNew) { $r = $failed.Lines -join "`n"; Write-Host $r; throw 'A DLL que nao mudou deixou de compilar; o problema e do ambiente.' }
            $dir = $src; $allowed = $dllAllowed; $files += $patchLf, $buildScript
        }
        [void](Invoke-Editor $dir $allowed "After the update to $title this check fails: $($failed.Name). The output is in $AiFolder/errors.txt. Fix the cause." $files)
    }
}
Repair

# -- Second opinion, read-only ----------------------------------------------------------------------------
function Get-Review {
    [void](Invoke-Git $repo @('add', '-A'))
    $ours = Join-Path $work 'result.diff'
    $text = "# Our repository after the update`n" + (Invoke-Git $repo @('diff', '--cached', 'HEAD', '--', 'src', 'frontend', 'tests', 'packaging', 'bst')).Text
    Write-Text $ours (Limit $text 600000)
    return Invoke-Ai $repo (@"
You review an automatic update of BetterLuaTools to $title before it is published to every user. It compiles and all
tests pass, so look for what those do not show: something of ours that was lost or changed by the merge, an upstream
change that was not carried over, a crash, a wrong condition, a Steam hook that no longer matches.
In ${AiFolder}: the resulting change (result.diff), our DLL patch before (current.patch) and what upstream changed.
You cannot edit. Judge only this update, not older code. Reject only for a concrete problem you can point to.

Finish with exactly this block, the notes in English for people who use the program (at most 8 short Markdown list
items saying what this update really brings them; no links, no promises, no internal names):

VERDICT: APPROVED      (or: VERDICT: REJECTED, with file, line and problem listed above it)
NOTES:
- ...
END
"@) @($ours, $patchLf, $appChanges, $dllChanges) $false '(?s)VERDICT:\W*(APPROVED|REJECTED).*NOTES:.*\S.*END'
}
$review = ''
for ($round = 1; $what; $round++) {
    $review = Get-Review
    $verdict = [regex]::Matches($review, 'VERDICT:\W*(APPROVED|REJECTED)') | Select-Object -Last 1
    if ($verdict.Groups[1].Value -eq 'APPROVED') { break }
    Write-Step "[!!] A revisao reprovou (rodada $round)."
    if ($round -ge 3) { throw "A revisao continua reprovando. Veja $out\ai.log" }
    Write-Text $errorsFile $review
    $task = "A reviewer found problems in the update to $title. They are in $AiFolder/errors.txt. Check each one and fix those that are real, in this folder only."
    [void](Invoke-Editor $repo $appAllowed $task @($errorsFile, $appChanges, $dllChanges))
    if ($dllNew) { [void](Invoke-Editor $src $dllAllowed $task @($errorsFile, $patchLf, $dllChanges)) }
    Repair
}
if ($what) { Write-Step '[ok] Revisao aprovada.' }
$notesText = [regex]::Match($review, '(?s)VERDICT:\W*APPROVED.*?NOTES:\s*(.*?)\s*\bEND\b').Groups[1].Value.Trim()
if ($notesText.Length -gt 3000) { $notesText = $notesText.Substring(0, 3000) }

# -- Release package ----------------------------------------------------------------------------------------
# Plain v1.0.x tags are mixed with the ones inherited from LuaTools, so ours are named btl-v1.0.x.
$last = Get-GitHub "$Repository/releases?per_page=100" | ForEach-Object { $_ } | Where-Object { $_.tag_name -match '^(btl-)?v\d+\.\d+\.\d+$' } |
    ForEach-Object { [version]($_.tag_name -replace '^(btl-)?v', '') } | Sort-Object | Select-Object -Last 1
if (-not $last) { throw 'Nao achei a nossa ultima versao.' }
$taken = (Invoke-Native 'git' @('ls-remote', '--tags', '--refs', "https://github.com/$Repository.git")).Lines | ForEach-Object { $_ -replace '^.*refs/tags/', '' }
$next = $last.Build + 1
while ($taken -contains "btl-v$($last.Major).$($last.Minor).$next") { $next++ }
if (-not $Version) { $Version = "$($last.Major).$($last.Minor).$next" }
if ([version]$Version -le $last) { throw "A versao $Version nao e maior que a ultima, $last." }

# Building the same source twice gives different bytes, and every different DLL costs people a Steam restart:
# while bst\ is what the last release was built from, its DLLs go out again.
$lastTag = "btl-v$last"
$mark = Invoke-Git $repo @('fetch', '-q', '--depth', '1', "https://github.com/$Repository.git", "refs/tags/${lastTag}:refs/tags/$lastTag") -AllowFail
if ($mark.Code -eq 0 -and (Invoke-Git $repo @('diff', '--quiet', $lastTag, '--', 'bst') -AllowFail).Code -eq 0) {
    $old = Join-Path $work 'last-release.zip'
    $oldDir = Join-Path $work 'last-release'
    if (Test-Path -LiteralPath $oldDir) { Remove-Item -LiteralPath $oldDir -Recurse -Force }
    Invoke-WebRequest -Uri "https://github.com/$Repository/releases/download/$lastTag/BetterLuaTools-$last-full.nupkg" -OutFile $old -UseBasicParsing
    Expand-Archive -LiteralPath $old -DestinationPath $oldDir
    foreach ($dll in 'OpenSteamTool.dll', 'dwmapi.dll') {
        Copy-Item -LiteralPath (Join-Path $oldDir "lib\app\btl\bst\$dll") -Destination (Join-Path $repo "build\bst\$dll") -Force
    }
    Write-Step "[ok] A DLL da Steam nao mudou: vai a mesma da $last."
}

# What was waiting under "Unreleased" goes out in this version too.
$changelog = Join-Path $repo 'CHANGELOG.md'
$heading = [regex]'(?m)^## Unreleased[ \t]*\r?$'
$text = Read-Text $changelog
if (-not $heading.IsMatch($text)) { $text = ([regex]'(?m)^## ').Replace($text, "## Unreleased`n`n## ", 1) }
$pending = [regex]::Match($text, '(?ms)^## Unreleased[ \t]*\r?\n(.*?)(?=^## |\z)').Groups[1].Value.Trim()
if (-not $what -and -not $pending) { throw 'Nao ha nada novo para lancar.' }
$intro = if ($what) { "Updated to $title.`n`n$notesText" } else { '' }
$entry = "## Unreleased`n`n## v$version - $(Get-Date -Format 'yyyy-MM-dd')" + $(if ($intro) { "`n`n$intro" })
Write-Text $changelog $heading.Replace($text, $entry.Replace('$', '$$'), 1)

Write-Step "[..] Montando a versao $version..."
[void](Invoke-Native 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repo 'scripts\New-VelopackRelease.ps1'),
    '-Version', $version, '-OutputDir', (Join-Path $out 'dist')))

[void](Invoke-Git $repo @('add', '-A'))
[void](Invoke-Git $repo @('commit', '-q', '-m', $(if ($what) { "Update to $title" } else { "Release $version" })))
[void](Invoke-Git $repo @('bundle', 'create', (Join-Path $out 'update.bundle'), 'HEAD', "^$base"))
Write-Text (Join-Path $out 'version') $version
Write-Text (Join-Path $out 'base') $base
Write-Text (Join-Path $out 'title') $title
Write-Text (Join-Path $out 'notes.md') @"
# NO MORE STEAM RESETS

**BetterLuaTools v$version**

$((@($intro, (Limit $pending 60000)) | Where-Object { $_ }) -join "`n`n")

Installed copies update by themselves. New here: download ``BetterLuaTools-win-Setup.exe``.

This version was prepared automatically: it compiled, passed $($script:tests) tests and was installed and tried on a clean Windows with Steam (without a Steam account).
Full list: https://github.com/$Repository/blob/$BaseBranch/CHANGELOG.md
"@
Write-Step "[ok] Versao $version pronta em $out (nada foi enviado)."
