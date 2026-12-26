#Requires -Version 5.1
<#
    BetterLuaTools - last check before an automatic release, on a throwaway Windows (GitHub Actions only):
    installs Steam, installs our Setup.exe as a user would, starts the app and confirms that it runs, that it
    put our DLL into Steam and that Steam stays up with that DLL loaded.

    Not covered: signing in, and seeing an added game in the library. There is no Steam account here.
#>
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Dist)

$ErrorActionPreference = 'Stop'
# It installs programs, kills Steam and changes its files: never on somebody's own computer.
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Este teste so roda no GitHub Actions.' }

$steam = 'C:\Program Files (x86)\Steam'
function Wait-Until([scriptblock]$Test, [int]$Seconds) {
    for ($i = 0; $i -lt $Seconds; $i += 3) { if (& $Test) { return $true }; Start-Sleep -Seconds 3 }
    return $false
}
function Test-SteamAlive { [bool](Get-Process -Name steam -ErrorAction SilentlyContinue) }
function Get-Dumps { @(Get-ChildItem -Path "$steam\dumps\*.dmp" -ErrorAction SilentlyContinue).Count }
function Stop-Steam {
    & "$steam\steam.exe" -shutdown
    if (-not (Wait-Until { -not (Test-SteamAlive) } 45)) { Get-Process steam, steamwebhelper -ErrorAction SilentlyContinue | Stop-Process -Force }
    Start-Sleep -Seconds 3
}

# -- Steam without us, so that a problem of this machine is not blamed on the update --------------------------
Write-Host '[..] Instalando a Steam...'
$setup = Join-Path $env:RUNNER_TEMP 'SteamSetup.exe'
Invoke-WebRequest -Uri 'https://cdn.akamai.steamstatic.com/client/installer/SteamSetup.exe' -OutFile $setup -UseBasicParsing
$signature = Get-AuthenticodeSignature -LiteralPath $setup
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Valve') { throw 'Instalador da Steam sem a assinatura da Valve.' }
Start-Process -FilePath $setup -ArgumentList '/S' -Wait
Start-Process -FilePath "$steam\steam.exe"
# The first start downloads the whole client and restarts itself; steamui.dll comes with it.
$ready = Wait-Until { (Test-Path "$steam\steamui.dll") -and (Test-Path "$steam\steamclient64.dll") -and (Get-Process steamwebhelper -ErrorAction SilentlyContinue) } 600
Start-Sleep -Seconds 30
$steamWorks = $ready -and (Test-SteamAlive)
if ($steamWorks) { Write-Host '[ok] A Steam abre nesta maquina.'; Stop-Steam }
else { Write-Host '::warning::A Steam pura nao abriu nesta maquina; a parte da DLL nao foi testada.' }
$dumpsBefore = Get-Dumps

# -- Our installer and app -------------------------------------------------------------------------------------
Write-Host '[..] Instalando o BetterLuaTools...'
$p = Start-Process -FilePath (Join-Path $Dist 'BetterLuaTools-win-Setup.exe') -ArgumentList '--silent' -PassThru
if (-not $p.WaitForExit(300000)) { throw 'O instalador nao terminou em 5 minutos.' }
$app = Join-Path $env:LOCALAPPDATA 'BetterLuaTools\current'
$exe = Join-Path $app 'LuaTools.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'O instalador terminou sem instalar o programa.' }
if (-not (Get-Process LuaTools -ErrorAction SilentlyContinue)) { Start-Process -FilePath $exe -ArgumentList '--minimized' }

function Test-Backend {
    $client = New-Object Net.Sockets.TcpClient
    try { $client.Connect('127.0.0.1', 6767); return $true } catch { return $false } finally { $client.Dispose() }
}
$answered = Wait-Until { Test-Backend } 240
$appLog = Join-Path $env:APPDATA 'LuaToolsGui\betterluatools.log'
if (Test-Path $appLog) { Get-Content -LiteralPath $appLog -Tail 40 }
if (-not $answered) { throw 'O programa abriu mas a porta 6767 nao respondeu.' }
foreach ($js in @('luatools.js', 'luatools-bpm.js')) {
    $a = Get-FileHash -LiteralPath (Join-Path $app "btl\frontend\$js"); $b = Get-FileHash -LiteralPath (Join-Path $env:APPDATA "LuaToolsGui\bpm-mod\$js")
    if ($a.Hash -ne $b.Hash) { throw "$js nao foi instalado." }
}
Write-Host '[ok] Programa instalado, aberto e respondendo.'

# -- Steam with our DLL ----------------------------------------------------------------------------------------
if ($steamWorks) {
    foreach ($dll in @('OpenSteamTool.dll', 'dwmapi.dll')) {
        $want = (Get-FileHash -LiteralPath (Join-Path $app "btl\bst\$dll")).Hash
        $ok = Wait-Until { (Test-Path "$steam\$dll") -and (Get-FileHash -LiteralPath "$steam\$dll").Hash -eq $want } 90
        if (-not $ok) { throw "O programa nao colocou $dll na Steam." }
    }
    if (-not (Test-SteamAlive)) { Start-Process -FilePath "$steam\steam.exe" }
    $loaded = Wait-Until { @(Get-Process steam -ErrorAction SilentlyContinue | ForEach-Object { $_.Modules } | Where-Object { $_.ModuleName -eq 'OpenSteamTool.dll' }).Count -gt 0 } 120
    if (-not $loaded) { throw 'A Steam nao carregou a nossa DLL.' }
    $id = (Get-Process steam | Select-Object -First 1).Id
    for ($i = 0; $i -lt 90; $i += 5) {
        Start-Sleep -Seconds 5
        if (-not (Get-Process -Id $id -ErrorAction SilentlyContinue)) { throw "A Steam fechou $i segundos depois de carregar a nossa DLL." }
    }
    if (-not (Get-Process steamwebhelper -ErrorAction SilentlyContinue)) { throw 'A interface da Steam nao abriu com a nossa DLL.' }
    if ((Get-Dumps) -gt $dumpsBefore) { throw 'A Steam registrou uma falha com a nossa DLL.' }
    $sha = (Get-FileHash -LiteralPath "$steam\steamclient64.dll").Hash.ToLower()
    if (Test-Path "$steam\opensteamtool\pattern\steamclient\$sha.toml") { Write-Host '[ok] A DLL reconheceu esta versao da Steam.' }
    else { Write-Host '::warning::Ainda nao ha suporte publicado para esta versao da Steam (depende do steam-monitor).' }
    Write-Host '[ok] A Steam ficou aberta com a nossa DLL carregada.'
}
if (-not (Get-Process LuaTools -ErrorAction SilentlyContinue)) { throw 'O programa fechou sozinho durante o teste.' }
Write-Host '[ok] Tudo certo.'
