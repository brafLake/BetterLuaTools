#Requires -Version 5.1
<#
    BetterLuaTools - last check before an automatic release, on a throwaway Windows (GitHub Actions only).
    From zero, step by step, as a new user would: installs Steam, installs our Setup.exe, uses the app, looks at
    Steam with our DLL inside, uninstalls. Logs and screenshots go to -Evidence, where Confirm-Release.ps1 has the
    AI look at them.

    Steam is open, and only just, when ours is installed: that is when the welcome screen closes it to put the DLL in.
    With -Migrate it is closed, and it is somebody who already used the original LuaTools: installs that one first, gives it a
    library, and checks that nothing of it is lost when ours is installed, used and uninstalled.

    Not covered: signing in, and seeing an added game in the library. There is no Steam account here.
#>
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Dist, [Parameter(Mandatory = $true)][string]$Evidence, [switch]$Migrate)

$ErrorActionPreference = 'Stop'
# It installs programs, kills Steam and changes its files: never on somebody's own computer.
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Este teste so roda no GitHub Actions.' }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
New-Item -ItemType Directory -Force -Path $Evidence | Out-Null
$steps = Join-Path $Evidence 'steps.txt'
$steam = 'C:\Program Files (x86)\Steam'
$appData = Join-Path $env:APPDATA 'LuaToolsGui'
$script:shots = 0

function Write-Step([string]$Text) {
    Write-Host $Text
    Add-Content -LiteralPath $steps -Value ((Get-Date -Format 'HH:mm:ss') + ' ' + $Text) -Encoding UTF8
}
function Save-Screen([string]$Name) {
    $script:shots++
    try {
        $area = [System.Windows.Forms.SystemInformation]::VirtualScreen
        $image = New-Object System.Drawing.Bitmap $area.Width, $area.Height
        $canvas = [System.Drawing.Graphics]::FromImage($image)
        $canvas.CopyFromScreen($area.Location, [System.Drawing.Point]::Empty, $area.Size)
        $file = '{0:00}-{1}.png' -f $script:shots, $Name
        $image.Save((Join-Path $Evidence $file)); $canvas.Dispose(); $image.Dispose()
        Write-Step "     tela: $file"
    } catch { Write-Step "[!!] Sem captura de tela ($Name): $($_.Exception.Message)" }
}
function Wait-Until([scriptblock]$Test, [int]$Seconds) {
    $end = (Get-Date).AddSeconds($Seconds)
    do { if (& $Test) { return $true }; Start-Sleep -Seconds 2 } while ((Get-Date) -lt $end)
    return $false
}
function Assert-That($Ok, [string]$What) {
    if ($Ok) { Write-Step "[ok] $What" } else { throw "FALHOU: $What" }
}
function Test-Hash([string]$A, [string]$B) {
    try { return (Get-FileHash -LiteralPath $A -ErrorAction Stop).Hash -eq (Get-FileHash -LiteralPath $B -ErrorAction Stop).Hash } catch { return $false }
}
function Get-Dumps { @(Get-ChildItem -Path "$steam\dumps\*.dmp" -ErrorAction SilentlyContinue).Count }
function Stop-Steam {
    if (Get-Process steam -ErrorAction SilentlyContinue) { & "$steam\steam.exe" -shutdown }
    if (-not (Wait-Until { -not (Get-Process steam -ErrorAction SilentlyContinue) } 45)) { Get-Process steam, steamwebhelper -ErrorAction SilentlyContinue | Stop-Process -Force }
    Start-Sleep -Seconds 3
}
# The same steam.exe for a whole minute, with its interface. It may restart once or twice on the way: Steam
# updating itself, or our app putting its files in place.
function Wait-SteamStable([int]$Seconds, [bool]$WithDll) {
    $since = $null; $id = 0; $end = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $end) {
        $p = Get-Process steam -ErrorAction SilentlyContinue | Select-Object -First 1
        $good = $p -and (Get-Process steamwebhelper -ErrorAction SilentlyContinue)
        if ($good -and $WithDll) { try { $good = @($p.Modules | Where-Object { $_.ModuleName -eq 'OpenSteamTool.dll' }).Count -gt 0 } catch { $good = $false } }
        if (-not $good -or $p.Id -ne $id) { $since = $null; $id = if ($p) { $p.Id } else { 0 } }
        if ($good -and -not $since) { $since = Get-Date }
        if ($since -and ((Get-Date) - $since).TotalSeconds -ge 60) { return $true }
        Start-Sleep -Seconds 3
    }
    return $false
}
function Find-WelcomeButton {
    $id = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::AutomationIdProperty), 'Welcome.Finish'
    foreach ($p in @(Get-Process LuaTools -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 })) {
        try {
            $button = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $id)
            if ($button -and -not $button.Current.IsOffscreen) { return $button }
        } catch { }
    }
}
function Get-ServiceStarts { @(Get-Content -LiteralPath 'C:\Program Files (x86)\Common Files\Steam\service_log.txt' -ErrorAction SilentlyContinue | Where-Object { $_ -match 'Startup' }).Count }
function Invoke-App([string]$Method, [string]$Path) {
    $request = @{ Uri = "http://127.0.0.1:6767$Path"; Method = $Method; TimeoutSec = 60; UseBasicParsing = $true }
    if ($Method -eq 'POST') { $request.Body = '{}'; $request.ContentType = 'application/json' }
    $answer = (Invoke-WebRequest @request).Content | ConvertFrom-Json
    Write-Step "     $Method $Path -> $(($answer | ConvertTo-Json -Compress -Depth 4) -replace '(.{300}).*', '$1...')"
    return $answer
}

function Test-Api([string]$Id) {
    try { return (Invoke-WebRequest "http://127.0.0.1:6767/has/$Id" -UseBasicParsing -TimeoutSec 5).StatusCode -eq 200 } catch { return $false }
}
$script:library = @{}
$toml = "$steam\opensteamtool.toml"
$settings = Join-Path $appData 'settings.json'
function New-OldLibrary {
    $files = [ordered]@{
        "$steam\config\stplug-in\570.lua" = "addappid(570)`naddappid(571,1,`"$('ab' * 32)`")`nsetManifestid(571,`"1234567890123456789`")`n"
        "$steam\config\stplug-in\730.lua" = "-- feito pela pessoa`naddappid(730)`n"
        "$steam\config\stplug-in\620.lua.disabled" = "addappid(620)`n"
        "$steam\depotcache\571_1234567890123456789.manifest" = 'manifesto de teste'
        'C:\minhas-luas\440.lua' = "addappid(440)`n"
    }
    foreach ($path in $files.Keys) {
        New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
        [IO.File]::WriteAllText($path, $files[$path])
        $script:library[$path] = (Get-FileHash -LiteralPath $path).Hash
    }
    # A folder of their own, and a comment, in the DLL's configuration.
    [IO.File]::WriteAllText($toml, "# minha configuracao`n[lua]`npaths = [`"C:/minhas-luas`"]`n")
    $data = if (Test-Path -LiteralPath $settings) { [IO.File]::ReadAllText($settings) | ConvertFrom-Json } else { [pscustomobject]@{} }
    $data | Add-Member -NotePropertyName 'CampoDeOutraVersao' -NotePropertyValue 'fica' -Force
    New-Item -ItemType Directory -Force -Path $appData | Out-Null
    [IO.File]::WriteAllText($settings, ($data | ConvertTo-Json -Depth 20))
    # Its welcome screen was answered, without the plugin.
    $cache = Join-Path $appData 'cache.json'
    $data = if (Test-Path -LiteralPath $cache) { [IO.File]::ReadAllText($cache) | ConvertFrom-Json } else { [pscustomobject]@{} }
    $data | Add-Member -NotePropertyName 'OnboardingComplete' -NotePropertyValue $true -Force
    [IO.File]::WriteAllText($cache, ($data | ConvertTo-Json -Depth 20))
}
function Assert-Library([string]$When) {
    foreach ($path in $script:library.Keys) {
        Assert-That ((Test-Path -LiteralPath $path) -and (Get-FileHash -LiteralPath $path).Hash -eq $script:library[$path]) "$When, intacto: $path"
    }
    Assert-That ([IO.File]::ReadAllText($settings) -match 'CampoDeOutraVersao') "$When, as configuracoes continuam la"
    $text = if (Test-Path -LiteralPath $toml) { [IO.File]::ReadAllText($toml) } else { '' }
    Assert-That ($text -match 'C:/minhas-luas' -and $text -match 'minha configuracao') "$When, a pasta propria de luas continua na configuracao da DLL"
}

try {
    Write-Step '== 1. Steam sem nada nosso'
    $setup = Join-Path $env:RUNNER_TEMP 'SteamSetup.exe'
    Invoke-WebRequest -Uri 'https://cdn.akamai.steamstatic.com/client/installer/SteamSetup.exe' -OutFile $setup -UseBasicParsing
    $signature = Get-AuthenticodeSignature -LiteralPath $setup
    Assert-That ($signature.Status -eq 'Valid' -and $signature.SignerCertificate.Subject -match 'Valve') 'instalador da Steam assinado pela Valve'
    Start-Process -FilePath $setup -ArgumentList '/S' -Wait
    Start-Process -FilePath "$steam\steam.exe"
    [void](Wait-Until { (Test-Path "$steam\steamui.dll") -and (Test-Path "$steam\steamclient64.dll") } 600)
    $steamWorks = Wait-SteamStable 240 $false
    Save-Screen 'steam-pura'
    # If plain Steam does not run here, that is this machine and not our update.
    if ($steamWorks) { Write-Step '[ok] a Steam pura abre e fica aberta nesta maquina' }
    else { Write-Step '[!!] a Steam pura nao ficou aberta nesta maquina: a parte da DLL nao sera testada'; Write-Host '::warning::Steam nao testada nesta maquina.' }
    Stop-Steam
    $dumps = Get-Dumps

    if ($Migrate) {
        Write-Step '== 1b. LuaTools original, com uma biblioteca'
        $old = Join-Path $env:RUNNER_TEMP 'LuaToolsOriginal.exe'
        Invoke-WebRequest -Uri 'https://github.com/madoiscool/LuaTools/releases/latest/download/LuaTools-win-Setup.exe' -OutFile $old -UseBasicParsing
        $p = Start-Process -FilePath $old -ArgumentList '--silent' -PassThru
        [void]$p.WaitForExit(300000)
        $oldExe = Join-Path $env:LOCALAPPDATA 'LuaTools\current\LuaTools.exe'
        Assert-That (Test-Path -LiteralPath $oldExe) 'o LuaTools original foi instalado'
        if (-not (Get-Process LuaTools -ErrorAction SilentlyContinue)) { Start-Process -FilePath $oldExe -ArgumentList '--minimized' }
        Assert-That (Wait-Until { Test-Api 570 } 180) 'o LuaTools original abriu'
        Get-Process LuaTools | Stop-Process -Force; Start-Sleep -Seconds 3
        New-OldLibrary
        Start-Process -FilePath $oldExe -ArgumentList '--minimized'   # still open when ours is installed
        Assert-That (Wait-Until { Test-Api 570 } 90) 'o LuaTools original esta aberto com a biblioteca'
    }

    Write-Step '== 2. Instalar o BetterLuaTools'
    $welcome = $steamWorks -and -not $Migrate
    if ($welcome) {
        Start-Process -FilePath "$steam\steam.exe"
        Assert-That (Wait-Until { Get-Process steamwebhelper -ErrorAction SilentlyContinue } 120) 'a Steam acabou de abrir, e o nosso e instalado por cima'
        $steamId = (Get-Process steam | Select-Object -First 1).Id
    }
    $p = Start-Process -FilePath (Join-Path $Dist 'BetterLuaTools-win-Setup.exe') -ArgumentList '--silent' -PassThru
    Assert-That ($p.WaitForExit(300000)) 'o instalador terminou'
    $install = Join-Path $env:LOCALAPPDATA 'BetterLuaTools'
    $app = Join-Path $install 'current'
    $exe = Join-Path $app 'LuaTools.exe'
    Assert-That (Test-Path -LiteralPath $exe) 'o programa foi instalado'
    # By path: the original, still open, has the same name and answers at the same address.
    $ours = { @(Get-Process LuaTools -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }).Count -gt 0 }
    if (-not (& $ours)) { if ($welcome) { Start-Process -FilePath $exe } else { Start-Process -FilePath $exe -ArgumentList '--minimized' } }
    if ($Migrate) {
        Assert-That (Wait-Until { (& $ours) -and @(Get-Process LuaTools -ErrorAction SilentlyContinue | Where-Object { $_.Path -ne $exe }).Count -eq 0 } 60) 'o nosso assumiu o lugar do original'
        # The app deletes this file when there is nothing left in it to remember.
        $cache = Join-Path $appData 'cache.json'
        $seen = (Test-Path -LiteralPath $cache) -and (Get-Content -LiteralPath $cache -Raw | ConvertFrom-Json).OnboardingComplete
        Assert-That (-not $seen) 'sem o plugin na Steam, as boas-vindas voltam a aparecer'
        $links = @(Get-ChildItem -Path ([Environment]::GetFolderPath('Desktop')), ([Environment]::GetFolderPath('Programs')) -Filter 'LuaTools*.lnk')
        $shell = New-Object -ComObject WScript.Shell
        Write-Step "     atalhos do original: $($links.Count)"
        Assert-That (Wait-Until {
            $targets = @($links | ForEach-Object { $shell.CreateShortcut($_.FullName).TargetPath })
            $targets.Count -gt 0 -and -not ($targets -ne $exe)
        } 30) 'os atalhos do original abrem o nosso'
    }
    Assert-That (Wait-Until { try { (Invoke-WebRequest 'http://127.0.0.1:6767/has/480' -UseBasicParsing -TimeoutSec 5).StatusCode -eq 200 } catch { $false } } 240) 'o programa abriu e responde'
    foreach ($js in @('luatools.js', 'luatools-bpm.js')) {
        Assert-That (Test-Hash (Join-Path $app "btl\frontend\$js") (Join-Path $appData "bpm-mod\$js")) "$js no lugar"
    }

    if ($welcome) {
        Write-Step '== 2b. Tela de boas-vindas, com a Steam aberta'
        Assert-That (Wait-Until { Find-WelcomeButton } 60) 'a tela de boas-vindas apareceu'
        Save-Screen 'boas-vindas'
        Assert-That ((Get-Process -Id $steamId -ErrorAction SilentlyContinue) -and -not (Test-Path "$steam\OpenSteamTool.dll")) 'a Steam ainda nao foi fechada nem mudada'
        $starts = Get-ServiceStarts
        (Find-WelcomeButton).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Assert-That (Wait-Until { Test-Hash (Join-Path $app 'btl\bst\OpenSteamTool.dll') "$steam\OpenSteamTool.dll" } 180) 'concluir as boas-vindas colocou a DLL na Steam'
        Assert-That (Wait-SteamStable 300 $true) 'a Steam reabriu sozinha e ficou um minuto aberta com a nossa DLL'
        Save-Screen 'depois-das-boas-vindas'
        Assert-That ((Get-Service 'Steam Client Service').Status -eq 'Running') 'o servico da Steam esta funcionando'
        $titles = @(Get-Process steam*, SteamService* -ErrorAction SilentlyContinue | ForEach-Object { $_.MainWindowTitle } | Where-Object { $_ })
        Write-Step "     janelas da Steam: $($titles -join ' | ')"
        Assert-That (-not ($titles -match 'Service|Error')) 'a Steam nao pede manutencao do servico'
        $restarts = (Get-ServiceStarts) - $starts
        if ($restarts -eq 1) { Write-Step '[ok] a Steam reiniciou uma vez so' } else { Write-Step "[!!] a Steam reiniciou $restarts vezes" }
    }

    if ($Migrate) {
        foreach ($id in 570, 730) { Assert-That (Invoke-App 'GET' "/has/$id").exists "o jogo $id da biblioteca antiga aparece no nosso" }
        Assert-Library 'depois de instalar'
    }

    Write-Step '== 3. Telas do programa'
    Start-Process -FilePath $exe   # a second start brings the window of the first one up
    Start-Sleep -Seconds 12; Save-Screen 'inicio'
    [void](Invoke-App 'POST' '/open/settings'); Start-Sleep -Seconds 5; Save-Screen 'configuracoes'
    [void](Invoke-App 'POST' '/open/fix/1546990'); Start-Sleep -Seconds 12; Save-Screen 'correcoes'
    Assert-That (Get-Process LuaTools -ErrorAction SilentlyContinue) 'o programa continua aberto depois de trocar de tela'

    if ($steamWorks) {
        Write-Step '== 4. Steam com a nossa DLL'
        foreach ($dll in @('OpenSteamTool.dll', 'dwmapi.dll')) {
            Assert-That (Wait-Until { Test-Hash (Join-Path $app "btl\bst\$dll") "$steam\$dll" } 120) "o programa colocou $dll na Steam"
        }
        if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { Start-Process -FilePath "$steam\steam.exe" }
        Assert-That (Wait-SteamStable 420 $true) 'a Steam ficou um minuto aberta com a nossa DLL carregada'
        Save-Screen 'steam-com-dll'
        $sha = (Get-FileHash -LiteralPath "$steam\steamclient64.dll").Hash.ToLower()
        if (Test-Path "$steam\opensteamtool\pattern\steamclient\$sha.toml") { Write-Step '[ok] a DLL reconheceu esta versao da Steam' }
        else { Write-Step '[!!] ainda nao ha suporte publicado para esta versao da Steam (depende do steam-monitor, nao de nos)' }
    }

    Write-Step '== 5. Reconhecer e remover um jogo com a Steam aberta (o arquivo e escrito por este teste)'
    $lua = "$steam\config\stplug-in\480.lua"
    Assert-That (-not (Invoke-App 'GET' '/has/480').exists) 'o jogo de teste ainda nao esta adicionado'
    New-Item -ItemType Directory -Force -Path (Split-Path $lua) | Out-Null
    [IO.File]::WriteAllText($lua, "addappid(480)`n")
    Assert-That (Invoke-App 'GET' '/has/480').exists 'o programa enxerga o jogo adicionado'
    Start-Sleep -Seconds 15
    $removed = Invoke-App 'POST' '/remove/480'
    Assert-That ($removed.success -and $removed.count -eq 1 -and -not (Test-Path -LiteralPath $lua)) 'remover apagou o jogo'
    Assert-That (-not (Invoke-App 'GET' '/has/480').exists) 'o programa confirma que o jogo saiu'
    foreach ($path in @('/loaded-apps', '/api-list')) { [void](Invoke-App 'GET' $path) }
    Assert-That (Invoke-App 'GET' '/icon').success 'o icone para as paginas da Steam carrega'
    if ($steamWorks) {
        Assert-That (Wait-SteamStable 180 $true) 'a Steam continua aberta depois de adicionar e remover'
        Assert-That ((Get-Dumps) -le $dumps) 'a Steam nao registrou nenhuma falha'
    }

    Write-Step '== 6. Fechar e abrir de novo'
    Get-Process LuaTools | Stop-Process -Force; Start-Sleep -Seconds 3
    Start-Process -FilePath $exe -ArgumentList '--minimized', '--background-update'
    Assert-That (Wait-Until { try { (Invoke-WebRequest 'http://127.0.0.1:6767/has/480' -UseBasicParsing -TimeoutSec 5).StatusCode -eq 200 } catch { $false } } 90) 'reabre em segundo plano, como depois de uma atualizacao'
    if ($steamWorks) { Assert-That (Get-Process steam -ErrorAction SilentlyContinue) 'e a Steam nao foi fechada' }
    foreach ($log in @(Get-ChildItem -Path "$appData\*.log" -ErrorAction SilentlyContinue)) { Copy-Item -LiteralPath $log.FullName -Destination $Evidence }

    if ($Migrate) { Assert-Library 'depois de usar' }

    Write-Step '== 7. Desinstalar'
    # Only a warning: a problem here should be fixed, but it does not hurt people who are updating.
    $update = Join-Path $install 'Update.exe'
    if (Test-Path -LiteralPath $update) {
        $p = Start-Process -FilePath $update -ArgumentList '--uninstall', '--silent' -PassThru
        [void]$p.WaitForExit(120000)
        if (Wait-Until { -not (Test-Path -LiteralPath $exe) } 60) { Write-Step '[ok] o programa saiu' } else { Write-Step '[!!] aviso: o programa nao foi removido' }
        if ($steamWorks) {
            if (Wait-Until { -not (Test-Path "$steam\OpenSteamTool.dll") } 120) { Write-Step '[ok] a nossa DLL saiu da Steam' }
            else { Write-Step '[!!] aviso: a nossa DLL ficou na Steam' }
        }
    }
    if ($Migrate) {
        Assert-Library 'depois de desinstalar'
        $back = @($links | Where-Object { Test-Path -LiteralPath $_.FullName } | ForEach-Object { $shell.CreateShortcut($_.FullName).TargetPath })
        if ($back.Count -eq $links.Count -and -not ($back -like '*BetterLuaTools*')) { Write-Step '[ok] os atalhos voltaram para o original' }
        else { Write-Step "[!!] aviso: atalhos depois de desinstalar: $($back -join ' | ')" }
        Start-Process -FilePath $oldExe -ArgumentList '--minimized'
        Assert-That (Wait-Until { Test-Api 570 } 90) 'o LuaTools original volta a abrir'
        Assert-That (Invoke-App 'GET' '/has/570').exists 'e ainda tem a biblioteca'
    }
    Write-Step '== Todos os passos obrigatorios passaram.'
}
catch {
    Write-Step "[XX] $($_.Exception.Message)"
    Save-Screen 'falha'
    throw
}
finally {
    foreach ($log in @(Get-ChildItem -Path "$appData\*.log" -ErrorAction SilentlyContinue)) { Copy-Item -LiteralPath $log.FullName -Destination $Evidence -Force }
}
