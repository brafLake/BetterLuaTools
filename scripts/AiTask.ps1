#Requires -Version 5.1
# Shared by the automation: runs one task through the AI tool, without shell, network or access to other folders.
# Dot-source it: . "$PSScriptRoot\AiTask.ps1"

# Which tool and models are used is not written in the project. It comes in AI_SETUP, one line of JSON:
#   package    what npm installs          command    what it is called afterwards
#   arguments  with {model} {reasoning} {title}          config     variable that takes its permissions
#   ignore     its own configuration files, removed from the code it works on
#   sources    who answers, in order: model, variable (that takes the key), key (AI_KEY_<this>)
#   hide       words that stay out of logs
# The keys leave the environment here: only the AI process may have them.
if (-not $env:AI_SETUP) { throw 'Falta a configuracao da IA (AI_SETUP).' }
$AiSetup = $env:AI_SETUP | ConvertFrom-Json
$AiSources = @(foreach ($s in $AiSetup.sources) {
    $key = [Environment]::GetEnvironmentVariable("AI_KEY_$($s.key)")
    if ($key) { [pscustomobject]@{ Model = $s.model; Variable = $s.variable; Key = $key } }
})
Get-ChildItem Env: | Where-Object { $_.Name -like 'AI_KEY_*' -or $_.Name -eq 'AI_SETUP' } | ForEach-Object { Remove-Item "Env:$($_.Name)" }
if ($env:GITHUB_ACTIONS -eq 'true') { foreach ($word in $AiSetup.hide) { Write-Host "::add-mask::$word" } }

function Install-AiTool {
    & npm.cmd install -g $AiSetup.package --silent
    if ($LASTEXITCODE -ne 0) { throw 'A ferramenta da IA nao foi instalada.' }
}
function Find-AiTool {
    $exe = Get-Command "$($AiSetup.command).cmd", "$($AiSetup.command).exe" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
    if (-not $exe) { throw 'A ferramenta da IA nao foi encontrada.' }
    if ($AiSources.Count -eq 0) { throw 'Falta a chave da IA.' }
    return $exe
}
function Hide-AiNames([string]$Text) {
    foreach ($word in $AiSetup.hide) { $Text = $Text -replace [regex]::Escape($word), 'AI' }
    return $Text -replace "$([char]27)\[[0-9;]*m", ''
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

function Invoke-AiTool {
    param([string]$Exe, [string]$Dir, $Source, [string]$Reasoning, [string]$Title, [bool]$CanEdit, [int]$Minutes)
    $edit = if ($CanEdit) { '{"*":"allow","**/.git/**":"deny",".git/**":"deny",".github/**":"deny","scripts/**":"deny"}' } else { '"deny"' }
    $config = '{"permission":{"*":"deny","read":"allow","glob":"allow","grep":"allow","list":"allow","edit":' + $edit +
        ',"bash":"deny","webfetch":"deny","websearch":"deny","task":"deny","external_directory":"deny"}}'
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $arguments = $AiSetup.arguments.Replace('{model}', $Source.Model).Replace('{reasoning}', $Reasoning).Replace('{title}', ($Title -replace '[^\w .+:-]', ' '))
    $arguments += " `"Do the task described in $AiFolder/task.md. Read that file first.`""

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    if ($Exe -like '*.cmd') { $psi.FileName = Join-Path $env:SystemRoot 'System32\cmd.exe'; $psi.Arguments = "/d /s /c `"`"$Exe`" $arguments`"" }
    else { $psi.FileName = $Exe; $psi.Arguments = $arguments }
    $psi.WorkingDirectory = $Dir
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = $utf8
    $psi.StandardErrorEncoding = $utf8
    foreach ($name in @('GH_TOKEN', 'GITHUB_TOKEN')) { $psi.EnvironmentVariables.Remove($name) }
    $psi.EnvironmentVariables[$Source.Variable] = $Source.Key
    $psi.EnvironmentVariables[$AiSetup.config] = $config
    $p = [System.Diagnostics.Process]::Start($psi)
    $p.StandardInput.Close() # it would wait for more input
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
    return [pscustomobject]@{ Code = $(if ($done) { $p.ExitCode } else { -1 }); Text = Hide-AiNames ($stderr.Result + "`n" + $stdout.Result) }
}
