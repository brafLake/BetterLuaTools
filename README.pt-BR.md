# BetterLuaTools

**Fork do [LuaTools](https://github.com/madoiscool/LuaTools) (base v1.3.4) que leva o LuaTools para dentro do Big Picture (GamepadUI) da Steam — com navegação completa por controle — e adiciona, remove e aplica/reverte correções de jogos sem reiniciar a Steam.**

**Idioma:** [English](README.md) · **Português (Brasil)** · [Español](README.es.md) · [简体中文](README.zh-CN.md) · [Русский](README.ru.md)

Este repositório é um **fork do LuaTools**: o código C# em `src/` é o LuaTools 1.3.4 com as modificações do BetterLuaTools já aplicadas na branch `betterluatools`, e os arquivos do mod (instaladores, frontends injetados, patch do BetterSteamTools, testes e documentação) ficam na raiz do repositório. (O GitHub não tem tradução nativa de README por repositório: cada idioma é um arquivo README separado, linkado acima; a documentação detalhada em `doc/` está em inglês.)

---

## Sumário

- [O que é](#o-que-é)
- [Funcionalidades](#funcionalidades)
- [Como funciona (resumo)](#como-funciona-resumo)
- [Instalação](#instalação)
- [Compilação do código-fonte](#compilação-do-código-fonte)
- [Controles no Big Picture](#controles-no-big-picture)
- [Segurança](#segurança)
- [Limitações e cota](#limitações-e-cota)
- [Estrutura do repositório](#estrutura-do-repositório)
- [Documentação](#documentação)
- [Licença e créditos](#licença-e-créditos)

---

## O que é

O [LuaTools](https://github.com/madoiscool/LuaTools) é um cliente Windows (WPF/.NET 8) para gerenciar luas/manifestos de `.lua` no `stplug-in` da Steam, com um plugin que injeta um botão "Adicionar via LuaTools" nas páginas da loja. O [BetterSteamTools](https://github.com/madoiscool/BetterSteamTools) (fork do OpenSteamTool) é a DLL que faz a Steam carregar esses luas e aplica overrides de manifestos.

O **BetterLuaTools** integra os dois e acrescenta:

1. **UI do LuaTools dentro do Big Picture (GamepadUI)** — uma linha de botões na página de cada jogo da biblioteca, logo abaixo de Jogar/Instalar/Comprar, navegável por controle:
   - **Adicionar via LuaTools** / **Remover via LuaTools**
   - **Corrigir via LuaTools** (correções do LuaTools: Denuvo, Online-Fix, Rockstar, genéricas…)
   - **Reiniciar Steam** (volta ao Big Picture e reabre a página do jogo)
2. **Hot-add / hot-remove** — o patch em `bst/btl-hotadd.patch` faz um `.lua` adicionado ou removido com a Steam aberta aparecer/sumir da biblioteca e do instalador nativo **na hora**, no Big Picture **e** no modo desktop, sem reiniciar a Steam.
3. **Correções (fixes) pelo controle no Big Picture** — escolher, aplicar (com modal de progresso e cancelamento), reverter e ver o estado aplicado, com o mesmo pipeline do app desktop (`DownloadQueue` + `ManifestJobFactory`).
4. **Abrir a página do jogo** — depois de adicionar, o jogo entra na biblioteca a quente e o mod abre a página nativa dele no Big Picture (`OpenSteamAppPage`).
5. **Fallbacks locais (offline)** — quando o lua.tools recusa um download (ex.: cota de 25/dia), o add e o slot `manifest` de correções reutilizam o que já existe nesta máquina (`luavault` e `fixcache`), sem rede.
6. **Robustez e segurança** — backend local com validação de método HTTP e bloqueio CSRF, bridge CEF concorrente com timeout, filas serializadas, locks no C++ do BetterSteamTools, correções de cancelamento/encadeamento de correções e uma auditoria completa (veja [doc/AUDIT.md](doc/AUDIT.md)).

O plugin oficial do LuaTools em `%APPDATA%\LuaToolsGui\plugin\` **não é alterado**: o DLL modificado prefere os arquivos em `%APPDATA%\LuaToolsGui\bpm-mod\`, então reinstalações/atualizações do plugin pelo LuaTools não desfazem a UI do mod.

---

## Funcionalidades

### Página do jogo no Big Picture
- Linha vertical de botões montada com clones dos botões nativos e registrada como nós reais na árvore de navegação do GamepadUI (`layout: 1`): D-pad cima/baixo percorre a coluna, A ativa, B cancela diálogos.
- A linha só aparece depois que o backend confirma se o jogo já está adicionado (evita "piscar" Adicionar → Remover → Remover+Corrigir) e preserva o foco do controle no mesmo botão quando é remontada.
- Botões e textos localizados em pt-BR e inglês.

### Correções pelo Big Picture
- Lista sempre relida do backend ao abrir (`GetGameFixes` com timeout; respostas inválidas mantêm o cache e ele é recarregado em ~3 s).
- Uma correção: detalhe direto; várias: seletor. O detalhe mostra descrição em texto puro, o que será aplicado (manifesto `.lua` e/ou arquivos extraídos na pasta do jogo com backup) e os botões Aplicar/Reverter/Cancelar.
- **Aplicar é encadeado**: primeiro o manifesto (lua versionado instalado em `stplug-in`, hot reload); só depois que ele conclui com sucesso os arquivos do fix são enfileirados e extraídos (registro de revert em `.luatools-fix/<hash>.json`). O status mostra a transição.
- **Modal de progresso**: **Ocultar** é o botão padrão (A fecha só o modal; o botão da linha reabre); **Cancelar** fica à direita, com estilo de perigo. O polling começa já em "Iniciando correção…", tem contador de erros e timeout.
- **Cancelar confirma o estado real** com `GetGameFixStatus`: se já concluiu mostra "aplicada", se já falhou mostra o erro real, e só então confirma "cancelada". Cada fluxo pertence a um appid.
- **Reverter** é serializado com os installs (mesmo gate da fila) e recusado com job ativo; alertas só aparecem no jogo que iniciou o revert.
- Correções só com manifesto ganham um marcador de "aplicada" em `%APPDATA%\LuaToolsGui\fixstate` (não têm revert); correções com arquivos exigem o jogo instalado; um fix que aplicou 0 arquivos não deixa registro/índice falsos.

### Adicionar / remover a quente
- **Adicionar pelo botão da página**: FastFetch baixa direto ou abre o seletor de fontes; ao concluir, o diálogo "Jogo adicionado!" oferece **Abrir página do jogo** (já selecionado para o controle) e **Depois**.
- **Remover** apaga o `.lua` do `stplug-in` e o BetterSteamTools derruba a licença na hora; o diálogo não pede mais reinício.
- **Cancelar** durante a verificação aborta o check em voo; `/remove` também cancela um add em andamento; cancelar durante a instalação interrompe entre arquivos.
- Poll do add tolera JSON inválido (conta como erro; 12 erros = falha) e backend reiniciado/estado perdido (`stateAvailable:false` → falha após poucos polls em vez de ficar preso em "Verificando disponibilidade…").

### Loja dentro do Big Picture
- Botão **Adicionar via LuaTools** na página da loja com popup próprio (fontes/progresso), controlável pelo controle via eventos `vgp_*` (D-pad move, A ativa, B/X/Esc fecham). Ao concluir, o botão **Abrir página do jogo** é criado e selecionado automaticamente; se a página não abrir, o popup mostra o erro e não fecha.
- O controlador de overlays sincroniza a seleção quando linhas acionáveis aparecem/somem, ignora linhas não clicáveis e remove marcas antigas de foco (um único botão destacado). No desktop, o scanner/Gamepad API legado continua ativo; no BPM ele é desligado enquanto o controlador `vgp` está ativo.

### Modo desktop
- O patch do BetterSteamTools atualiza a biblioteca e a home do cliente Steam desktop na hora (Big Picture e desktop compartilham o stream de overviews).
- O app LuaTools no desktop continua com todas as telas normais (Fixes/Downloads usam o mesmo pipeline e os mesmos fallbacks).

### Fallbacks offline
- **luavault** (`%APPDATA%\LuaToolsGui\luavault\<appid>`): no add, usa a variante `default` já baixada; no slot `manifest` de uma correção, usa a variante `build` cujo `BuildId` casa com o nome do arquivo **ou** com o título da correção.
- **fixcache** (`%APPDATA%\LuaToolsGui\fixcache\<appid>\<chave-do-fix>\<slot>.<ext>`): todo download de correção bem-sucedido é copiado para lá; se o servidor falhar depois (cota, rede ou timeout), o cache é usado sem nova requisição.
- **Ryuu's Manifest (fallback/alternativa opcional; fixes também)**: em *Configurações > Ryuu's Manifest*, clique em **Conectar com Discord e copiar o auth_key** (`generator.ryuu.lol/login?next=/api` - é preciso estar no servidor Discord do Ryuu), copie o `auth_key` exibido em `/api` e cole; escolha o provedor (**lua.tools primeiro, Ryuu como fallback** [padrão], **Ryuu primeiro** ou **nunca usar Ryuu**). Quando o lua.tools falha e não há cópia no luavault, o BetterLuaTools baixa o pacote de manifestos do Ryuu (`GET /api/download/{appid}?file_type=manifest` com `X-Auth-Key`; se der 404, pede a geração uma vez via `/request?appid=` e tenta de novo), um ZIP com o `<appid>.lua` (linhas `setManifestid` ativas) e os `.manifest` dos depots, instalado pelo pipeline normal (`InstallZip`) e guardado no luavault. O seletor de fontes mostra **Ryuu** como disponível (no modo *Ryuu primeiro*, antes das outras fontes) e o status do add diz `via Ryuu's Manifest` quando o fallback atendeu. Com o `auth_key` configurado, as **correções (fixes) do Ryuu** para jogos instalados também aparecem na lista de correções do BPM (`generator.ryuu.lol/files/fixes.json`, público; ids `ryuu:<arquivo>`): baixadas de `/fixes/<arquivo>` com a chave, guardadas no `fixcache`, aplicadas/revertidas pelo mesmo pipeline `ApplyDenuvoFix`/`RevertDenuvoFix`. O plano grátis do Ryuu dá 50 downloads/dia, com os limites e termos dele - é outro provedor, escolhido por você, e não burla a cota de 25/dia do lua.tools. Um popup único na primeira abertura ensina a conectar; no seletor de correções do BPM cada item aparece como **LuaTools Fix** ou **Ryuu's Manifest Fix**; todos os balões do mod seguem o idioma atual da Steam.
- Sem nenhum desses arquivos, o download depende do lua.tools (veja [Limitações e cota](#limitações-e-cota)).

---

## Como funciona (resumo)

```
┌────────────────────────────── Steam (steam.exe) ──────────────────────────────┐
│  dwmapi.dll (proxy) → OpenSteamTool.dll  = BetterSteamTools + bst/btl-hotadd  │
│  hooks de licença (package 0), SteamUI (QueueTouch/QueueRemoval/RunFrame),   │
│  BuildDepotDependency (setManifestid + self-heal), callback AppLicensesChanged│
└───────────────▲───────────────────────────────────────────────┬──────────────┘
                │ hot reload de .lua (FileWatchers)              │ CDP 127.0.0.1:8080
┌───────────────┴───────────────────────────────────────────────▼──────────────┐
│ LuaTools.exe (WPF) + LuaTools.dll (este fork)                                │
│  • HTTP 127.0.0.1:6767 (rotas /has /add /remove /fixes /open-app ...)         │
│  • CefInjectorService: injeta os scripts no GamepadUI e na loja, drena os    │
│    RPC do bridge (claim atômico, execução fora do loop, timeouts)             │
│  • DownloadQueue + ManifestJobFactory: add/fix/revert, fallbacks, fixcache    │
│  • PluginAddService, BigPictureNavigation, SteamAppInfoShardCache             │
└───────────────▲───────────────────────────────────────────────┬──────────────┘
                │ RPC (window.Millennium.callServerMethod)       │ scripts injetados
┌───────────────┴───────────────────────────────────────────────▼──────────────┐
│ CEF da Steam (Big Picture / GamepadUI e loja)                                │
│  • frontend/luatools-bpm.js → linha de botões + modais na página do jogo      │
│  • frontend/luatools.js     → botão/popup na loja + controlador de overlays   │
└───────────────────────────────────────────────────────────────────────────────┘
```

1. **Injeção**: a cada ~1 s o `CefInjectorService` consulta `http://127.0.0.1:8080/json`, injeta `luatools-bpm.js` na janela GamepadUI e `luatools.js` nas páginas `store.steampowered.com` quando `__LuaToolsBpmReady` / `__LuaToolsReady` não está presente (a injeção sobrevive a navegações SPA).
2. **Bridge de RPC**: os scripts chamam `window.Millennium.callServerMethod("luatools", método, args)`. O polyfill guarda a chamada em `_pending` com um timeout de 25 s; o injetor reivindica os pendentes atomicamente, executa o método correspondente em uma rota HTTP local e entrega a resposta chamando `__ltDeliver(id, resposta)` na página (sem depender de timers, que o CEF do BPM estrangula).
3. **Hot reload de `.lua`**: ao criar/apagar um arquivo em `config/stplug-in` (ou editar `opensteamtool.toml`), os FileWatchers do BetterSteamTools reprocessam os luas (`LuaConfig`), atualizam a package 0 (`NotifyLicenseChanged`), forçam um reload completo da biblioteca no callback `AppLicensesChanged_t`, marcam os apps alterados no SteamUI (`QueueTouch`), escondem apps removidos (`QueueRemoval` zera `OwnershipFlags`) e restauram as flags quando o app é re-adicionado (`CancelRemoval`).
4. **Correções**: `/fixes/{appid}` consulta a API do lua.tools e devolve `applied`, `canApply`, `canRevert` e `active`. Aplicar enfileira o manifesto e encadeia os arquivos do fix; reverter usa o registro de backups.

Detalhes completos (em inglês; tabelas de rotas, fluxos, locks, estados, decisões e auditoria) em [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) e [doc/AUDIT.md](doc/AUDIT.md).

---

## Instalação

### Para jogar (Setup.exe + Portable.zip - no mesmo estilo da release oficial do LuaTools v1.3.4)

1. Baixe **`BetterLuaTools-win-Setup.exe`** da última Release e dê dois cliques. Igual ao `LuaTools-win-Setup.exe` oficial (Velopack 1.2.0), é um instalador de um clique por usuário: sem assistente, instala em `%LOCALAPPDATA%\BetterLuaTools`, cria atalhos na Área de Trabalho e no Menu Iniciar (`BetterLuaTools`), registra em *Configurações > Aplicativos* do Windows e abre o app.
2. Na primeira execução, o app copia os frontends para `%APPDATA%\LuaToolsGui\bpm-mod` e, se a Steam ainda não tiver os `OpenSteamTool.dll`/`dwmapi.dll` patchados (ou faltar `[update] enabled = false` no `opensteamtool.toml`), roda `patch-steam.ps1` elevado uma vez (UAC) - com backup dos originais em `%APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original`, fechando e relançando a Steam no mesmo modo se estiver aberta, e adiando se houver jogo rodando. Também encerra outra instalação do LuaTools aberta de outra pasta. Log: `%APPDATA%\LuaToolsGui\betterluatools.log`.
3. **Opção portable**: baixe **`BetterLuaTools-win-Portable.zip`**, extraia em qualquer pasta e execute **`BetterLuaTools.exe`** - sem instalação, atalhos ou registro; o mesmo bootstrap da primeira execução é aplicado (as configurações continuam em `%APPDATA%\LuaToolsGui`).
4. Requisitos: Windows 10/11 x64, Steam, .NET 8 Desktop Runtime x64 (o Setup baixa/instala sozinho quando falta; o zip portable espera o runtime instalado), nenhum jogo aberto na Steam enquanto o patch/restauração da Steam é aplicado.
5. **Desinstalar**: *Configurações > Aplicativos > BetterLuaTools*. O hook de desinstalação do Velopack remove o `bpm-mod` e dispara o helper de restauração elevado (UAC), que restaura os arquivos originais da Steam, relança a Steam no mesmo modo se estava aberta e apaga o backup; depois o Velopack remove `%LOCALAPPDATA%\BetterLuaTools`, atalhos e o registro em Aplicativos. Os dados do usuário em `%APPDATA%\LuaToolsGui` (configurações, luavault, fixcache) são mantidos.

Os assets da Release espelham a release oficial do LuaTools v1.3.4: `BetterLuaTools-win-Setup.exe`, `BetterLuaTools-win-Portable.zip`, `BetterLuaTools-<version>-full.nupkg`, `RELEASES`, `releases.win.json`.

Guia completo (bootstrap da primeira execução, portable, desinstalação, backups, Ryuu, solução de problemas): [doc/INSTALL.md](doc/INSTALL.md) (em inglês).

### A partir do código-fonte

```powershell
# 1) LuaTools (este fork): compila o app para build\
dotnet build src\LuaToolsGui\LuaToolsGui.csproj -c Release -o build

# 2) BetterSteamTools patchado: clona o upstream, aplica bst\btl-hotadd.patch e compila
powershell -ExecutionPolicy Bypass -File .\bst\build-bst-release.ps1

# 3) release Velopack (Setup.exe + Portable.zip + assets do feed em dist\; precisa do vpk 1.2.0)
powershell -ExecutionPolicy Bypass -File .\scripts\New-VelopackRelease.ps1 -Version 1.0.1
```

Requisitos, detalhes e testes (em inglês): [doc/BUILD.md](doc/BUILD.md).


## Controles no Big Picture

| Contexto | Ação | Controle |
| --- | --- | --- |
| Página do jogo | Descer do botão principal para a linha LuaTools | D-pad baixo / analógico |
| Linha LuaTools (coluna) | Percorrer Adicionar/Remover, Corrigir, Reiniciar | D-pad cima/baixo |
| Linha LuaTools / modais | Ativar | A |
| Modais (botões lado a lado) | Trocar de botão | D-pad esquerda/direita |
| Modal de progresso da correção | "Ocultar" é o padrão (A fecha só o modal; o botão da linha reabre); "Cancelar" fica à direita | D-pad direita + A |
| Popup de add na loja (sucesso) | "Abrir página do jogo" já fica selecionado; "Fechar" à esquerda | A / D-pad esquerda |
| Modais | Cancelar / voltar (no progresso, esconde o modal) | B ou Esc |
| Seletor de fontes (FastFetch desligado) | Escolher fonte (o foco sai de Cancelar quando as fontes aparecem) | D-pad + A |
| Overlays do LuaTools na loja | Mover / ativar / fechar | D-pad / A / B ou X |

---

## Segurança

- O backend HTTP escuta somente em `127.0.0.1:6767` e agora **checa o método HTTP de cada rota** (GET só para leituras/status; POST para ações) e **rejeita chamadas cross-site** (`Sec-Fetch-Site`/`Origin` de sites externos → 403). O `Access-Control-Allow-Origin: *` foi removido. Um site aberto no navegador não consegue mais disparar `/remove/{appid}`, `/add/{appid}`, `/fixes/.../apply` etc. via `<img>`/`fetch`.
- O backend não usa token de sessão; ferramentas locais (bridge CEF, curl/PowerShell) continuam funcionando.
- O `fixcache`/`luavault` ficam em `%APPDATA%\LuaToolsGui`; os backups originais em `%APPDATA%\LuaToolsGui\betterluatools-backup\steam-bst-original`; nada é enviado para servidores além das APIs que o LuaTools já usa (lua.tools, Hubcap, Steam).
- O build do BetterSteamTools compila o self-updater **fora** (`-DOST_ENABLE_UPDATER=OFF`) e a versão embutida é `v1.1.1-btl`; o `patch-steam.ps1` também grava `[update] enabled = false` no `opensteamtool.toml`.
- O diagnóstico `PicsDiag` (que já despejava appinfo de um app fixo em disco e logava access token) fica compilado fora mesmo em builds `-Logging`, e tokens nunca são gravados nos logs.

Mais detalhes em [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) (seção Segurança).

---

## Limitações e cota

- **Cota do lua.tools**: o limite de 25 downloads/dia é aplicado no servidor do lua.tools (por conta; vale para luas e para os zips de correção do `/api/denuvo/download`). O BetterLuaTools **não contorna** essa cota; os fallbacks (luavault/fixcache/fixstate) apenas reaproveitam o que já foi baixado nesta máquina. Um zip de correção que nunca foi baixado depende do reset diário ou de assinatura Supporter no lua.tools.
- **Página do jogo no BPM** usa classes/nós internos do GamepadUI (`m_Tree`, construtor `Ctor(tree, parent, ring)`, `layout` 0/1). O script localiza o botão principal por sinais estruturais (nó `autoFocus` + `overview.appid`) com fallback por palavras em vários idiomas; mudanças grandes da Valve podem exigir ajuste em `frontend/luatools-bpm.js`.
- **`Invalid content configuration` / 0 usable depots**: causado por appinfo ausente/em troca no cache vivo do PICS logo após um hot-add. O guard do `BuildDepotDependency` falha a chamada e o self-heal reavalia o app a cada 2 s por até ~90 s até o appinfo chegar; o download nativo então prossegue. Se persistir, use **Reiniciar Steam**.
- **BetterSteamTools depende dos padrões do `steam-monitor`** para a build da Steam em uso (baixados automaticamente para `<Steam>\opensteamtool\pattern|ipc`). Se a Steam atualizar e um hook deixar de existir, o hook é pulado sem crash, mas o hot-add pode parar até o upstream publicar o padrão novo.
- **`dwmapi.dll` precisa ser o do par embutido no `OpenSteamTool.dll`** (o `ProxyHeal` reescreve o arquivo no próximo boot se divergir). Nunca use um `dwmapi.dll` Debug na raiz da Steam.
- **Atualizações e compatibilidade com futuras versões do LuaTools**: o app se atualiza pelas releases Velopack DESTE fork (automático ao abrir pela Steam e manual em Configurações), então futuras versões do BetterLuaTools trazem a compatibilidade com o LuaTools upstream mantendo sempre as nossas modificações. O updater do BetterSteamTools é compilado fora, o updater do TOML fica desligado, a "atualização" oficial do BetterSteamTools nunca é oferecida e atualizações do plugin oficial não sobrescrevem o bpm-mod. Se uma atualização oficial do LuaTools/BST/Steam trocar nossos arquivos mesmo assim, a próxima execução do BetterLuaTools detecta e reaplica o patch automaticamente (UAC).
- **Timers do CEF no BPM**: o webview da loja no Big Picture informa `visibilityState = "hidden"` e estrangula `setTimeout`/`setInterval`. Por isso o polyfill entrega respostas via `__ltDeliver`, os focos iniciais dos modais BPM são síncronos e o botão "Abrir página do jogo" é selecionado de forma síncrona pelo controlador (o ciclo do popup usa o poll de 350 ms, que o Chromium mantém rodando mais lento).
- **Controle**: o controle virtual (ViGEm/XInput) não aparece em `navigator.getGamepads()` no CEF do BPM; os eventos chegam como `vgp_*` e a navegação nativa usa a árvore de foco do GamepadUI. No desktop, o scanner/Gamepad API legado da loja continua ativo.
- **Correções só-manifesto** não têm revert (não há backup de lua/manifestos a restaurar).
- **Steam para Windows** apenas; testado com a Steam de dezembro/2026 (build 1797911173).

---

## Estrutura do repositório

```
src/                      código C# do LuaTools 1.3.4 + mods do BetterLuaTools (branch betterluatools)
tests/                    testes .NET do LuaTools (inclui BigPictureNavigationTests)
packaging/
  patch-steam.ps1         helper elevado: backup dos originais, instala os DLLs do BST patchados, desliga o updater no TOML
  restore-steam.ps1       helper elevado: restaura/remove os arquivos da Steam na desinstalação (preserva o modo)
frontend/
  luatools-bpm.js         injetado no GamepadUI (linha de botões, modais, correções, add)
  luatools.js             injetado na loja (botão/popup + controlador de overlays)
bst/
  btl-hotadd.patch        patch do BetterSteamTools (hot-add/hot-remove, locks, self-heal, updater OFF)
  build-bst-release.ps1   compila o BetterSteamTools patchado (clona upstream, aplica patch, CMake+Ninja)
scripts/
  New-VelopackRelease.ps1 gera a release estilo oficial: setup, portable zip, nupkg, RELEASES, releases.win.json
  Sync-Upstream.ps1     rebases this fork onto a newer upstream LuaTools tag (maintainer helper)
doc/                      documentação (arquitetura, instalação, compilação, auditoria)
THIRD-PARTY-NOTICES.md    licenças e créditos de terceiros (leia antes de redistribuir)
CHANGELOG.md              histórico de versões
LICENSE                   licença MIT do LuaTools (mantida do upstream)
```

Diretórios gerados localmente e **não versionados**: `build/` (DLLs compilados), `publish/`, `packaging/stage/`, `dist/` (release), `bin/`/`obj/`.

---

## Documentação

- [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) — como tudo funciona por dentro: componentes, rotas HTTP, bridge CEF, fila de downloads, correções, patch do BetterSteamTools, frontends, segurança.
- [doc/INSTALL.md](doc/INSTALL.md) — instalar, desinstalar, backups, flags, auto-update, solução de problemas.
- [doc/BUILD.md](doc/BUILD.md) — requisitos, compilar C# e C++, rodar testes, empacotar release.
- [doc/AUDIT.md](doc/AUDIT.md) — achados da auditoria (frontend, backend, BST, scripts) e o que foi corrigido.
- [doc/LuaTools-README.original.md](doc/LuaTools-README.original.md) — README original do LuaTools (upstream).

---

## Licença e créditos

- O código-base do LuaTools é **MIT** (`LICENSE`, Copyright (c) 2026 LuaTools) e continua MIT neste fork.
- As modificações próprias do BetterLuaTools (scripts de instalação, `frontend/luatools-bpm.js`, alterações em `frontend/luatools.js`, documentação e correções em `src/`) são distribuídas sob **MIT**.
- `bst/btl-hotadd.patch` é um patch derivado do **BetterSteamTools / OpenSteamTool**, que é **GPL-3.0**: o patch e os DLLs gerados (`OpenSteamTool.dll`/`dwmapi.dll`) seguem a GPL-3.0. Veja [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) e [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt).
- `frontend/luatools.js` deriva do plugin público [madoiscool/ltsteamplugin](https://github.com/madoiscool/ltsteamplugin) (sem arquivo de licença no repositório upstream até a publicação); crédito ao autor e mantido apenas para interoperabilidade — veja [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Créditos: [madoiscool/LuaTools](https://github.com/madoiscool/LuaTools), [madoiscool/BetterSteamTools](https://github.com/madoiscool/BetterSteamTools), [OpenSteam001/OpenSteamTool](https://github.com/OpenSteam001/OpenSteamTool), [madoiscool/ltsteamplugin](https://github.com/madoiscool/ltsteamplugin), [madoiscool/steam-monitor](https://github.com/madoiscool/steam-monitor), [IlluminaeX/luatools-tools](https://github.com/IlluminaeX/luatools-tools) e [swwayps/luatools-moon](https://github.com/swwayps/luatools-moon).

---

**Aviso**: este projeto modifica o comportamento local do cliente Steam e do LuaTools. Use apenas com jogos/licenças que você tem direito de usar, respeitando os termos de serviço da Steam e a legislação da sua região. O projeto não hospeda nem distribui conteúdo de jogos nem contorna limites de servidores de terceiros.