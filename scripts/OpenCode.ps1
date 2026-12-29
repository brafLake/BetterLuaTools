#Requires -Version 5.1
# Shared by the automation: runs one AI task through opencode, without shell, network or access to other folders.
# Dot-source it: . "$PSScriptRoot\OpenCode.ps1"

# The desktop app brings its own command line (v2). On GitHub it is installed with npm (v1).
function Find-OpenCode {
    $exe = Get-ChildItem -Path (Join-Path $env:APPDATA 'rune-opencode.stable\cli\*\opencode-cli.exe') -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (-not $exe) { $exe = Get-Command opencode.cmd, opencode.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source }
    if (-not $exe) { throw 'opencode nao encontrado.' }
    return $exe
}

# Who answers, in order: the OpenCode Go subscription, then OpenRouter, which is paid by use. The same model in both.
# Each one only when its key is there. The keys leave the environment: only the AI process may have them.
function Get-AiSources([string]$Model) {
    $sources = @(
        [pscustomobject]@{ Model = 'opencode-go/deepseek-v4.1-flash'; Variable = 'OPENCODE_API_KEY'; Key = $env:OPENCODE_API_KEY }
        [pscustomobject]@{ Model = 'openrouter/deepseek/deepseek-v4.1-flash-1214'; Variable = 'OPENROUTER_API_KEY'; Key = $env:OPENROUTER_API_KEY }
    )
    foreach ($s in $sources) { Remove-Item "Env:$($s.Variable)" -ErrorAction SilentlyContinue }
    # On somebody's own computer opencode may be signed in already, so a model asked for by name needs no key.
    if ($Model) { $sources = @($sources | Where-Object { $Model.Split('/')[0] -eq $_.Model.Split('/')[0] } | ForEach-Object { $_.Model = $Model; $_ }) }
    else { $sources = @($sources | Where-Object { $_.Key }) }
    if ($sources.Count -eq 0) { throw 'Falta a chave da IA: OPENCODE_API_KEY (OpenCode Go) ou OPENROUTER_API_KEY.' }
    return $sources
}

# Files the AI may read go in here, inside its folder: attachments are cut after a few hundred lines, while files
# can be read in parts. The folder is hidden from git, so it never ends up in a commit.
$AiFolder = 'ai-context'
function Copy-AiContext([string]$Dir, [string[]]$Files) {
    $target = Join-Path $Dir $AiFolder
    if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    foreach ($f in $Files) { if ($f -and (Test-Path -LiteralPath $f)) { Copy-Item -LiteralPath $f -Destination $target } }
    $info = Join-Path $Dir '.git\info'
    if (Test-Path -LiteralPath (Join-Path $Dir '.git')) {
        New-Item -ItemType Directory -Force -Path $info | Out-Null
        [IO.File]::WriteAllText((Join-Path $info 'exclude'), "/$AiFolder/`n")
    }
}

function Invoke-OpenCode {
    param([string]$Exe, [string]$Dir, $Source, [string]$Reasoning, [string]$Title, [bool]$CanEdit, [int]$Minutes)
    $Model = $Source.Model
    # The desktop service, when running, would not see these permissions: v2 needs --standalone.
    $edit = if ($CanEdit) { '{"*":"allow","**/.git/**":"deny",".git/**":"deny",".github/**":"deny","scripts/**":"deny"}' } else { '"deny"' }
    $config = '{"permission":{"*":"deny","read":"allow","glob":"allow","grep":"allow","list":"allow","edit":' + $edit +
        ',"bash":"deny","webfetch":"deny","websearch":"deny","task":"deny","external_directory":"deny"}}'
    $utf8 = New-Object System.Text.UTF8Encoding($false)

    function Start-Tool([string]$Arguments) {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        if ($Exe -like '*.cmd') { $psi.FileName = Join-Path $env:SystemRoot 'System32\cmd.exe'; $psi.Arguments = "/d /s /c `"`"$Exe`" $Arguments`"" }
        else { $psi.FileName = $Exe; $psi.Arguments = $Arguments }
        $psi.WorkingDirectory = $Dir
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardInput = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.StandardOutputEncoding = $utf8
        $psi.StandardErrorEncoding = $utf8
        foreach ($name in @('GH_TOKEN', 'GITHUB_TOKEN')) { $psi.EnvironmentVariables.Remove($name) }
        if ($Source.Key) { $psi.EnvironmentVariables[$Source.Variable] = $Source.Key }
        $psi.EnvironmentVariables['OPENCODE_CONFIG_CONTENT'] = $config
        $p = [System.Diagnostics.Process]::Start($psi)
        $p.StandardInput.Close() # it would wait for more input
        return $p
    }
    $p = Start-Tool '--version'
    $v1 = $p.StandardOutput.ReadToEnd() -match '(?m)(?:^|v)1\.\d+\.\d+'
    $p.WaitForExit()

    $clean = $Title -replace '[^\w .+:-]', ' '
    $arguments = if ($v1) { "run --pure -m `"$Model`" --variant $Reasoning --title `"$clean`" --" } else { "run --standalone --archived -m `"$Model#$Reasoning`" --title `"$clean`"" }
    $p = Start-Tool "$arguments `"Do the task described in $AiFolder/task.md. Read that file first.`""
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    $done = $p.WaitForExit($Minutes * 60000)
    if (-not $done) {
        # With its children: a forgotten one would keep editing files.
        $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        & taskkill.exe /PID $p.Id /T /F 2>&1 | Out-Null
        $ErrorActionPreference = $prev
        [void]$p.WaitForExit(10000)
    }
    $text = ($stderr.Result + "`n" + $stdout.Result) -replace "$([char]27)\[[0-9;]*m", ''
    return [pscustomobject]@{ Code = $(if ($done) { $p.ExitCode } else { -1 }); Text = $text; Answer = ($stdout.Result -replace "$([char]27)\[[0-9;]*m", '') }
}
