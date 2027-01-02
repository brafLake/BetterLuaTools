# NO MORE STEAM RESETS

**BetterLuaTools** é um fork do LuaTools 1.3.4 para **Steam Big Picture (GamepadUI)** e desktop: **adicione, remova e corrija jogos sem reiniciar a Steam.**

---

## As quatro coisas que importam

### 1. NO MORE STEAM RESETS
Adicione ou remova um jogo do LuaTools direto na **página do jogo no Big Picture** (ou no popup da loja). Com o **BetterSteamTools** patchado (`v1.1.1-btl` hot-add / hot-remove), o jogo entra na biblioteca e instala na hora - **sem reiniciar a Steam, sem resetar o Big Picture**. Funciona no Big Picture e no desktop, com controle (D-pad / A / B).

### 2. NOVO: BetterOnlineFix, uma correção online feita no seu PC
O jogo não tem correção online, ou a que você achou não funciona? O **BetterOnlineFix** monta uma no seu próprio PC, com um clique, como alternativa ao online-fix.

- **Ele olha o jogo, não uma lista de nomes.** Lê os arquivos do jogo para descobrir como funciona o online dele, então **jogos novos também entram**, se forem compatíveis.
- **Funciona com** jogos que têm as salas na **Steam**, na **Epic** (64 bits) ou no **Photon** (Unity, 64 bits).
- **Para jogar junto:** todos aplicam e usam a mesma versão do jogo. Depois é só convidar os amigos pela Steam, como sempre.
- **Dá para desfazer quando quiser:** os arquivos originais ficam guardados, e **Reverter** devolve tudo.
- **Onde fica:** no botão **Corrigir** da página do jogo, no fim da lista.

É novo e pode não funcionar em todos os jogos; quando há dúvida, a descrição avisa. Não aparece em jogos com anti-cheat ou com salas nos servidores do próprio estúdio.

### 3. Suporte total ao modo Big Picture, sem resets
Adicione, instale, remova e corrija jogos com o controle, **sem sair do Big Picture e sem reiniciar a Steam**. O botão **Corrigir** na página do jogo tem seletor de correções, detalhes, progresso ao vivo, cancelar com confirmação real, **aplicar e reverter**. As correções online também vêm do próprio **Online-Fix.me**, sem conta e sem limite diário. Cada item aparece claramente como **BetterOnlineFix**, **Online-Fix.me**, **LuaTools Fix** ou **Ryuu's Manifest Fix**. No **desktop**, **Corrigir** e **Remover** aparecem na página do jogo na biblioteca, ao lado da engrenagem. Remover um jogo instalado também o desinstala.

### 4. Fallback Ryuu's Manifest: +50 downloads grátis/dia
Provedor opcional para downloads de `.lua`, manifestos e correções - **+50 downloads grátis/dia** além dos 25/dia do lua.tools (provedor separado, com limites e termos próprios; a cota do lua.tools nunca é burlada).

- **Configurações > Ryuu's Manifest** (logo abaixo de Conta): conecte com o Discord, copie o `auth_key` em `generator.ryuu.lol/api`, cole e escolha **lua.tools primeiro com fallback no Ryuu** (padrão), **Ryuu primeiro** ou **nunca usar**.
- Quando o lua.tools atinge o limite diário e não há cópia local, o BetterLuaTools baixa o ZIP de manifestos completo do Ryuu (pins ativos + arquivos `.manifest`) e instala pelo fluxo normal.
- As correções do Ryuu usam o mesmo fluxo de aplicar/reverter (itens `ryuu:<arquivo>`).
- Um **popup único na primeira abertura** ensina a configurar.
- Todos os balões no Big Picture seguem **o idioma que a Steam está usando** (30 idiomas).

---

## Baixar e instalar

| Arquivo | O que é |
| --- | --- |
| **`BetterLuaTools-win-Setup.exe`** | Instalador de um clique por usuário (no estilo do Setup oficial do LuaTools): sem assistente, instala em `%LOCALAPPDATA%\BetterLuaTools`, cria atalhos na Área de Trabalho + Menu Iniciar e abre o app |
| **`BetterLuaTools-win-Portable.zip`** | Opção portable: extraia em qualquer pasta e execute `BetterLuaTools.exe` |
| `BetterLuaTools-<version>-full.nupkg`, `RELEASES`, `releases.win.json` | Feed Velopack usado pelo atualizador do próprio app |

1. Baixe **`BetterLuaTools-win-Setup.exe`** da Release mais recente e dê dois cliques.
2. Na primeira execução, o app aplica o BetterSteamTools patchado na Steam (os arquivos originais ficam em backup e são restaurados na desinstalação). Se houver jogo rodando, o patch espera a próxima execução.
3. Jogue: abra a página de um jogo no Big Picture e use **Adicionar / Remover / Corrigir** - **sem reiniciar a Steam**.

**Requisitos:** Windows 10/11 x64 e Steam. O Setup instala o .NET 8 Desktop Runtime automaticamente quando falta. O app não precisa de administrador (UAC só quando a pasta da Steam não aceita gravação).

**Desinstalar:** Windows *Configurações > Aplicativos > BetterLuaTools* (o desinstalador restaura os arquivos originais da Steam).

---

## Atualizações, compatibilidade e segurança

- **As atualizações vêm deste repositório no GitHub**: o app consulta o feed de Releases de `brafLake/BetterLuaTools` (automático ao abrir pela Steam e em *Verificar atualizações* nas Configurações). Cada release traz o app patchado + payload, então **nossas modificações sempre prevalecem** e novas versões mantêm compatibilidade com versões mais novas do LuaTools.
- **Fallbacks locais**: `luavault`, `fixcache` e `fixstate` reaproveitam o que já está na sua máquina. O Ryuu's Manifest é opcional e separado; o plano grátis permite 50 downloads/dia nos termos do próprio Ryuu (não afiliado).
- **Arquivos da Steam protegidos**: `OpenSteamTool.dll`, `dwmapi.dll` e `opensteamtool.toml` patchados são salvos em backup antes e restaurados na desinstalação; a pasta do plugin oficial do LuaTools não é alterada (`bpm-mod` vence).

---

## Documentação e idiomas

- [doc/INSTALL.md](doc/INSTALL.md) - instalação, portable, desinstalação, Ryuu, solução de problemas (inglês)
- [doc/ARCHITECTURE.md](doc/ARCHITECTURE.md) - como funciona por dentro (inglês)
- [doc/BUILD.md](doc/BUILD.md) - compilação, release Velopack, sincronização com futuras versões do LuaTools (inglês)
- [README.md](README.md) - English · [README.es.md](README.es.md) - Español · [README.zh-CN.md](README.zh-CN.md) - 简体中文 · [README.ru.md](README.ru.md) - Русский
- [CHANGELOG.md](CHANGELOG.md) · [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

**Licença:** MIT para a base LuaTools e as mudanças do BetterLuaTools. O patch e as DLLs do BetterSteamTools são GPL-3.0. Ryuu's Manifest é um serviço de terceiros sem afiliação.

> Modifica o comportamento local da Steam/LuaTools. Use apenas com jogos e licenças que você tem direito de usar, respeitando os termos da Steam e as leis locais. Nenhum conteúdo de jogo é hospedado ou distribuído.