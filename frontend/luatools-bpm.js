(function () {
  "use strict";
  if (window.__LuaToolsBpmReady === true) return;

  // The same script serves the desktop library window. There it only adds the Fix and Remove buttons beside the
  // game page's own icons (no controller tree, no Add/Remove row); the dialogs are shared.
  var DESKTOP = window.__LUATOOLS_DESKTOP_LIBRARY__ === true;
  var DESK_CLASS = "ltbpm-desk";
  var DESK_COMPACT_BELOW = 900;
  // With its words, Remove would push out the play time and the achievements Steam shows in the same bar.
  var DESK_REMOVE_COMPACT_BELOW = 1120;
  var ROW_ID = "ltbpm-row";
  var STYLE_ID = "ltbpm-style";
  var TICK_MIN_MS = 450;
  var PRESENCE_REFRESH_MS = 15000;
  var ADD_POLL_MS = 700;
  var SHORTCUT_IDS = 2147483648; // Steam gives non-Steam games ids from here on
  var DESK_BAR_MAX_HEIGHT = 120;

  var state = {
    appid: null,
    added: false,
    includedIn: 0, // base game whose .lua already unlocks this DLC
    gameName: "",
    overview: null,
    checkingAppId: null,
    presenceRequest: null,
    lastPresenceAt: 0,
    playBtn: null,
    playNode: null,
    playParent: null,
    nativeWrap: null,
    rowEl: null,
    rowNodes: [],
    modal: null,
    addFlow: null,
    lastTick: 0,
    scheduled: null,
    observer: null,
    poll: null,
    // Kept after the Play section disappears (e.g. the app leaves the library right after a
    // LuaTools remove) so a modal opened at that moment can still mount its nav nodes.
    lastTree: null,
    lastRootEl: null,
    navCtor: null,
    lastPlayBtn: null,
    // Fixes ("Correções"): list loaded for the current game page, plus the active apply flow.
    fixes: [],
    fixInstalled: false,
    fixAppId: null,
    fixLoadedAt: 0,
    fixFlow: null,
    fixBusy: null, // the request behind the last press of the Fix button, while it is being answered
    revertFlow: null,
    rowSig: "",
    noStatePolls: 0,
    // DLC of the game on screen (ours or bought), asked once per page.
    dlcList: [],
    dlcCost: 0,
    dlcPerDlc: false,
    dlcRetries: 0,
    dlcRetry: null,
    dlcAsked: null,
    dlcRequest: null,
  };

  function log(msg) {
    try {
      console.log("[LuaTools/BPM] " + msg);
    } catch (_) {}
  }

  // ── Localization: every Steam UI language ──────────────────────────────────────────────────
  // The CEF injector prepends window.__LuaToolsSteamLang (resolved from Steam's HKCU Language value)
  // before this script, so the balloons use the exact language the user runs Steam in (not only
  // Portuguese/English). Keys match the T() keys used by the modals below.
  var BPM_LOCALES = {"en":{"add":"Add via BetterLuaTools","remove":"Remove via BetterLuaTools","restart":"Restart Steam","addChecking":"Checking availability.","addStarting":"Starting download.","addDownloading":"Downloading from {name}{pct}.","addPick":"Choose the download source:","addNoSource":"No download source is available for this game.","addDone":"Game added via BetterLuaTools!\nRestart Steam to open the game page and install.","addDoneHot":"Game added via BetterLuaTools!\nThe game page opens in Big Picture so you can install it.","openGamePage":"Open game page","openPageFail":"Could not open the game page.","addFail":"Could not add the game.","addLost":"Could not read the add progress. Try again.","restartAndOpen":"Restart and open","restartOpenMsg":"Restart Steam now?\nBig Picture comes back and opens this game's page to install.","restartMsg":"Restart Steam now?\nBig Picture comes back after the restart.","removeMsg":"Remove this game via BetterLuaTools?\nIt leaves your library.","removedMsg":"Game removed via BetterLuaTools.","cancel":"Cancel","ok":"OK","later":"Later","hide":"Hide","restartBtn":"Restart Steam","removeBtn":"Remove","restartFail":"Could not restart Steam.","removeFail":"Could not remove the game.","uninstallMsg":"Remove this game via BetterLuaTools and uninstall it?\nIts files are deleted from this PC and it leaves your library.","uninstallBtn":"Remove and uninstall","uninstalling":"Uninstalling the game.","uninstalledMsg":"Game uninstalled and removed via BetterLuaTools.","uninstallFail":"Steam did not uninstall the game, so nothing was removed. Close the game and try again.","fix":"Fix","fixAppliedSuffix":"applied","fixPickerTitle":"BetterLuaTools — Fixes","fixPick":"Choose the fix for {name}:","fixNone":"No fixes available for this game.","fixDetailsTitle":"BetterLuaTools — Fix","fixPartsManifestFix":"Will apply: manifest (lua) + fix files (extracted into the game folder).","fixPartsManifest":"Will apply: manifest (lua) pinning the build.","fixPartsFix":"Will apply: fix files (extracted into the game folder, backed up for revert).","fixPartsNone":"This fix has no files to download.","fixUnavailable":"This fix is not available for this game right now.","fixNotInstalled":"Install the game before applying this fix's files.","fixIsApplied":"This fix is already applied.","fixApply":"Apply fix","fixRevert":"Revert fix","fixStarting":"Starting fix.","fixApplying":"Applying fix.","fixRunning":"Fix in progress.","fixManifestDownload":"Downloading the fix manifest.{pct}","fixManifestInstall":"Applying the manifest (lua).","fixFilesDownload":"Downloading fix files.{pct}","fixFilesApply":"Extracting fix files into the game folder.","fixDone":"Fix applied successfully!","fixFail":"Could not apply the fix.","fixCancelled":"Fix cancelled.","fixReverting":"Reverting the fix.","fixReverted":"Fix reverted successfully.","fixRevertFail":"Could not revert the fix.","fixRyuuNote":"Uses your Ryuu's Manifest key and counts toward Ryuu's daily limit, not lua.tools'.","noAnswer":"BetterLuaTools didn't answer. Check that the app is open and try again.","dlcAdded":"DLCs added: {n}","dlcNotYet":"The source does not have this DLC yet.","dlcFix":"Revert the fix first, then update the DLCs.","dlcBusy":"Another operation is running for this game. Try again in a moment.","dlcFail":"Could not update the DLCs.","included":"Included in the base game","dlcInstall":"Install DLCs","dlcInstallN":"Install DLCs ({n})","dlcList":"DLC of this game:","dlcIncluded":"Unlocked","dlcOff":"Turned off","dlcMissing":"Missing","dlcCost":"This uses {n} of today's downloads.","dlcConfirm":"Install","dlcAll":"All DLCs are already unlocked.","dlcDownload":"Steam will download the content.","dlcNotInSource":"The source does not have: {names}","dlcLogin":"Sign in to your account in the app first."},"pt-BR":{"add":"Adicionar via BetterLuaTools","remove":"Remover via BetterLuaTools","restart":"Reiniciar Steam","addChecking":"Verificando disponibilidade.","addStarting":"Iniciando download.","addDownloading":"Baixando de {name}{pct}.","addPick":"Escolha a fonte de download:","addNoSource":"Nenhuma fonte de download disponível para este jogo.","addDone":"Jogo adicionado via BetterLuaTools!\nReinicie o Steam para abrir a página do jogo e instalar.","addDoneHot":"Jogo adicionado via BetterLuaTools!\nA página do jogo abre no Big Picture para você instalar.","openGamePage":"Abrir página do jogo","openPageFail":"Não foi possível abrir a página do jogo.","addFail":"Não foi possível adicionar o jogo.","addLost":"Não foi possível consultar o andamento do add. Tente de novo.","restartAndOpen":"Reiniciar e abrir","restartOpenMsg":"Reiniciar o Steam agora?\nO Big Picture volta e abre a página deste jogo para instalar.","restartMsg":"Reiniciar o Steam agora?\nO Big Picture volta depois do reinício.","removeMsg":"Remover este jogo via BetterLuaTools?\nEle sai da biblioteca.","removedMsg":"Jogo removido via BetterLuaTools.","cancel":"Cancelar","ok":"OK","later":"Depois","hide":"Ocultar","restartBtn":"Reiniciar Steam","removeBtn":"Remover","restartFail":"Não foi possível reiniciar o Steam.","removeFail":"Não foi possível remover o jogo.","uninstallMsg":"Remover este jogo via BetterLuaTools e desinstalar?\nOs arquivos dele são apagados deste PC e ele sai da biblioteca.","uninstallBtn":"Remover e desinstalar","uninstalling":"Desinstalando o jogo.","uninstalledMsg":"Jogo desinstalado e removido via BetterLuaTools.","uninstallFail":"A Steam não desinstalou o jogo, então nada foi removido. Feche o jogo e tente de novo.","fix":"Corrigir","fixAppliedSuffix":"aplicada","fixPickerTitle":"BetterLuaTools — Correções","fixPick":"Escolha a correção para {name}:","fixNone":"Nenhuma correção disponível para este jogo.","fixDetailsTitle":"BetterLuaTools — Correção","fixPartsManifestFix":"Serão aplicados: manifesto (lua) + arquivos de correção (extraídos na pasta do jogo).","fixPartsManifest":"Será aplicado: manifesto (lua) com a build indicada.","fixPartsFix":"Serão aplicados: arquivos de correção (extraídos na pasta do jogo, com backup para reverter).","fixPartsNone":"Esta correção não tem arquivos para baixar.","fixUnavailable":"Esta correção não está disponível para este jogo agora.","fixNotInstalled":"Instale o jogo antes de aplicar os arquivos desta correção.","fixIsApplied":"Esta correção já está aplicada.","fixApply":"Aplicar correção","fixRevert":"Remover correção","fixStarting":"Iniciando correção.","fixApplying":"Aplicando correção.","fixRunning":"Correção em andamento.","fixManifestDownload":"Baixando o manifesto da correção.{pct}","fixManifestInstall":"Aplicando o manifesto (lua).","fixFilesDownload":"Baixando os arquivos da correção.{pct}","fixFilesApply":"Extraindo os arquivos da correção na pasta do jogo.","fixDone":"Correção aplicada com sucesso!","fixFail":"Não foi possível aplicar a correção.","fixCancelled":"Correção cancelada.","fixReverting":"Revertendo a correção.","fixReverted":"Correção revertida com sucesso.","fixRevertFail":"Não foi possível reverter a correção.","fixRyuuNote":"Usa a sua chave do Ryuu's Manifest e conta no limite diário do Ryuu, não no do lua.tools.","noAnswer":"O BetterLuaTools não respondeu. Confira se o app está aberto e tente de novo.","dlcAdded":"DLCs adicionadas: {n}","dlcNotYet":"A fonte ainda não tem esta DLC.","dlcFix":"Reverta a correção primeiro e depois atualize as DLCs.","dlcBusy":"Há outra operação em andamento neste jogo. Tente de novo em instantes.","dlcFail":"Não foi possível atualizar as DLCs.","included":"Já incluída no jogo base","dlcInstall":"Instalar DLCs","dlcInstallN":"Instalar DLCs ({n})","dlcList":"DLCs deste jogo:","dlcIncluded":"Liberada","dlcOff":"Desligada","dlcMissing":"Faltando","dlcCost":"Isto usa {n} dos downloads de hoje.","dlcConfirm":"Instalar","dlcAll":"Todas as DLCs já estão liberadas.","dlcDownload":"A Steam vai baixar o conteúdo.","dlcNotInSource":"A fonte não tem: {names}","dlcLogin":"Entre na sua conta no app primeiro."},"pt":{"add":"Adicionar via BetterLuaTools","remove":"Remover via BetterLuaTools","restart":"Reiniciar o Steam","addChecking":"A verificar disponibilidade.","addStarting":"A iniciar download.","addDownloading":"A transferir de {name}{pct}.","addPick":"Escolha a fonte de download:","addNoSource":"Nenhuma fonte de download disponível para este jogo.","addDone":"Jogo adicionado via BetterLuaTools!\nReinicia o Steam para abrir a página do jogo e instalar.","addDoneHot":"Jogo adicionado via BetterLuaTools!\nA página do jogo abre em Big Picture para poderes instalar.","openGamePage":"Abrir página do jogo","openPageFail":"Não foi possível abrir a página do jogo.","addFail":"Não foi possível adicionar o jogo.","addLost":"Não foi possível consultar o progresso. Tenta novamente.","restartAndOpen":"Reiniciar e abrir","restartOpenMsg":"Reiniciar o Steam agora?\nO Big Picture regressa e abre a página deste jogo para instalar.","restartMsg":"Reiniciar o Steam agora?\nO Big Picture regressa após o reinício.","removeMsg":"Remover este jogo via BetterLuaTools?\nEle sai da biblioteca.","removedMsg":"Jogo removido via BetterLuaTools.","cancel":"Cancelar","ok":"OK","later":"Mais tarde","hide":"Ocultar","restartBtn":"Reiniciar o Steam","removeBtn":"Remover","restartFail":"Não foi possível reiniciar o Steam.","removeFail":"Não foi possível remover o jogo.","uninstallMsg":"Remover este jogo via BetterLuaTools e desinstalá-lo?\nOs ficheiros são apagados deste PC e o jogo sai da biblioteca.","uninstallBtn":"Remover e desinstalar","uninstalling":"A desinstalar o jogo.","uninstalledMsg":"Jogo desinstalado e removido via BetterLuaTools.","uninstallFail":"A Steam não desinstalou o jogo, por isso nada foi removido. Feche o jogo e tente novamente.","fix":"Corrigir","fixAppliedSuffix":"aplicada","fixPickerTitle":"BetterLuaTools — Correções","fixPick":"Escolhe a correção para {name}:","fixNone":"Nenhuma correção disponível para este jogo.","fixDetailsTitle":"BetterLuaTools — Correção","fixPartsManifestFix":"Serão aplicados: manifesto (lua) + ficheiros de correção (extraídos para a pasta do jogo).","fixPartsManifest":"Será aplicado: manifesto (lua) com a build indicada.","fixPartsFix":"Serão aplicados: ficheiros de correção (extraídos para a pasta do jogo, com cópia para reverter).","fixPartsNone":"Esta correção não tem ficheiros para transferir.","fixUnavailable":"Esta correção não está disponível para este jogo agora.","fixNotInstalled":"Instala o jogo antes de aplicar os ficheiros desta correção.","fixIsApplied":"Esta correção já está aplicada.","fixApply":"Aplicar correção","fixRevert":"Remover correção","fixStarting":"A iniciar correção.","fixApplying":"A aplicar correção.","fixRunning":"Correção em curso.","fixManifestDownload":"A transferir o manifesto da correção.{pct}","fixManifestInstall":"A aplicar o manifesto (lua).","fixFilesDownload":"A transferir os ficheiros da correção.{pct}","fixFilesApply":"A extrair os ficheiros da correção para a pasta do jogo.","fixDone":"Correção aplicada com sucesso!","fixFail":"Não foi possível aplicar a correção.","fixCancelled":"Correção cancelada.","fixReverting":"A reverter a correção.","fixReverted":"Correção revertida com sucesso!","fixRevertFail":"Não foi possível reverter a correção.","fixRyuuNote":"Usa a sua chave do Ryuu's Manifest e conta para o limite diário do Ryuu, não para o do lua.tools.","noAnswer":"O BetterLuaTools não respondeu. Verifique se a aplicação está aberta e tente novamente.","dlcAdded":"DLC adicionados: {n}","dlcNotYet":"A fonte ainda não tem este DLC.","dlcFix":"Reverta primeiro a correção e depois atualize os DLC.","dlcBusy":"Há outra operação em curso neste jogo. Tente novamente dentro de momentos.","dlcFail":"Não foi possível atualizar os DLC.","included":"Já incluído no jogo base","dlcInstall":"Instalar DLC","dlcInstallN":"Instalar DLC ({n})","dlcList":"DLC deste jogo:","dlcIncluded":"Desbloqueado","dlcOff":"Desativado","dlcMissing":"Em falta","dlcCost":"Isto usa {n} das transferências de hoje.","dlcConfirm":"Instalar","dlcAll":"Todos os DLC já estão desbloqueados.","dlcDownload":"A Steam vai transferir o conteúdo.","dlcNotInSource":"A fonte não tem: {names}","dlcLogin":"Inicie primeiro sessão na sua conta na aplicação."},"es":{"add":"Añadir con BetterLuaTools","remove":"Quitar con BetterLuaTools","restart":"Reiniciar Steam","addChecking":"Comprobando disponibilidad.","addStarting":"Iniciando descarga.","addDownloading":"Descargando de {name}{pct}.","addPick":"Elige la fuente de descarga:","addNoSource":"No hay ninguna fuente de descarga disponible para este juego.","addDone":"¡Juego añadido con BetterLuaTools!\nReinicia Steam para abrir la página del juego e instalarlo.","addDoneHot":"¡Juego añadido con BetterLuaTools!\nLa página del juego se abre en Big Picture para que lo instales.","openGamePage":"Abrir página del juego","openPageFail":"No se pudo abrir la página del juego.","addFail":"No se pudo añadir el juego.","addLost":"No se pudo leer el progreso. Inténtalo de nuevo.","restartAndOpen":"Reiniciar y abrir","restartOpenMsg":"¿Reiniciar Steam ahora?\nBig Picture vuelve y abre la página de este juego para instalarlo.","restartMsg":"¿Reiniciar Steam ahora?\nBig Picture vuelve después del reinicio.","removeMsg":"¿Quitar este juego con BetterLuaTools?\nSaldrá de tu biblioteca.","removedMsg":"Juego quitado con BetterLuaTools.","cancel":"Cancelar","ok":"OK","later":"Más tarde","hide":"Ocultar","restartBtn":"Reiniciar Steam","removeBtn":"Quitar","restartFail":"No se pudo reiniciar Steam.","removeFail":"No se pudo quitar el juego.","uninstallMsg":"¿Quitar este juego con BetterLuaTools y desinstalarlo?\nSus archivos se borran de este PC y sale de tu biblioteca.","uninstallBtn":"Quitar y desinstalar","uninstalling":"Desinstalando el juego.","uninstalledMsg":"Juego desinstalado y quitado con BetterLuaTools.","uninstallFail":"Steam no desinstaló el juego, así que no se quitó nada. Cierra el juego e inténtalo de nuevo.","fix":"Corregir","fixAppliedSuffix":"aplicada","fixPickerTitle":"BetterLuaTools — Correcciones","fixPick":"Elige la corrección para {name}:","fixNone":"No hay correcciones disponibles para este juego.","fixDetailsTitle":"BetterLuaTools — Corrección","fixPartsManifestFix":"Se aplicarán: manifiesto (lua) + archivos de corrección (extraídos en la carpeta del juego).","fixPartsManifest":"Se aplicará: manifiesto (lua) fijando la build.","fixPartsFix":"Se aplicarán: archivos de corrección (extraídos en la carpeta del juego, con copia para revertir).","fixPartsNone":"Esta corrección no tiene archivos que descargar.","fixUnavailable":"Esta corrección no está disponible para este juego ahora mismo.","fixNotInstalled":"Instala el juego antes de aplicar los archivos de esta corrección.","fixIsApplied":"Esta corrección ya está aplicada.","fixApply":"Aplicar corrección","fixRevert":"Revertir corrección","fixStarting":"Iniciando corrección.","fixApplying":"Aplicando corrección.","fixRunning":"Corrección en curso.","fixManifestDownload":"Descargando el manifiesto de la corrección.{pct}","fixManifestInstall":"Aplicando el manifiesto (lua).","fixFilesDownload":"Descargando los archivos de la corrección.{pct}","fixFilesApply":"Extrayendo los archivos de la corrección en la carpeta del juego.","fixDone":"¡Corrección aplicada con éxito!","fixFail":"No se pudo aplicar la corrección.","fixCancelled":"Corrección cancelada.","fixReverting":"Revirtiendo la corrección.","fixReverted":"Corrección revertida con éxito.","fixRevertFail":"No se pudo revertir la corrección.","fixRyuuNote":"Usa tu clave de Ryuu's Manifest y cuenta para el límite diario de Ryuu, no para el de lua.tools.","noAnswer":"BetterLuaTools no respondió. Comprueba que la aplicación esté abierta e inténtalo de nuevo.","dlcAdded":"DLC añadidos: {n}","dlcNotYet":"La fuente todavía no tiene este DLC.","dlcFix":"Primero revierte la corrección y después actualiza los DLC.","dlcBusy":"Hay otra operación en curso en este juego. Inténtalo de nuevo en un momento.","dlcFail":"No se pudieron actualizar los DLC.","included":"Ya incluido en el juego base","dlcInstall":"Instalar DLC","dlcInstallN":"Instalar DLC ({n})","dlcList":"DLC de este juego:","dlcIncluded":"Desbloqueado","dlcOff":"Desactivado","dlcMissing":"Falta","dlcCost":"Esto usa {n} de las descargas de hoy.","dlcConfirm":"Instalar","dlcAll":"Todos los DLC ya están desbloqueados.","dlcDownload":"Steam descargará el contenido.","dlcNotInSource":"La fuente no tiene: {names}","dlcLogin":"Primero inicia sesión en tu cuenta en la aplicación."},"fr":{"add":"Ajouter via BetterLuaTools","remove":"Supprimer via BetterLuaTools","restart":"Redémarrer Steam","addChecking":"Vérification de la disponibilité.","addStarting":"Démarrage du téléchargement.","addDownloading":"Téléchargement depuis {name}{pct}.","addPick":"Choisissez la source de téléchargement :","addNoSource":"Aucune source de téléchargement disponible pour ce jeu.","addDone":"Jeu ajouté via BetterLuaTools !\nRedémarrez Steam pour ouvrir la page du jeu et l'installer.","addDoneHot":"Jeu ajouté via BetterLuaTools !\nLa page du jeu s'ouvre dans Big Picture pour que vous puissiez l'installer.","openGamePage":"Ouvrir la page du jeu","openPageFail":"Impossible d'ouvrir la page du jeu.","addFail":"Impossible d'ajouter le jeu.","addLost":"Impossible de lire la progression. Réessayez.","restartAndOpen":"Redémarrer et ouvrir","restartOpenMsg":"Redémarrer Steam maintenant ?\nBig Picture revient et ouvre la page de ce jeu pour l'installer.","restartMsg":"Redémarrer Steam maintenant ?\nBig Picture revient après le redémarrage.","removeMsg":"Supprimer ce jeu via BetterLuaTools ?\nIl quitte votre bibliothèque.","removedMsg":"Jeu supprimé via BetterLuaTools.","cancel":"Annuler","ok":"OK","later":"Plus tard","hide":"Masquer","restartBtn":"Redémarrer Steam","removeBtn":"Supprimer","restartFail":"Impossible de redémarrer Steam.","removeFail":"Impossible de supprimer le jeu.","uninstallMsg":"Retirer ce jeu via BetterLuaTools et le désinstaller ?\nSes fichiers sont supprimés de ce PC et il quitte votre bibliothèque.","uninstallBtn":"Retirer et désinstaller","uninstalling":"Désinstallation du jeu.","uninstalledMsg":"Jeu désinstallé et retiré via BetterLuaTools.","uninstallFail":"Steam n'a pas désinstallé le jeu, rien n'a donc été retiré. Fermez le jeu et réessayez.","fix":"Corriger","fixAppliedSuffix":"appliquée","fixPickerTitle":"BetterLuaTools — Correctifs","fixPick":"Choisissez le correctif pour {name} :","fixNone":"Aucun correctif disponible pour ce jeu.","fixDetailsTitle":"BetterLuaTools — Correctif","fixPartsManifestFix":"Seront appliqués : manifeste (lua) + fichiers du correctif (extraits dans le dossier du jeu).","fixPartsManifest":"Sera appliqué : manifeste (lua) épinglant la build.","fixPartsFix":"Seront appliqués : fichiers du correctif (extraits dans le dossier du jeu, sauvegardés pour restauration).","fixPartsNone":"Ce correctif n'a aucun fichier à télécharger.","fixUnavailable":"Ce correctif n'est pas disponible pour ce jeu pour le moment.","fixNotInstalled":"Installez le jeu avant d'appliquer les fichiers de ce correctif.","fixIsApplied":"Ce correctif est déjà appliqué.","fixApply":"Appliquer le correctif","fixRevert":"Restaurer le correctif","fixStarting":"Démarrage du correctif.","fixApplying":"Application du correctif.","fixRunning":"Correctif en cours.","fixManifestDownload":"Téléchargement du manifeste du correctif.{pct}","fixManifestInstall":"Application du manifeste (lua).","fixFilesDownload":"Téléchargement des fichiers du correctif.{pct}","fixFilesApply":"Extraction des fichiers du correctif dans le dossier du jeu.","fixDone":"Correctif appliqué avec succès !","fixFail":"Impossible d'appliquer le correctif.","fixCancelled":"Correctif annulé.","fixReverting":"Restauration du correctif.","fixReverted":"Correctif restauré avec succès.","fixRevertFail":"Impossible de restaurer le correctif.","fixRyuuNote":"Utilise ta clé Ryuu's Manifest et compte dans la limite quotidienne de Ryuu, pas dans celle de lua.tools.","noAnswer":"BetterLuaTools n'a pas répondu. Vérifiez que l'application est ouverte et réessayez.","dlcAdded":"DLC ajoutés : {n}","dlcNotYet":"La source n'a pas encore ce DLC.","dlcFix":"Annulez d'abord le correctif, puis mettez à jour les DLC.","dlcBusy":"Une autre opération est en cours pour ce jeu. Réessayez dans un instant.","dlcFail":"Impossible de mettre à jour les DLC.","included":"Déjà inclus dans le jeu de base","dlcInstall":"Installer les DLC","dlcInstallN":"Installer les DLC ({n})","dlcList":"DLC de ce jeu :","dlcIncluded":"Débloqué","dlcOff":"Désactivé","dlcMissing":"Manquant","dlcCost":"Ceci utilise {n} des téléchargements du jour.","dlcConfirm":"Installer","dlcAll":"Tous les DLC sont déjà débloqués.","dlcDownload":"Steam va télécharger le contenu.","dlcNotInSource":"La source n'a pas : {names}","dlcLogin":"Connectez-vous d'abord à votre compte dans l'application."},"de":{"add":"Über BetterLuaTools hinzufügen","remove":"Über BetterLuaTools entfernen","restart":"Steam neu starten","addChecking":"Verfügbarkeit wird geprüft.","addStarting":"Download wird gestartet.","addDownloading":"Wird von {name}{pct} heruntergeladen.","addPick":"Download-Quelle wählen:","addNoSource":"Für dieses Spiel ist keine Download-Quelle verfügbar.","addDone":"Spiel über BetterLuaTools hinzugefügt!\nStarte Steam neu, um die Spielseite zu öffnen und zu installieren.","addDoneHot":"Spiel über BetterLuaTools hinzugefügt!\nDie Spielseite öffnet sich in Big Picture, damit du installieren kannst.","openGamePage":"Spielseite öffnen","openPageFail":"Die Spielseite konnte nicht geöffnet werden.","addFail":"Das Spiel konnte nicht hinzugefügt werden.","addLost":"Der Fortschritt konnte nicht gelesen werden. Versuche es erneut.","restartAndOpen":"Neu starten und öffnen","restartOpenMsg":"Steam jetzt neu starten?\nBig Picture kehrt zurück und öffnet die Seite dieses Spiels zur Installation.","restartMsg":"Steam jetzt neu starten?\nBig Picture kehrt nach dem Neustart zurück.","removeMsg":"Dieses Spiel über BetterLuaTools entfernen?\nEs verschwindet aus deiner Bibliothek.","removedMsg":"Spiel über BetterLuaTools entfernt.","cancel":"Abbrechen","ok":"OK","later":"Später","hide":"Ausblenden","restartBtn":"Steam neu starten","removeBtn":"Entfernen","restartFail":"Steam konnte nicht neu gestartet werden.","removeFail":"Das Spiel konnte nicht entfernt werden.","uninstallMsg":"Dieses Spiel über BetterLuaTools entfernen und deinstallieren?\nSeine Dateien werden von diesem PC gelöscht und es verschwindet aus der Bibliothek.","uninstallBtn":"Entfernen und deinstallieren","uninstalling":"Das Spiel wird deinstalliert.","uninstalledMsg":"Spiel deinstalliert und über BetterLuaTools entfernt.","uninstallFail":"Steam hat das Spiel nicht deinstalliert, daher wurde nichts entfernt. Schließe das Spiel und versuche es erneut.","fix":"Beheben","fixAppliedSuffix":"angewendet","fixPickerTitle":"BetterLuaTools — Fixes","fixPick":"Wähle den Fix für {name}:","fixNone":"Für dieses Spiel sind keine Fixes verfügbar.","fixDetailsTitle":"BetterLuaTools — Fix","fixPartsManifestFix":"Wird angewendet: Manifest (lua) + Fix-Dateien (in den Spielordner entpackt).","fixPartsManifest":"Wird angewendet: Manifest (lua), das den Build festlegt.","fixPartsFix":"Wird angewendet: Fix-Dateien (in den Spielordner entpackt, mit Backup zum Zurücksetzen).","fixPartsNone":"Dieser Fix hat keine Dateien zum Herunterladen.","fixUnavailable":"Dieser Fix ist für dieses Spiel derzeit nicht verfügbar.","fixNotInstalled":"Installiere das Spiel, bevor du die Dateien dieses Fixes anwendest.","fixIsApplied":"Dieser Fix ist bereits angewendet.","fixApply":"Fix anwenden","fixRevert":"Fix zurücksetzen","fixStarting":"Fix wird gestartet.","fixApplying":"Fix wird angewendet.","fixRunning":"Fix läuft.","fixManifestDownload":"Manifest des Fixes wird heruntergeladen.{pct}","fixManifestInstall":"Manifest (lua) wird angewendet.","fixFilesDownload":"Fix-Dateien werden heruntergeladen.{pct}","fixFilesApply":"Fix-Dateien werden in den Spielordner entpackt.","fixDone":"Fix erfolgreich angewendet!","fixFail":"Der Fix konnte nicht angewendet werden.","fixCancelled":"Fix abgebrochen.","fixReverting":"Fix wird zurückgesetzt.","fixReverted":"Fix erfolgreich zurückgesetzt.","fixRevertFail":"Der Fix konnte nicht zurückgesetzt werden.","fixRyuuNote":"Nutzt deinen Ryuu's-Manifest-Schlüssel und zählt zum Tageslimit von Ryuu, nicht zu dem von lua.tools.","noAnswer":"BetterLuaTools hat nicht geantwortet. Prüfe, ob die App geöffnet ist, und versuche es erneut.","dlcAdded":"Hinzugefügte DLCs: {n}","dlcNotYet":"Die Quelle hat diesen DLC noch nicht.","dlcFix":"Mache zuerst den Fix rückgängig und aktualisiere dann die DLCs.","dlcBusy":"Für dieses Spiel läuft bereits ein Vorgang. Versuche es gleich noch einmal.","dlcFail":"Die DLCs konnten nicht aktualisiert werden.","included":"Bereits im Basisspiel enthalten","dlcInstall":"DLCs installieren","dlcInstallN":"DLCs installieren ({n})","dlcList":"DLCs dieses Spiels:","dlcIncluded":"Freigeschaltet","dlcOff":"Deaktiviert","dlcMissing":"Fehlt","dlcCost":"Das verbraucht {n} der heutigen Downloads.","dlcConfirm":"Installieren","dlcAll":"Alle DLCs sind bereits freigeschaltet.","dlcDownload":"Steam lädt die Inhalte herunter.","dlcNotInSource":"Die Quelle hat nicht: {names}","dlcLogin":"Melde dich zuerst in der App bei deinem Konto an."},"it":{"add":"Aggiungi tramite BetterLuaTools","remove":"Rimuovi tramite BetterLuaTools","restart":"Riavvia Steam","addChecking":"Verifica disponibilità.","addStarting":"Avvio download.","addDownloading":"Download da {name}{pct}.","addPick":"Scegli la fonte di download:","addNoSource":"Nessuna fonte di download disponibile per questo gioco.","addDone":"Gioco aggiunto tramite BetterLuaTools!\nRiavvia Steam per aprire la pagina del gioco e installarlo.","addDoneHot":"Gioco aggiunto tramite BetterLuaTools!\nLa pagina del gioco si apre in Big Picture per installarlo.","openGamePage":"Apri pagina del gioco","openPageFail":"Impossibile aprire la pagina del gioco.","addFail":"Impossibile aggiungere il gioco.","addLost":"Impossibile leggere l'avanzamento. Riprova.","restartAndOpen":"Riavvia e apri","restartOpenMsg":"Riavviare Steam ora?\nBig Picture torna e apre la pagina di questo gioco per installarlo.","restartMsg":"Riavviare Steam ora?\nBig Picture torna dopo il riavvio.","removeMsg":"Rimuovere questo gioco tramite BetterLuaTools?\nUscirà dalla tua libreria.","removedMsg":"Gioco rimosso tramite BetterLuaTools.","cancel":"Annulla","ok":"OK","later":"Più tardi","hide":"Nascondi","restartBtn":"Riavvia Steam","removeBtn":"Rimuovi","restartFail":"Impossibile riavviare Steam.","removeFail":"Impossibile rimuovere il gioco.","uninstallMsg":"Rimuovere questo gioco tramite BetterLuaTools e disinstallarlo?\nI suoi file vengono eliminati da questo PC e il gioco esce dalla libreria.","uninstallBtn":"Rimuovi e disinstalla","uninstalling":"Disinstallazione del gioco.","uninstalledMsg":"Gioco disinstallato e rimosso tramite BetterLuaTools.","uninstallFail":"Steam non ha disinstallato il gioco, quindi non è stato rimosso nulla. Chiudi il gioco e riprova.","fix":"Correggi","fixAppliedSuffix":"applicata","fixPickerTitle":"BetterLuaTools — Correzioni","fixPick":"Scegli la correzione per {name}:","fixNone":"Nessuna correzione disponibile per questo gioco.","fixDetailsTitle":"BetterLuaTools — Correzione","fixPartsManifestFix":"Verranno applicati: manifesto (lua) + file di correzione (estratti nella cartella del gioco).","fixPartsManifest":"Verrà applicato: manifesto (lua) che blocca la build.","fixPartsFix":"Verranno applicati: file di correzione (estratti nella cartella del gioco, con backup per il ripristino).","fixPartsNone":"Questa correzione non ha file da scaricare.","fixUnavailable":"Questa correzione non è disponibile per questo gioco al momento.","fixNotInstalled":"Installa il gioco prima di applicare i file di questa correzione.","fixIsApplied":"Questa correzione è già applicata.","fixApply":"Applica correzione","fixRevert":"Ripristina correzione","fixStarting":"Avvio correzione.","fixApplying":"Applicazione correzione.","fixRunning":"Correzione in corso.","fixManifestDownload":"Download del manifesto della correzione.{pct}","fixManifestInstall":"Applicazione del manifesto (lua).","fixFilesDownload":"Download dei file della correzione.{pct}","fixFilesApply":"Estrazione dei file della correzione nella cartella del gioco.","fixDone":"Correzione applicata con successo!","fixFail":"Impossibile applicare la correzione.","fixCancelled":"Correzione annullata.","fixReverting":"Ripristino della correzione.","fixReverted":"Correzione ripristinata con successo.","fixRevertFail":"Impossibile ripristinare la correzione.","fixRyuuNote":"Usa la tua chiave di Ryuu's Manifest e conta per il limite giornaliero di Ryuu, non per quello di lua.tools.","noAnswer":"BetterLuaTools non ha risposto. Controlla che l'app sia aperta e riprova.","dlcAdded":"DLC aggiunti: {n}","dlcNotYet":"La fonte non ha ancora questo DLC.","dlcFix":"Ripristina prima la correzione, poi aggiorna i DLC.","dlcBusy":"Un'altra operazione è in corso per questo gioco. Riprova tra poco.","dlcFail":"Impossibile aggiornare i DLC.","included":"Già incluso nel gioco base","dlcInstall":"Installa DLC","dlcInstallN":"Installa DLC ({n})","dlcList":"DLC di questo gioco:","dlcIncluded":"Sbloccato","dlcOff":"Disattivato","dlcMissing":"Mancante","dlcCost":"Questo usa {n} dei download di oggi.","dlcConfirm":"Installa","dlcAll":"Tutti i DLC sono già sbloccati.","dlcDownload":"Steam scaricherà i contenuti.","dlcNotInSource":"La fonte non ha: {names}","dlcLogin":"Accedi prima al tuo account nell'app."},"nl":{"add":"Toevoegen via BetterLuaTools","remove":"Verwijderen via BetterLuaTools","restart":"Steam opnieuw starten","addChecking":"Beschikbaarheid controleren.","addStarting":"Download starten.","addDownloading":"Downloaden van {name}{pct}.","addPick":"Kies de downloadbron:","addNoSource":"Geen downloadbron beschikbaar voor dit spel.","addDone":"Spel toegevoegd via BetterLuaTools!\nStart Steam opnieuw om de spelpagina te openen en te installeren.","addDoneHot":"Spel toegevoegd via BetterLuaTools!\nDe spelpagina opent in Big Picture zodat je kunt installeren.","openGamePage":"Spelpagina openen","openPageFail":"Kan de spelpagina niet openen.","addFail":"Kan het spel niet toevoegen.","addLost":"Kan de voortgang niet lezen. Probeer het opnieuw.","restartAndOpen":"Opnieuw starten en openen","restartOpenMsg":"Steam nu opnieuw starten?\nBig Picture komt terug en opent de pagina van dit spel om te installeren.","restartMsg":"Steam nu opnieuw starten?\nBig Picture komt terug na het opnieuw starten.","removeMsg":"Dit spel verwijderen via BetterLuaTools?\nHet verdwijnt uit je bibliotheek.","removedMsg":"Spel verwijderd via BetterLuaTools.","cancel":"Annuleren","ok":"OK","later":"Later","hide":"Verbergen","restartBtn":"Steam opnieuw starten","removeBtn":"Verwijderen","restartFail":"Kan Steam niet opnieuw starten.","removeFail":"Kan het spel niet verwijderen.","uninstallMsg":"Dit spel via BetterLuaTools verwijderen en de-installeren?\nDe bestanden worden van deze pc gewist en het spel verdwijnt uit je bibliotheek.","uninstallBtn":"Verwijderen en de-installeren","uninstalling":"Het spel wordt gede-installeerd.","uninstalledMsg":"Spel gede-installeerd en verwijderd via BetterLuaTools.","uninstallFail":"Steam heeft het spel niet gede-installeerd, dus er is niets verwijderd. Sluit het spel en probeer het opnieuw.","fix":"Oplossen","fixAppliedSuffix":"toegepast","fixPickerTitle":"BetterLuaTools — Oplossingen","fixPick":"Kies de oplossing voor {name}:","fixNone":"Geen oplossingen beschikbaar voor dit spel.","fixDetailsTitle":"BetterLuaTools — Oplossing","fixPartsManifestFix":"Wordt toegepast: manifest (lua) + oplossingsbestanden (uitgepakt in de spelmap).","fixPartsManifest":"Wordt toegepast: manifest (lua) dat de build vastzet.","fixPartsFix":"Wordt toegepast: oplossingsbestanden (uitgepakt in de spelmap, met back-up om terug te draaien).","fixPartsNone":"Deze oplossing heeft geen bestanden om te downloaden.","fixUnavailable":"Deze oplossing is momenteel niet beschikbaar voor dit spel.","fixNotInstalled":"Installeer het spel voordat je de bestanden van deze oplossing toepast.","fixIsApplied":"Deze oplossing is al toegepast.","fixApply":"Oplossing toepassen","fixRevert":"Oplossing terugdraaien","fixStarting":"Oplossing starten.","fixApplying":"Oplossing toepassen.","fixRunning":"Oplossing bezig.","fixManifestDownload":"Manifest van de oplossing downloaden.{pct}","fixManifestInstall":"Manifest (lua) toepassen.","fixFilesDownload":"Oplossingsbestanden downloaden.{pct}","fixFilesApply":"Oplossingsbestanden uitpakken in de spelmap.","fixDone":"Oplossing toegepast!","fixFail":"Kan de oplossing niet toepassen.","fixCancelled":"Oplossing geannuleerd.","fixReverting":"Oplossing terugdraaien.","fixReverted":"Oplossing teruggedraaid!","fixRevertFail":"Kan de oplossing niet terugdraaien.","fixRyuuNote":"Gebruikt je Ryuu's Manifest-sleutel en telt mee voor de daglimiet van Ryuu, niet voor die van lua.tools.","noAnswer":"BetterLuaTools reageerde niet. Controleer of de app geopend is en probeer het opnieuw.","dlcAdded":"Toegevoegde DLC's: {n}","dlcNotYet":"De bron heeft deze DLC nog niet.","dlcFix":"Maak eerst de fix ongedaan en werk daarna de DLC's bij.","dlcBusy":"Er loopt al een andere bewerking voor dit spel. Probeer het zo opnieuw.","dlcFail":"Kan de DLC's niet bijwerken.","included":"Al inbegrepen bij het basisspel","dlcInstall":"DLC's installeren","dlcInstallN":"DLC's installeren ({n})","dlcList":"DLC's van dit spel:","dlcIncluded":"Ontgrendeld","dlcOff":"Uitgeschakeld","dlcMissing":"Ontbreekt","dlcCost":"Dit gebruikt {n} van de downloads van vandaag.","dlcConfirm":"Installeren","dlcAll":"Alle DLC's zijn al ontgrendeld.","dlcDownload":"Steam downloadt de inhoud.","dlcNotInSource":"De bron heeft niet: {names}","dlcLogin":"Meld je eerst aan bij je account in de app."},"pl":{"add":"Dodaj przez BetterLuaTools","remove":"Usuń przez BetterLuaTools","restart":"Uruchom ponownie Steam","addChecking":"Sprawdzanie dostępności.","addStarting":"Rozpoczynanie pobierania.","addDownloading":"Pobieranie z {name}{pct}.","addPick":"Wybierz źródło pobierania:","addNoSource":"Brak dostępnego źródła pobierania dla tej gry.","addDone":"Gra dodana przez BetterLuaTools!\nUruchom ponownie Steam, aby otworzyć stronę gry i zainstalować.","addDoneHot":"Gra dodana przez BetterLuaTools!\nStrona gry otworzy się w Big Picture, abyś mógł zainstalować.","openGamePage":"Otwórz stronę gry","openPageFail":"Nie udało się otworzyć strony gry.","addFail":"Nie udało się dodać gry.","addLost":"Nie udało się odczytać postępu. Spróbuj ponownie.","restartAndOpen":"Uruchom ponownie i otwórz","restartOpenMsg":"Uruchomić Steam ponownie?\nBig Picture wróci i otworzy stronę tej gry do instalacji.","restartMsg":"Uruchomić Steam ponownie?\nBig Picture wróci po restarcie.","removeMsg":"Usunąć tę grę przez BetterLuaTools?\nZniknie z biblioteki.","removedMsg":"Gra usunięta przez BetterLuaTools.","cancel":"Anuluj","ok":"OK","later":"Później","hide":"Ukryj","restartBtn":"Uruchom ponownie Steam","removeBtn":"Usuń","restartFail":"Nie udało się uruchomić ponownie Steam.","removeFail":"Nie udało się usunąć gry.","uninstallMsg":"Usunąć tę grę przez BetterLuaTools i odinstalować ją?\nJej pliki zostaną skasowane z tego komputera, a gra zniknie z biblioteki.","uninstallBtn":"Usuń i odinstaluj","uninstalling":"Odinstalowywanie gry.","uninstalledMsg":"Gra odinstalowana i usunięta przez BetterLuaTools.","uninstallFail":"Steam nie odinstalował gry, więc nic nie zostało usunięte. Zamknij grę i spróbuj ponownie.","fix":"Napraw","fixAppliedSuffix":"zastosowana","fixPickerTitle":"BetterLuaTools — Poprawki","fixPick":"Wybierz poprawkę dla {name}:","fixNone":"Brak dostępnych poprawek dla tej gry.","fixDetailsTitle":"BetterLuaTools — Poprawka","fixPartsManifestFix":"Zostaną zastosowane: manifest (lua) + pliki poprawki (wypakowane do folderu gry).","fixPartsManifest":"Zostanie zastosowany: manifest (lua) przypinający build.","fixPartsFix":"Zostaną zastosowane: pliki poprawki (wypakowane do folderu gry, z kopią do przywrócenia).","fixPartsNone":"Ta poprawka nie ma plików do pobrania.","fixUnavailable":"Ta poprawka nie jest teraz dostępna dla tej gry.","fixNotInstalled":"Zainstaluj grę przed zastosowaniem plików tej poprawki.","fixIsApplied":"Ta poprawka jest już zastosowana.","fixApply":"Zastosuj poprawkę","fixRevert":"Przywróć poprawkę","fixStarting":"Rozpoczynanie poprawki.","fixApplying":"Stosowanie poprawki.","fixRunning":"Poprawka w toku.","fixManifestDownload":"Pobieranie manifestu poprawki.{pct}","fixManifestInstall":"Stosowanie manifestu (lua).","fixFilesDownload":"Pobieranie plików poprawki.{pct}","fixFilesApply":"Wypakowywanie plików poprawki do folderu gry.","fixDone":"Poprawka zastosowana pomyślnie!","fixFail":"Nie udało się zastosować poprawki.","fixCancelled":"Poprawka anulowana.","fixReverting":"Przywracanie poprawki.","fixReverted":"Poprawka przywrócona pomyślnie.","fixRevertFail":"Nie udało się przywrócić poprawki.","fixRyuuNote":"Używa Twojego klucza Ryuu's Manifest i wlicza się do dziennego limitu Ryuu, a nie lua.tools.","noAnswer":"BetterLuaTools nie odpowiedział. Sprawdź, czy aplikacja jest uruchomiona, i spróbuj ponownie.","dlcAdded":"Dodane DLC: {n}","dlcNotYet":"Źródło nie ma jeszcze tego DLC.","dlcFix":"Najpierw cofnij poprawkę, a potem zaktualizuj DLC.","dlcBusy":"Dla tej gry trwa inna operacja. Spróbuj ponownie za chwilę.","dlcFail":"Nie udało się zaktualizować DLC.","included":"Już zawarte w grze podstawowej","dlcInstall":"Zainstaluj DLC","dlcInstallN":"Zainstaluj DLC ({n})","dlcList":"DLC tej gry:","dlcIncluded":"Odblokowane","dlcOff":"Wyłączone","dlcMissing":"Brakuje","dlcCost":"To zużyje {n} z dzisiejszych pobrań.","dlcConfirm":"Zainstaluj","dlcAll":"Wszystkie DLC są już odblokowane.","dlcDownload":"Steam pobierze zawartość.","dlcNotInSource":"Źródło nie ma: {names}","dlcLogin":"Najpierw zaloguj się na swoje konto w aplikacji."},"ru":{"add":"Добавить через BetterLuaTools","remove":"Удалить через BetterLuaTools","restart":"Перезапустить Steam","addChecking":"Проверка доступности.","addStarting":"Запуск загрузки.","addDownloading":"Загрузка из {name}{pct}.","addPick":"Выберите источник загрузки:","addNoSource":"Для этой игры нет доступных источников загрузки.","addDone":"Игра добавлена через BetterLuaTools!\nПерезапустите Steam, чтобы открыть страницу игры и установить её.","addDoneHot":"Игра добавлена через BetterLuaTools!\nСтраница игры откроется в Big Picture, и вы сможете установить её.","openGamePage":"Открыть страницу игры","openPageFail":"Не удалось открыть страницу игры.","addFail":"Не удалось добавить игру.","addLost":"Не удалось получить ход добавления. Попробуйте снова.","restartAndOpen":"Перезапустить и открыть","restartOpenMsg":"Перезапустить Steam сейчас?\nBig Picture вернётся и откроет страницу этой игры для установки.","restartMsg":"Перезапустить Steam сейчас?\nBig Picture вернётся после перезапуска.","removeMsg":"Удалить эту игру через BetterLuaTools?\nОна исчезнет из библиотеки.","removedMsg":"Игра удалена через BetterLuaTools.","cancel":"Отмена","ok":"ОК","later":"Позже","hide":"Скрыть","restartBtn":"Перезапустить Steam","removeBtn":"Удалить","restartFail":"Не удалось перезапустить Steam.","removeFail":"Не удалось удалить игру.","uninstallMsg":"Удалить эту игру через BetterLuaTools и деинсталлировать её?\nЕё файлы будут стёрты с этого ПК, и она исчезнет из библиотеки.","uninstallBtn":"Убрать и удалить файлы","uninstalling":"Игра удаляется.","uninstalledMsg":"Игра деинсталлирована и убрана через BetterLuaTools.","uninstallFail":"Steam не удалил игру, поэтому ничего не было убрано. Закройте игру и попробуйте снова.","fix":"Исправить","fixAppliedSuffix":"применён","fixPickerTitle":"BetterLuaTools — Исправления","fixPick":"Выберите исправление для {name}:","fixNone":"Для этой игры нет доступных исправлений.","fixDetailsTitle":"BetterLuaTools — Исправление","fixPartsManifestFix":"Будут применены: манифест (lua) + файлы исправления (распакованы в папку игры).","fixPartsManifest":"Будет применён: манифест (lua), закрепляющий сборку.","fixPartsFix":"Будут применены: файлы исправления (распакованы в папку игры, с резервной копией для отката).","fixPartsNone":"У этого исправления нет файлов для загрузки.","fixUnavailable":"Это исправление сейчас недоступно для этой игры.","fixNotInstalled":"Установите игру перед применением файлов этого исправления.","fixIsApplied":"Это исправление уже применено.","fixApply":"Применить исправление","fixRevert":"Откатить исправление","fixStarting":"Запуск исправления.","fixApplying":"Применение исправления.","fixRunning":"Исправление выполняется.","fixManifestDownload":"Загрузка манифеста исправления.{pct}","fixManifestInstall":"Применение манифеста (lua).","fixFilesDownload":"Загрузка файлов исправления.{pct}","fixFilesApply":"Распаковка файлов исправления в папку игры.","fixDone":"Исправление успешно применено!","fixFail":"Не удалось применить исправление.","fixCancelled":"Исправление отменено.","fixReverting":"Откат исправления.","fixReverted":"Исправление успешно откачено.","fixRevertFail":"Не удалось откатить исправление.","fixRyuuNote":"Использует ваш ключ Ryuu's Manifest и учитывается в дневном лимите Ryuu, а не lua.tools.","noAnswer":"BetterLuaTools не отвечает. Убедитесь, что приложение запущено, и повторите попытку.","dlcAdded":"Добавлено DLC: {n}","dlcNotYet":"В источнике пока нет этого DLC.","dlcFix":"Сначала отмените исправление, затем обновите DLC.","dlcBusy":"Для этой игры уже выполняется операция. Повторите чуть позже.","dlcFail":"Не удалось обновить DLC.","included":"Уже входит в основную игру","dlcInstall":"Установить DLC","dlcInstallN":"Установить DLC ({n})","dlcList":"DLC этой игры:","dlcIncluded":"Разблокировано","dlcOff":"Отключено","dlcMissing":"Отсутствует","dlcCost":"Это израсходует загрузок за сегодня: {n}.","dlcConfirm":"Установить","dlcAll":"Все DLC уже разблокированы.","dlcDownload":"Steam загрузит содержимое.","dlcNotInSource":"В источнике нет: {names}","dlcLogin":"Сначала войдите в свой аккаунт в приложении."},"uk":{"add":"Додати через BetterLuaTools","remove":"Видалити через BetterLuaTools","restart":"Перезапустити Steam","addChecking":"Перевірка доступності.","addStarting":"Початок завантаження.","addDownloading":"Завантаження з {name}{pct}.","addPick":"Виберіть джерело завантаження:","addNoSource":"Для цієї гри немає доступних джерел завантаження.","addDone":"Гру додано через BetterLuaTools!\nПерезапустіть Steam, щоб відкрити сторінку гри та встановити її.","addDoneHot":"Гру додано через BetterLuaTools!\nСторінка гри відкриється у Big Picture, щоб ви могли встановити її.","openGamePage":"Відкрити сторінку гри","openPageFail":"Не вдалося відкрити сторінку гри.","addFail":"Не вдалося додати гру.","addLost":"Не вдалося прочитати прогрес. Спробуйте ще раз.","restartAndOpen":"Перезапустити й відкрити","restartOpenMsg":"Перезапустити Steam зараз?\nBig Picture повернеться й відкриє сторінку цієї гри для встановлення.","restartMsg":"Перезапустити Steam зараз?\nBig Picture повернеться після перезапуску.","removeMsg":"Видалити цю гру через BetterLuaTools?\nВона зникне з бібліотеки.","removedMsg":"Гру видалено через BetterLuaTools.","cancel":"Скасувати","ok":"OK","later":"Пізніше","hide":"Приховати","restartBtn":"Перезапустити Steam","removeBtn":"Видалити","restartFail":"Не вдалося перезапустити Steam.","removeFail":"Не вдалося видалити гру.","uninstallMsg":"Прибрати цю гру через BetterLuaTools і видалити її?\nЇї файли буде стерто з цього ПК, і вона зникне з бібліотеки.","uninstallBtn":"Прибрати й видалити","uninstalling":"Гра видаляється.","uninstalledMsg":"Гру видалено та прибрано через BetterLuaTools.","uninstallFail":"Steam не видалив гру, тому нічого не було прибрано. Закрийте гру та спробуйте ще раз.","fix":"Виправити","fixAppliedSuffix":"застосовано","fixPickerTitle":"BetterLuaTools — Виправлення","fixPick":"Виберіть виправлення для {name}:","fixNone":"Для цієї гри немає доступних виправлень.","fixDetailsTitle":"BetterLuaTools — Виправлення","fixPartsManifestFix":"Буде застосовано: маніфест (lua) + файли виправлення (розпаковані в папку гри).","fixPartsManifest":"Буде застосовано: маніфест (lua), що закріплює збірку.","fixPartsFix":"Буде застосовано: файли виправлення (розпаковані в папку гри, з резервною копією для відкату).","fixPartsNone":"Це виправлення не має файлів для завантаження.","fixUnavailable":"Це виправлення зараз недоступне для цієї гри.","fixNotInstalled":"Встановіть гру перед застосуванням файлів цього виправлення.","fixIsApplied":"Це виправлення вже застосовано.","fixApply":"Застосувати виправлення","fixRevert":"Відкотити виправлення","fixStarting":"Запуск виправлення.","fixApplying":"Застосування виправлення.","fixRunning":"Виправлення виконується.","fixManifestDownload":"Завантаження маніфесту виправлення.{pct}","fixManifestInstall":"Застосування маніфесту (lua).","fixFilesDownload":"Завантаження файлів виправлення.{pct}","fixFilesApply":"Розпакування файлів виправлення в папку гри.","fixDone":"Виправлення успішно застосовано!","fixFail":"Не вдалося застосувати виправлення.","fixCancelled":"Виправлення скасовано.","fixReverting":"Відкат виправлення.","fixReverted":"Виправлення успішно відкочено.","fixRevertFail":"Не вдалося відкотити виправлення.","fixRyuuNote":"Використовує ваш ключ Ryuu's Manifest і враховується в денному ліміті Ryuu, а не lua.tools.","noAnswer":"BetterLuaTools не відповів. Переконайтеся, що програму відкрито, і спробуйте ще раз.","dlcAdded":"Додано DLC: {n}","dlcNotYet":"У джерелі ще немає цього DLC.","dlcFix":"Спочатку скасуйте виправлення, потім оновіть DLC.","dlcBusy":"Для цієї гри вже виконується операція. Спробуйте трохи пізніше.","dlcFail":"Не вдалося оновити DLC.","included":"Уже входить до основної гри","dlcInstall":"Встановити DLC","dlcInstallN":"Встановити DLC ({n})","dlcList":"DLC цієї гри:","dlcIncluded":"Розблоковано","dlcOff":"Вимкнено","dlcMissing":"Відсутнє","dlcCost":"Це витратить сьогоднішніх завантажень: {n}.","dlcConfirm":"Встановити","dlcAll":"Усі DLC вже розблоковано.","dlcDownload":"Steam завантажить вміст.","dlcNotInSource":"У джерелі немає: {names}","dlcLogin":"Спочатку увійдіть у свій обліковий запис у застосунку."},"ja":{"add":"BetterLuaToolsで追加","remove":"BetterLuaToolsで削除","restart":"Steamを再起動","addChecking":"利用可能か確認中。","addStarting":"ダウンロードを開始しています。","addDownloading":"{name}からダウンロード中{pct}。","addPick":"ダウンロード元を選択:","addNoSource":"このゲームに利用可能なダウンロード元はありません。","addDone":"BetterLuaToolsでゲームを追加しました！\nSteamを再起動してゲームページを開き、インストールしてください。","addDoneHot":"BetterLuaToolsでゲームを追加しました！\nBig Pictureでゲームページが開くのでインストールできます。","openGamePage":"ゲームページを開く","openPageFail":"ゲームページを開けませんでした。","addFail":"ゲームを追加できませんでした。","addLost":"進行状況を取得できませんでした。もう一度お試しください。","restartAndOpen":"再起動して開く","restartOpenMsg":"今すぐSteamを再起動しますか？\nBig Pictureに戻り、このゲームのページを開いてインストールします。","restartMsg":"今すぐSteamを再起動しますか？\n再起動後にBig Pictureが戻ります。","removeMsg":"BetterLuaToolsでこのゲームを削除しますか？\nライブラリから消えます。","removedMsg":"BetterLuaToolsでゲームを削除しました。","cancel":"キャンセル","ok":"OK","later":"後で","hide":"非表示","restartBtn":"Steamを再起動","removeBtn":"削除","restartFail":"Steamを再起動できませんでした。","removeFail":"ゲームを削除できませんでした。","uninstallMsg":"このゲームを BetterLuaTools から削除し、アンインストールしますか？\nファイルはこの PC から消去され、ライブラリからもなくなります。","uninstallBtn":"削除してアンインストール","uninstalling":"ゲームをアンインストールしています。","uninstalledMsg":"ゲームをアンインストールし、BetterLuaTools から削除しました。","uninstallFail":"Steam がゲームをアンインストールしなかったため、何も削除されていません。ゲームを閉じてもう一度お試しください。","fix":"修正","fixAppliedSuffix":"適用済み","fixPickerTitle":"BetterLuaTools — 修正","fixPick":"{name}の修正を選択:","fixNone":"このゲームに利用可能な修正はありません。","fixDetailsTitle":"BetterLuaTools — 修正","fixPartsManifestFix":"適用内容: マニフェスト (lua) + 修正ファイル (ゲームフォルダに展開)。","fixPartsManifest":"適用内容: ビルドを固定するマニフェスト (lua)。","fixPartsFix":"適用内容: 修正ファイル (ゲームフォルダに展開、元に戻すためのバックアップ付き)。","fixPartsNone":"この修正にはダウンロードするファイルがありません。","fixUnavailable":"この修正は現在このゲームでは利用できません。","fixNotInstalled":"この修正のファイルを適用する前にゲームをインストールしてください。","fixIsApplied":"この修正はすでに適用されています。","fixApply":"修正を適用","fixRevert":"修正を元に戻す","fixStarting":"修正を開始しています。","fixApplying":"修正を適用しています。","fixRunning":"修正を実行中。","fixManifestDownload":"修正のマニフェストをダウンロード中{pct}。","fixManifestInstall":"マニフェスト (lua) を適用しています。","fixFilesDownload":"修正ファイルをダウンロード中{pct}。","fixFilesApply":"修正ファイルをゲームフォルダに展開しています。","fixDone":"修正を適用しました！","fixFail":"修正を適用できませんでした。","fixCancelled":"修正をキャンセルしました。","fixReverting":"修正を元に戻しています。","fixReverted":"修正を元に戻しました。","fixRevertFail":"修正を元に戻せませんでした。","fixRyuuNote":"Ryuu's Manifest のキーを使用します。lua.tools ではなく Ryuu の1日の上限に数えられます。","noAnswer":"BetterLuaTools から応答がありません。アプリが起動していることを確認して、もう一度お試しください。","dlcAdded":"追加されたDLC: {n}","dlcNotYet":"ソースにはまだこのDLCがありません。","dlcFix":"先に修正を元に戻してから、DLCを更新してください。","dlcBusy":"このゲームでは別の操作が実行中です。少し待ってからもう一度お試しください。","dlcFail":"DLCを更新できませんでした。","included":"本体ゲームに含まれています","dlcInstall":"DLCをインストール","dlcInstallN":"DLCをインストール ({n})","dlcList":"このゲームのDLC：","dlcIncluded":"解放済み","dlcOff":"オフ","dlcMissing":"未追加","dlcCost":"本日のダウンロードを{n}回使用します。","dlcConfirm":"インストール","dlcAll":"すべてのDLCはすでに解放されています。","dlcDownload":"コンテンツはSteamがダウンロードします。","dlcNotInSource":"ソースにないもの：{names}","dlcLogin":"先にアプリでアカウントにサインインしてください。"},"ko":{"add":"BetterLuaTools로 추가","remove":"BetterLuaTools로 제거","restart":"Steam 다시 시작","addChecking":"사용 가능 여부 확인 중.","addStarting":"다운로드 시작 중.","addDownloading":"{name}에서 다운로드 중{pct}.","addPick":"다운로드 소스 선택:","addNoSource":"이 게임에 사용 가능한 다운로드 소스가 없습니다.","addDone":"BetterLuaTools로 게임을 추가했습니다!\nSteam을 다시 시작하여 게임 페이지를 열고 설치하세요.","addDoneHot":"BetterLuaTools로 게임을 추가했습니다!\nBig Picture에서 게임 페이지가 열리면 설치할 수 있습니다.","openGamePage":"게임 페이지 열기","openPageFail":"게임 페이지를 열 수 없습니다.","addFail":"게임을 추가할 수 없습니다.","addLost":"추가 진행 상황을 읽을 수 없습니다. 다시 시도하세요.","restartAndOpen":"다시 시작 후 열기","restartOpenMsg":"지금 Steam을 다시 시작할까요?\nBig Picture로 돌아가 이 게임 페이지를 열어 설치합니다.","restartMsg":"지금 Steam을 다시 시작할까요?\n다시 시작 후 Big Picture로 돌아갑니다.","removeMsg":"BetterLuaTools로 이 게임을 제거할까요?\n라이브러리에서 사라집니다.","removedMsg":"BetterLuaTools로 게임을 제거했습니다.","cancel":"취소","ok":"확인","later":"나중에","hide":"숨기기","restartBtn":"Steam 다시 시작","removeBtn":"제거","restartFail":"Steam을 다시 시작할 수 없습니다.","removeFail":"게임을 제거할 수 없습니다.","uninstallMsg":"BetterLuaTools에서 이 게임을 제거하고 설치도 삭제할까요?\n이 PC에서 파일이 지워지고 라이브러리에서 사라집니다.","uninstallBtn":"제거 및 설치 삭제","uninstalling":"게임 설치를 삭제하는 중입니다.","uninstalledMsg":"게임 설치를 삭제하고 BetterLuaTools에서 제거했습니다.","uninstallFail":"Steam이 게임 설치를 삭제하지 않아 아무것도 제거되지 않았습니다. 게임을 닫고 다시 시도하세요.","fix":"수정","fixAppliedSuffix":"적용됨","fixPickerTitle":"BetterLuaTools — 수정","fixPick":"{name}의 수정 선택:","fixNone":"이 게임에 사용 가능한 수정이 없습니다.","fixDetailsTitle":"BetterLuaTools — 수정","fixPartsManifestFix":"적용 항목: 매니페스트(lua) + 수정 파일(게임 폴더에 압축 해제).","fixPartsManifest":"적용 항목: 빌드를 고정하는 매니페스트(lua).","fixPartsFix":"적용 항목: 수정 파일(게임 폴더에 압축 해제, 되돌리기용 백업 포함).","fixPartsNone":"이 수정에는 다운로드할 파일이 없습니다.","fixUnavailable":"이 수정은 현재 이 게임에서 사용할 수 없습니다.","fixNotInstalled":"이 수정의 파일을 적용하기 전에 게임을 설치하세요.","fixIsApplied":"이 수정은 이미 적용되었습니다.","fixApply":"수정 적용","fixRevert":"수정 되돌리기","fixStarting":"수정 시작 중.","fixApplying":"수정 적용 중.","fixRunning":"수정 진행 중.","fixManifestDownload":"수정 매니페스트 다운로드 중{pct}.","fixManifestInstall":"매니페스트(lua) 적용 중.","fixFilesDownload":"수정 파일 다운로드 중{pct}.","fixFilesApply":"수정 파일을 게임 폴더에 압축 해제 중.","fixDone":"수정이 적용되었습니다!","fixFail":"수정을 적용할 수 없습니다.","fixCancelled":"수정이 취소되었습니다.","fixReverting":"수정 되돌리는 중.","fixReverted":"수정을 되돌렸습니다.","fixRevertFail":"수정을 되돌릴 수 없습니다.","fixRyuuNote":"Ryuu's Manifest 키를 사용하며, lua.tools가 아닌 Ryuu의 일일 한도에 포함됩니다.","noAnswer":"BetterLuaTools가 응답하지 않았습니다. 앱이 실행 중인지 확인한 후 다시 시도하세요.","dlcAdded":"추가된 DLC: {n}","dlcNotYet":"소스에 아직 이 DLC가 없습니다.","dlcFix":"먼저 수정 사항을 되돌린 다음 DLC를 업데이트하세요.","dlcBusy":"이 게임에서 다른 작업이 진행 중입니다. 잠시 후 다시 시도하세요.","dlcFail":"DLC를 업데이트할 수 없습니다.","included":"본편에 이미 포함됨","dlcInstall":"DLC 설치","dlcInstallN":"DLC 설치 ({n})","dlcList":"이 게임의 DLC:","dlcIncluded":"해제됨","dlcOff":"꺼짐","dlcMissing":"없음","dlcCost":"오늘의 다운로드 {n}회를 사용합니다.","dlcConfirm":"설치","dlcAll":"모든 DLC가 이미 해제되었습니다.","dlcDownload":"Steam이 콘텐츠를 다운로드합니다.","dlcNotInSource":"소스에 없는 항목: {names}","dlcLogin":"먼저 앱에서 계정에 로그인하세요."},"zh-CN":{"add":"通过 BetterLuaTools 添加","remove":"通过 BetterLuaTools 移除","restart":"重启 Steam","addChecking":"正在检查可用性。","addStarting":"正在开始下载。","addDownloading":"正在从 {name} 下载{pct}。","addPick":"选择下载源：","addNoSource":"此游戏没有可用的下载源。","addDone":"已通过 BetterLuaTools 添加游戏！\n请重启 Steam 以打开游戏页面并安装。","addDoneHot":"已通过 BetterLuaTools 添加游戏！\n游戏页面将在 Big Picture 中打开，您可以安装。","openGamePage":"打开游戏页面","openPageFail":"无法打开游戏页面。","addFail":"无法添加游戏。","addLost":"无法读取添加进度。请重试。","restartAndOpen":"重启并打开","restartOpenMsg":"现在重启 Steam？\nBig Picture 将返回并打开此游戏的页面以便安装。","restartMsg":"现在重启 Steam？\n重启后将返回 Big Picture。","removeMsg":"通过 BetterLuaTools 移除此游戏？\n它将从库中消失。","removedMsg":"已通过 BetterLuaTools 移除游戏。","cancel":"取消","ok":"确定","later":"稍后","hide":"隐藏","restartBtn":"重启 Steam","removeBtn":"移除","restartFail":"无法重启 Steam。","removeFail":"无法移除游戏。","uninstallMsg":"通过 BetterLuaTools 移除此游戏并卸载吗？\n游戏文件将从此电脑删除，游戏也会离开你的库。","uninstallBtn":"移除并卸载","uninstalling":"正在卸载游戏。","uninstalledMsg":"游戏已卸载，并已通过 BetterLuaTools 移除。","uninstallFail":"Steam 未能卸载游戏，因此没有移除任何内容。请关闭游戏后重试。","fix":"修复","fixAppliedSuffix":"已应用","fixPickerTitle":"BetterLuaTools — 修复","fixPick":"选择 {name} 的修复：","fixNone":"此游戏没有可用的修复。","fixDetailsTitle":"BetterLuaTools — 修复","fixPartsManifestFix":"将应用：清单 (lua) + 修复文件（解压到游戏文件夹）。","fixPartsManifest":"将应用：固定版本的清单 (lua)。","fixPartsFix":"将应用：修复文件（解压到游戏文件夹，带备份以便还原）。","fixPartsNone":"此修复没有可下载的文件。","fixUnavailable":"此修复目前不适用于此游戏。","fixNotInstalled":"请先安装游戏再应用此修复的文件。","fixIsApplied":"此修复已应用。","fixApply":"应用修复","fixRevert":"还原修复","fixStarting":"正在开始修复。","fixApplying":"正在应用修复。","fixRunning":"修复进行中。","fixManifestDownload":"正在下载修复清单{pct}。","fixManifestInstall":"正在应用清单 (lua)。","fixFilesDownload":"正在下载修复文件{pct}。","fixFilesApply":"正在将修复文件解压到游戏文件夹。","fixDone":"修复应用成功！","fixFail":"无法应用修复。","fixCancelled":"修复已取消。","fixReverting":"正在还原修复。","fixReverted":"修复已还原。","fixRevertFail":"无法还原修复。","fixRyuuNote":"使用你的 Ryuu's Manifest 密钥，计入 Ryuu 的每日限额，不计入 lua.tools 的限额。","noAnswer":"BetterLuaTools 没有响应。请确认应用已打开，然后重试。","dlcAdded":"已添加 DLC：{n}","dlcNotYet":"下载源中还没有这个 DLC。","dlcFix":"请先还原修复，然后再更新 DLC。","dlcBusy":"此游戏有另一项操作正在进行，请稍后再试。","dlcFail":"无法更新 DLC。","included":"已包含在本体游戏中","dlcInstall":"安装 DLC","dlcInstallN":"安装 DLC（{n}）","dlcList":"本游戏的 DLC：","dlcIncluded":"已解锁","dlcOff":"已关闭","dlcMissing":"缺少","dlcCost":"将使用今天的 {n} 次下载。","dlcConfirm":"安装","dlcAll":"所有 DLC 均已解锁。","dlcDownload":"Steam 将下载内容。","dlcNotInSource":"来源中没有：{names}","dlcLogin":"请先在应用中登录你的账户。"},"zh-TW":{"add":"透過 BetterLuaTools 新增","remove":"透過 BetterLuaTools 移除","restart":"重新啟動 Steam","addChecking":"正在檢查可用性。","addStarting":"正在開始下載。","addDownloading":"正在從 {name} 下載{pct}。","addPick":"選擇下載來源：","addNoSource":"此遊戲沒有可用的下載來源。","addDone":"已透過 BetterLuaTools 新增遊戲！\n請重新啟動 Steam 以開啟遊戲頁面並安裝。","addDoneHot":"已透過 BetterLuaTools 新增遊戲！\n遊戲頁面會在 Big Picture 開啟，讓您安裝。","openGamePage":"開啟遊戲頁面","openPageFail":"無法開啟遊戲頁面。","addFail":"無法新增遊戲。","addLost":"無法讀取新增進度。請再試一次。","restartAndOpen":"重新啟動並開啟","restartOpenMsg":"立即重新啟動 Steam？\nBig Picture 會返回並開啟此遊戲的頁面以供安裝。","restartMsg":"立即重新啟動 Steam？\n重新啟動後會返回 Big Picture。","removeMsg":"透過 BetterLuaTools 移除此遊戲？\n它會從媒體庫中消失。","removedMsg":"已透過 BetterLuaTools 移除遊戲。","cancel":"取消","ok":"確定","later":"稍後","hide":"隱藏","restartBtn":"重新啟動 Steam","removeBtn":"移除","restartFail":"無法重新啟動 Steam。","removeFail":"無法移除遊戲。","uninstallMsg":"透過 BetterLuaTools 移除此遊戲並解除安裝嗎？\n遊戲檔案將從此電腦刪除，遊戲也會離開你的收藏庫。","uninstallBtn":"移除並解除安裝","uninstalling":"正在解除安裝遊戲。","uninstalledMsg":"遊戲已解除安裝，並已透過 BetterLuaTools 移除。","uninstallFail":"Steam 未能解除安裝遊戲，因此沒有移除任何內容。請關閉遊戲後再試一次。","fix":"修復","fixAppliedSuffix":"已套用","fixPickerTitle":"BetterLuaTools — 修復","fixPick":"選擇 {name} 的修復：","fixNone":"此遊戲沒有可用的修復。","fixDetailsTitle":"BetterLuaTools — 修復","fixPartsManifestFix":"將套用：清單 (lua) + 修復檔案（解壓縮到遊戲資料夾）。","fixPartsManifest":"將套用：固定版本的清單 (lua)。","fixPartsFix":"將套用：修復檔案（解壓縮到遊戲資料夾，含備份以便還原）。","fixPartsNone":"此修復沒有可下載的檔案。","fixUnavailable":"此修復目前不適用於此遊戲。","fixNotInstalled":"請先安裝遊戲再套用此修復的檔案。","fixIsApplied":"此修復已套用。","fixApply":"套用修復","fixRevert":"還原修復","fixStarting":"正在開始修復。","fixApplying":"正在套用修復。","fixRunning":"修復進行中。","fixManifestDownload":"正在下載修復清單{pct}。","fixManifestInstall":"正在套用清單 (lua)。","fixFilesDownload":"正在下載修復檔案{pct}。","fixFilesApply":"正在將修復檔案解壓縮到遊戲資料夾。","fixDone":"修復套用成功！","fixFail":"無法套用修復。","fixCancelled":"修復已取消。","fixReverting":"正在還原修復。","fixReverted":"修復已還原。","fixRevertFail":"無法還原修復。","fixRyuuNote":"使用你的 Ryuu's Manifest 金鑰，計入 Ryuu 的每日限額，不計入 lua.tools 的限額。","noAnswer":"BetterLuaTools 沒有回應。請確認應用程式已開啟，然後再試一次。","dlcAdded":"已新增 DLC：{n}","dlcNotYet":"下載來源中還沒有這個 DLC。","dlcFix":"請先還原修正，然後再更新 DLC。","dlcBusy":"此遊戲有另一項作業正在進行，請稍後再試。","dlcFail":"無法更新 DLC。","included":"已包含在本體遊戲中","dlcInstall":"安裝 DLC","dlcInstallN":"安裝 DLC（{n}）","dlcList":"本遊戲的 DLC：","dlcIncluded":"已解鎖","dlcOff":"已關閉","dlcMissing":"缺少","dlcCost":"將使用今天的 {n} 次下載。","dlcConfirm":"安裝","dlcAll":"所有 DLC 均已解鎖。","dlcDownload":"Steam 將下載內容。","dlcNotInSource":"來源中沒有：{names}","dlcLogin":"請先在應用程式中登入你的帳戶。"},"tr":{"add":"BetterLuaTools ile Ekle","remove":"BetterLuaTools ile Kaldır","restart":"Steam'i Yeniden Başlat","addChecking":"Kullanılabilirlik kontrol ediliyor.","addStarting":"İndirme başlatılıyor.","addDownloading":"{name} kaynağından indiriliyor{pct}.","addPick":"İndirme kaynağını seçin:","addNoSource":"Bu oyun için kullanılabilir indirme kaynağı yok.","addDone":"Oyun BetterLuaTools ile eklendi!\nOyun sayfasını açıp yüklemek için Steam'i yeniden başlatın.","addDoneHot":"Oyun BetterLuaTools ile eklendi!\nOyun sayfası Big Picture'da açılır, böylece yükleyebilirsiniz.","openGamePage":"Oyun sayfasını aç","openPageFail":"Oyun sayfası açılamadı.","addFail":"Oyun eklenemedi.","addLost":"Ekleme ilerlemesi okunamadı. Tekrar deneyin.","restartAndOpen":"Yeniden başlat ve aç","restartOpenMsg":"Steam şimdi yeniden başlatılsın mı?\nBig Picture geri döner ve yüklemek için bu oyunun sayfasını açar.","restartMsg":"Steam şimdi yeniden başlatılsın mı?\nYeniden başlatmadan sonra Big Picture geri döner.","removeMsg":"Bu oyun BetterLuaTools ile kaldırılsın mı?\nKütüphanenizden çıkar.","removedMsg":"Oyun BetterLuaTools ile kaldırıldı.","cancel":"İptal","ok":"Tamam","later":"Sonra","hide":"Gizle","restartBtn":"Steam'i Yeniden Başlat","removeBtn":"Kaldır","restartFail":"Steam yeniden başlatılamadı.","removeFail":"Oyun kaldırılamadı.","uninstallMsg":"Bu oyun BetterLuaTools ile kaldırılsın ve bilgisayardan silinsin mi?\nDosyaları bu bilgisayardan silinir ve oyun kitaplığından çıkar.","uninstallBtn":"Kaldır ve sil","uninstalling":"Oyun siliniyor.","uninstalledMsg":"Oyun silindi ve BetterLuaTools ile kaldırıldı.","uninstallFail":"Steam oyunu silemedi, bu yüzden hiçbir şey kaldırılmadı. Oyunu kapatıp yeniden dene.","fix":"Düzelt","fixAppliedSuffix":"uygulandı","fixPickerTitle":"BetterLuaTools — Düzeltmeler","fixPick":"{name} için düzeltmeyi seçin:","fixNone":"Bu oyun için kullanılabilir düzeltme yok.","fixDetailsTitle":"BetterLuaTools — Düzeltme","fixPartsManifestFix":"Uygulanacaklar: manifest (lua) + düzeltme dosyaları (oyun klasörüne çıkarılır).","fixPartsManifest":"Uygulanacak: derlemeyi sabitleyen manifest (lua).","fixPartsFix":"Uygulanacaklar: düzeltme dosyaları (oyun klasörüne çıkarılır, geri almak için yedeklenir).","fixPartsNone":"Bu düzeltmenin indirilecek dosyası yok.","fixUnavailable":"Bu düzeltme şu anda bu oyun için kullanılamıyor.","fixNotInstalled":"Bu düzeltmenin dosyalarını uygulamadan önce oyunu yükleyin.","fixIsApplied":"Bu düzeltme zaten uygulanmış.","fixApply":"Düzeltmeyi uygula","fixRevert":"Düzeltmeyi geri al","fixStarting":"Düzeltme başlatılıyor.","fixApplying":"Düzeltme uygulanıyor.","fixRunning":"Düzeltme sürüyor.","fixManifestDownload":"Düzeltme manifesti indiriliyor.{pct}","fixManifestInstall":"Manifest (lua) uygulanıyor.","fixFilesDownload":"Düzeltme dosyaları indiriliyor.{pct}","fixFilesApply":"Düzeltme dosyaları oyun klasörüne çıkarılıyor.","fixDone":"Düzeltme başarıyla uygulandı!","fixFail":"Düzeltme uygulanamadı.","fixCancelled":"Düzeltme iptal edildi.","fixReverting":"Düzeltme geri alınıyor.","fixReverted":"Düzeltme başarıyla geri alındı.","fixRevertFail":"Düzeltme geri alınamadı.","fixRyuuNote":"Ryuu's Manifest anahtarını kullanır ve lua.tools'un değil, Ryuu'nun günlük limitine sayılır.","noAnswer":"BetterLuaTools yanıt vermedi. Uygulamanın açık olduğunu kontrol edip tekrar deneyin.","dlcAdded":"Eklenen DLC: {n}","dlcNotYet":"Kaynakta bu DLC henüz yok.","dlcFix":"Önce düzeltmeyi geri alın, sonra DLC'leri güncelleyin.","dlcBusy":"Bu oyun için başka bir işlem sürüyor. Biraz sonra tekrar deneyin.","dlcFail":"DLC'ler güncellenemedi.","included":"Ana oyuna zaten dahil","dlcInstall":"DLC yükle","dlcInstallN":"DLC yükle ({n})","dlcList":"Bu oyunun DLC'leri:","dlcIncluded":"Açık","dlcOff":"Kapalı","dlcMissing":"Eksik","dlcCost":"Bu, bugünkü indirmelerden {n} tanesini kullanır.","dlcConfirm":"Yükle","dlcAll":"Tüm DLC'ler zaten açık.","dlcDownload":"İçeriği Steam indirecek.","dlcNotInSource":"Kaynakta yok: {names}","dlcLogin":"Önce uygulamada hesabınıza giriş yapın."},"ar":{"add":"إضافة عبر BetterLuaTools","remove":"إزالة عبر BetterLuaTools","restart":"إعادة تشغيل Steam","addChecking":"جارٍ التحقق من التوفر.","addStarting":"جارٍ بدء التنزيل.","addDownloading":"جارٍ التنزيل من {name}{pct}.","addPick":"اختر مصدر التنزيل:","addNoSource":"لا يوجد مصدر تنزيل متاح لهذه اللعبة.","addDone":"تمت إضافة اللعبة عبر BetterLuaTools!\nأعد تشغيل Steam لفتح صفحة اللعبة وتثبيتها.","addDoneHot":"تمت إضافة اللعبة عبر BetterLuaTools!\nستُفتح صفحة اللعبة في Big Picture لتتمكن من تثبيتها.","openGamePage":"فتح صفحة اللعبة","openPageFail":"تعذّر فتح صفحة اللعبة.","addFail":"تعذّر إضافة اللعبة.","addLost":"تعذّر قراءة تقدم الإضافة. حاول مرة أخرى.","restartAndOpen":"إعادة التشغيل والفتح","restartOpenMsg":"إعادة تشغيل Steam الآن؟\nسيعود Big Picture ويفتح صفحة هذه اللعبة للتثبيت.","restartMsg":"إعادة تشغيل Steam الآن؟\nسيعود Big Picture بعد إعادة التشغيل.","removeMsg":"إزالة هذه اللعبة عبر BetterLuaTools؟\nستختفي من مكتبتك.","removedMsg":"تمت إزالة اللعبة عبر BetterLuaTools.","cancel":"إلغاء","ok":"حسناً","later":"لاحقاً","hide":"إخفاء","restartBtn":"إعادة تشغيل Steam","removeBtn":"إزالة","restartFail":"تعذّر إعادة تشغيل Steam.","removeFail":"تعذّر إزالة اللعبة.","uninstallMsg":"هل تريد إزالة هذه اللعبة عبر BetterLuaTools وإلغاء تثبيتها؟\nستُحذف ملفاتها من هذا الكمبيوتر وستغادر مكتبتك.","uninstallBtn":"إزالة وإلغاء التثبيت","uninstalling":"جارٍ إلغاء تثبيت اللعبة.","uninstalledMsg":"أُلغي تثبيت اللعبة وأُزيلت عبر BetterLuaTools.","uninstallFail":"لم يُلغِ Steam تثبيت اللعبة، لذلك لم يُزَل أي شيء. أغلق اللعبة وحاول مجددًا.","fix":"إصلاح","fixAppliedSuffix":"مُطبّق","fixPickerTitle":"BetterLuaTools — الإصلاحات","fixPick":"اختر الإصلاح لـ {name}:","fixNone":"لا توجد إصلاحات متاحة لهذه اللعبة.","fixDetailsTitle":"BetterLuaTools — إصلاح","fixPartsManifestFix":"سيُطبّق: البيان (lua) + ملفات الإصلاح (تُستخرج إلى مجلد اللعبة).","fixPartsManifest":"سيُطبّق: البيان (lua) الذي يثبّت البناء.","fixPartsFix":"سيُطبّق: ملفات الإصلاح (تُستخرج إلى مجلد اللعبة، مع نسخة احتياطية للتراجع).","fixPartsNone":"لا يحتوي هذا الإصلاح على ملفات للتنزيل.","fixUnavailable":"هذا الإصلاح غير متاح لهذه اللعبة الآن.","fixNotInstalled":"ثبّت اللعبة قبل تطبيق ملفات هذا الإصلاح.","fixIsApplied":"هذا الإصلاح مُطبّق بالفعل.","fixApply":"تطبيق الإصلاح","fixRevert":"التراجع عن الإصلاح","fixStarting":"جارٍ بدء الإصلاح.","fixApplying":"جارٍ تطبيق الإصلاح.","fixRunning":"الإصلاح قيد التنفيذ.","fixManifestDownload":"جارٍ تنزيل بيان الإصلاح.{pct}","fixManifestInstall":"جارٍ تطبيق البيان (lua).","fixFilesDownload":"جارٍ تنزيل ملفات الإصلاح.{pct}","fixFilesApply":"جارٍ استخراج ملفات الإصلاح إلى مجلد اللعبة.","fixDone":"تم تطبيق الإصلاح بنجاح!","fixFail":"تعذّر تطبيق الإصلاح.","fixCancelled":"تم إلغاء الإصلاح.","fixReverting":"جارٍ التراجع عن الإصلاح.","fixReverted":"تم التراجع عن الإصلاح بنجاح.","fixRevertFail":"تعذّر التراجع عن الإصلاح.","fixRyuuNote":"يستخدم مفتاح Ryuu's Manifest الخاص بك ويُحتسب ضمن الحد اليومي لـ Ryuu وليس lua.tools.","noAnswer":"لم يستجب BetterLuaTools. تأكد من أن التطبيق مفتوح ثم حاول مرة أخرى.","dlcAdded":"المحتوى الإضافي المضاف: {n}","dlcNotYet":"المصدر لا يحتوي على هذا المحتوى الإضافي بعد.","dlcFix":"ألغِ الإصلاح أولاً ثم حدّث المحتوى الإضافي.","dlcBusy":"هناك عملية أخرى جارية لهذه اللعبة. حاول مرة أخرى بعد قليل.","dlcFail":"تعذر تحديث المحتوى الإضافي.","included":"مضمَّنة بالفعل في اللعبة الأساسية","dlcInstall":"تثبيت المحتوى الإضافي","dlcInstallN":"تثبيت المحتوى الإضافي ({n})","dlcList":"المحتوى الإضافي لهذه اللعبة:","dlcIncluded":"مفتوح","dlcOff":"متوقف","dlcMissing":"مفقود","dlcCost":"سيستهلك هذا {n} من تنزيلات اليوم.","dlcConfirm":"تثبيت","dlcAll":"كل المحتوى الإضافي مفتوح بالفعل.","dlcDownload":"سيقوم Steam بتنزيل المحتوى.","dlcNotInSource":"غير متوفر في المصدر: {names}","dlcLogin":"سجّل الدخول إلى حسابك في التطبيق أولاً."},"bg":{"add":"Добавяне чрез BetterLuaTools","remove":"Премахване чрез BetterLuaTools","restart":"Рестартиране на Steam","addChecking":"Проверка на наличността.","addStarting":"Стартиране на изтеглянето.","addDownloading":"Изтегляне от {name}{pct}.","addPick":"Изберете източник за изтегляне:","addNoSource":"Няма наличен източник за изтегляне за тази игра.","addDone":"Играта е добавена чрез BetterLuaTools!\nРестартирайте Steam, за да отворите страницата на играта и да я инсталирате.","addDoneHot":"Играта е добавена чрез BetterLuaTools!\nСтраницата на играта се отваря в Big Picture, за да я инсталирате.","openGamePage":"Отваряне на страницата на играта","openPageFail":"Страницата на играта не можа да бъде отворена.","addFail":"Играта не можа да бъде добавена.","addLost":"Напредъкът не можа да бъде прочетен. Опитайте отново.","restartAndOpen":"Рестартиране и отваряне","restartOpenMsg":"Да рестартирам ли Steam сега?\nBig Picture се връща и отваря страницата на тази игра за инсталиране.","restartMsg":"Да рестартирам ли Steam сега?\nBig Picture се връща след рестартирането.","removeMsg":"Да премахна ли тази игра чрез BetterLuaTools?\nТя изчезва от библиотеката ви.","removedMsg":"Играта е премахната чрез BetterLuaTools.","cancel":"Отказ","ok":"OK","later":"По-късно","hide":"Скриване","restartBtn":"Рестартиране на Steam","removeBtn":"Премахване","restartFail":"Steam не можа да бъде рестартиран.","removeFail":"Играта не можа да бъде премахната.","uninstallMsg":"Да се премахне ли тази игра чрез BetterLuaTools и да се деинсталира?\nФайловете ѝ се изтриват от този компютър и тя излиза от библиотеката.","uninstallBtn":"Премахване и деинсталиране","uninstalling":"Играта се деинсталира.","uninstalledMsg":"Играта е деинсталирана и премахната чрез BetterLuaTools.","uninstallFail":"Steam не деинсталира играта, затова нищо не беше премахнато. Затворете играта и опитайте отново.","fix":"Поправяне","fixAppliedSuffix":"приложено","fixPickerTitle":"BetterLuaTools — Поправки","fixPick":"Изберете поправка за {name}:","fixNone":"Няма налични поправки за тази игра.","fixDetailsTitle":"BetterLuaTools — Поправка","fixPartsManifestFix":"Ще бъдат приложени: манифест (lua) + файлове на поправката (разопаковани в папката на играта).","fixPartsManifest":"Ще бъде приложен: манифест (lua), фиксиращ компилацията.","fixPartsFix":"Ще бъдат приложени: файлове на поправката (разопаковани в папката на играта, с резервно копие за връщане).","fixPartsNone":"Тази поправка няма файлове за изтегляне.","fixUnavailable":"Тази поправка не е налична за играта в момента.","fixNotInstalled":"Инсталирайте играта, преди да приложите файловете на тази поправка.","fixIsApplied":"Тази поправка вече е приложена.","fixApply":"Прилагане на поправката","fixRevert":"Връщане на поправката","fixStarting":"Стартиране на поправката.","fixApplying":"Прилагане на поправката.","fixRunning":"Поправката се изпълнява.","fixManifestDownload":"Изтегляне на манифеста на поправката.{pct}","fixManifestInstall":"Прилагане на манифеста (lua).","fixFilesDownload":"Изтегляне на файловете на поправката.{pct}","fixFilesApply":"Разопаковане на файловете на поправката в папката на играта.","fixDone":"Поправката е приложена успешно!","fixFail":"Поправката не можа да бъде приложена.","fixCancelled":"Поправката е отменена.","fixReverting":"Връщане на поправката.","fixReverted":"Поправката е върната успешно.","fixRevertFail":"Поправката не можа да бъде върната.","fixRyuuNote":"Използва вашия ключ за Ryuu's Manifest и се брои към дневния лимит на Ryuu, а не на lua.tools.","noAnswer":"BetterLuaTools не отговори. Проверете дали приложението е отворено и опитайте отново.","dlcAdded":"Добавени DLC: {n}","dlcNotYet":"Източникът все още няма това DLC.","dlcFix":"Първо върнете поправката, след това обновете DLC.","dlcBusy":"За тази игра тече друга операция. Опитайте отново след малко.","dlcFail":"DLC не можа да бъде обновено.","included":"Вече е включено в основната игра","dlcInstall":"Инсталиране на DLC","dlcInstallN":"Инсталиране на DLC ({n})","dlcList":"DLC на тази игра:","dlcIncluded":"Отключено","dlcOff":"Изключено","dlcMissing":"Липсва","dlcCost":"Това използва {n} от днешните изтегляния.","dlcConfirm":"Инсталиране","dlcAll":"Всички DLC вече са отключени.","dlcDownload":"Steam ще изтегли съдържанието.","dlcNotInSource":"Източникът няма: {names}","dlcLogin":"Първо влезте в профила си в приложението."},"cs":{"add":"Přidat přes BetterLuaTools","remove":"Odebrat přes BetterLuaTools","restart":"Restartovat Steam","addChecking":"Kontrola dostupnosti.","addStarting":"Spouštění stahování.","addDownloading":"Stahování z {name}{pct}.","addPick":"Vyberte zdroj stahování:","addNoSource":"Pro tuto hru není dostupný žádný zdroj stahování.","addDone":"Hra přidána přes BetterLuaTools!\nRestartujte Steam, aby se otevřela stránka hry a mohli jste ji nainstalovat.","addDoneHot":"Hra přidána přes BetterLuaTools!\nStránka hry se otevře v Big Picture, abyste ji mohli nainstalovat.","openGamePage":"Otevřít stránku hry","openPageFail":"Stránku hry se nepodařilo otevřít.","addFail":"Hru se nepodařilo přidat.","addLost":"Průběh přidání se nepodařilo načíst. Zkuste to znovu.","restartAndOpen":"Restartovat a otevřít","restartOpenMsg":"Restartovat Steam nyní?\nBig Picture se vrátí a otevře stránku této hry k instalaci.","restartMsg":"Restartovat Steam nyní?\nBig Picture se vrátí po restartu.","removeMsg":"Odebrat tuto hru přes BetterLuaTools?\nZmizí z vaší knihovny.","removedMsg":"Hra odebrána přes BetterLuaTools.","cancel":"Zrušit","ok":"OK","later":"Později","hide":"Skrýt","restartBtn":"Restartovat Steam","removeBtn":"Odebrat","restartFail":"Steam se nepodařilo restartovat.","removeFail":"Hru se nepodařilo odebrat.","uninstallMsg":"Odebrat tuto hru přes BetterLuaTools a odinstalovat ji?\nJejí soubory se z tohoto počítače smažou a hra zmizí z knihovny.","uninstallBtn":"Odebrat a odinstalovat","uninstalling":"Hra se odinstalovává.","uninstalledMsg":"Hra byla odinstalována a odebrána přes BetterLuaTools.","uninstallFail":"Steam hru neodinstaloval, takže nebylo nic odebráno. Zavřete hru a zkuste to znovu.","fix":"Opravit","fixAppliedSuffix":"aplikováno","fixPickerTitle":"BetterLuaTools — Opravy","fixPick":"Vyberte opravu pro {name}:","fixNone":"Pro tuto hru nejsou dostupné žádné opravy.","fixDetailsTitle":"BetterLuaTools — Oprava","fixPartsManifestFix":"Bude aplikováno: manifest (lua) + soubory opravy (extrahované do složky hry).","fixPartsManifest":"Bude aplikováno: manifest (lua) fixující sestavení.","fixPartsFix":"Bude aplikováno: soubory opravy (extrahované do složky hry, se zálohou pro vrácení).","fixPartsNone":"Tato oprava nemá žádné soubory ke stažení.","fixUnavailable":"Tato oprava není pro tuto hru momentálně dostupná.","fixNotInstalled":"Před aplikací souborů této opravy nainstalujte hru.","fixIsApplied":"Tato oprava je již aplikována.","fixApply":"Aplikovat opravu","fixRevert":"Vrátit opravu","fixStarting":"Spouštění opravy.","fixApplying":"Aplikování opravy.","fixRunning":"Oprava probíhá.","fixManifestDownload":"Stahování manifestu opravy.{pct}","fixManifestInstall":"Aplikování manifestu (lua).","fixFilesDownload":"Stahování souborů opravy.{pct}","fixFilesApply":"Extrahování souborů opravy do složky hry.","fixDone":"Oprava úspěšně aplikována!","fixFail":"Opravu se nepodařilo aplikovat.","fixCancelled":"Oprava zrušena.","fixReverting":"Vracení opravy.","fixReverted":"Oprava úspěšně vrácena.","fixRevertFail":"Opravu se nepodařilo vrátit.","fixRyuuNote":"Používá váš klíč Ryuu's Manifest a počítá se do denního limitu Ryuu, ne lua.tools.","noAnswer":"BetterLuaTools neodpověděl. Zkontrolujte, zda je aplikace spuštěná, a zkuste to znovu.","dlcAdded":"Přidaná DLC: {n}","dlcNotYet":"Zdroj toto DLC zatím nemá.","dlcFix":"Nejprve vraťte opravu a potom aktualizujte DLC.","dlcBusy":"Pro tuto hru právě probíhá jiná operace. Zkuste to za chvíli.","dlcFail":"DLC se nepodařilo aktualizovat.","included":"Již součástí základní hry","dlcInstall":"Nainstalovat DLC","dlcInstallN":"Nainstalovat DLC ({n})","dlcList":"DLC této hry:","dlcIncluded":"Odemčeno","dlcOff":"Vypnuto","dlcMissing":"Chybí","dlcCost":"Spotřebuje to {n} z dnešních stažení.","dlcConfirm":"Nainstalovat","dlcAll":"Všechna DLC jsou už odemčená.","dlcDownload":"Obsah stáhne Steam.","dlcNotInSource":"Zdroj nemá: {names}","dlcLogin":"Nejdřív se v aplikaci přihlaste ke svému účtu."},"da":{"add":"Tilføj via BetterLuaTools","remove":"Fjern via BetterLuaTools","restart":"Genstart Steam","addChecking":"Tjekker tilgængelighed.","addStarting":"Starter download.","addDownloading":"Downloader fra {name}{pct}.","addPick":"Vælg downloadkilde:","addNoSource":"Ingen downloadkilde tilgængelig for dette spil.","addDone":"Spil tilføjet via BetterLuaTools!\nGenstart Steam for at åbne spilsiden og installere.","addDoneHot":"Spil tilføjet via BetterLuaTools!\nSpilsiden åbnes i Big Picture, så du kan installere.","openGamePage":"Åbn spilsiden","openPageFail":"Kunne ikke åbne spilsiden.","addFail":"Kunne ikke tilføje spillet.","addLost":"Kunne ikke læse tilføjelsesforløbet. Prøv igen.","restartAndOpen":"Genstart og åbn","restartOpenMsg":"Genstart Steam nu?\nBig Picture vender tilbage og åbner denne spils side for at installere.","restartMsg":"Genstart Steam nu?\nBig Picture vender tilbage efter genstarten.","removeMsg":"Fjern dette spil via BetterLuaTools?\nDet forsvinder fra dit bibliotek.","removedMsg":"Spil fjernet via BetterLuaTools.","cancel":"Annuller","ok":"OK","later":"Senere","hide":"Skjul","restartBtn":"Genstart Steam","removeBtn":"Fjern","restartFail":"Kunne ikke genstarte Steam.","removeFail":"Kunne ikke fjerne spillet.","uninstallMsg":"Fjern dette spil via BetterLuaTools og afinstaller det?\nFilerne slettes fra denne pc, og spillet forsvinder fra dit bibliotek.","uninstallBtn":"Fjern og afinstaller","uninstalling":"Spillet afinstalleres.","uninstalledMsg":"Spillet er afinstalleret og fjernet via BetterLuaTools.","uninstallFail":"Steam afinstallerede ikke spillet, så intet blev fjernet. Luk spillet, og prøv igen.","fix":"Ret","fixAppliedSuffix":"anvendt","fixPickerTitle":"BetterLuaTools — Rettelser","fixPick":"Vælg rettelsen til {name}:","fixNone":"Ingen rettelser tilgængelige for dette spil.","fixDetailsTitle":"BetterLuaTools — Rettelse","fixPartsManifestFix":"Anvendes: manifest (lua) + rettelsesfiler (udpakket i spilmappen).","fixPartsManifest":"Anvendes: manifest (lua) der låser builden.","fixPartsFix":"Anvendes: rettelsesfiler (udpakket i spilmappen, med backup til at fortryde).","fixPartsNone":"Denne rettelse har ingen filer at downloade.","fixUnavailable":"Denne rettelse er ikke tilgængelig for dette spil lige nu.","fixNotInstalled":"Installer spillet, før du anvender denne rettelses filer.","fixIsApplied":"Denne rettelse er allerede anvendt.","fixApply":"Anvend rettelse","fixRevert":"Fortryd rettelse","fixStarting":"Starter rettelse.","fixApplying":"Anvender rettelse.","fixRunning":"Rettelse i gang.","fixManifestDownload":"Downloader rettelsens manifest.{pct}","fixManifestInstall":"Anvender manifestet (lua).","fixFilesDownload":"Downloader rettelsesfiler.{pct}","fixFilesApply":"Udpakker rettelsesfiler i spilmappen.","fixDone":"Rettelse anvendt!","fixFail":"Kunne ikke anvende rettelsen.","fixCancelled":"Rettelse annulleret.","fixReverting":"Fortryder rettelsen.","fixReverted":"Rettelse fortrydt!","fixRevertFail":"Kunne ikke fortryde rettelsen.","fixRyuuNote":"Bruger din Ryuu's Manifest-nøgle og tæller med i Ryuus daglige grænse, ikke lua.tools'.","noAnswer":"BetterLuaTools svarede ikke. Tjek, at appen er åben, og prøv igen.","dlcAdded":"DLC tilføjet: {n}","dlcNotYet":"Kilden har ikke denne DLC endnu.","dlcFix":"Fortryd rettelsen først, og opdater derefter DLC.","dlcBusy":"En anden handling kører for dette spil. Prøv igen om lidt.","dlcFail":"DLC kunne ikke opdateres.","included":"Allerede inkluderet i grundspillet","dlcInstall":"Installer DLC","dlcInstallN":"Installer DLC ({n})","dlcList":"DLC til dette spil:","dlcIncluded":"Låst op","dlcOff":"Slået fra","dlcMissing":"Mangler","dlcCost":"Dette bruger {n} af dagens downloads.","dlcConfirm":"Installer","dlcAll":"Al DLC er allerede låst op.","dlcDownload":"Steam henter indholdet.","dlcNotInSource":"Kilden har ikke: {names}","dlcLogin":"Log først ind på din konto i appen."},"el":{"add":"Προσθήκη μέσω BetterLuaTools","remove":"Αφαίρεση μέσω BetterLuaTools","restart":"Επανεκκίνηση Steam","addChecking":"Έλεγχος διαθεσιμότητας.","addStarting":"Έναρξη λήψης.","addDownloading":"Λήψη από {name}{pct}.","addPick":"Επιλέξτε πηγή λήψης:","addNoSource":"Δεν υπάρχει διαθέσιμη πηγή λήψης για αυτό το παιχνίδι.","addDone":"Το παιχνίδι προστέθηκε μέσω BetterLuaTools!\nΕπανεκκινήστε το Steam για να ανοίξει η σελίδα του παιχνιδιού και να εγκατασταθεί.","addDoneHot":"Το παιχνίδι προστέθηκε μέσω BetterLuaTools!\nΗ σελίδα του παιχνιδιού ανοίγει στο Big Picture για να το εγκαταστήσετε.","openGamePage":"Άνοιγμα σελίδας παιχνιδιού","openPageFail":"Δεν ήταν δυνατό το άνοιγμα της σελίδας του παιχνιδιού.","addFail":"Δεν ήταν δυνατή η προσθήκη του παιχνιδιού.","addLost":"Δεν ήταν δυνατή η ανάγνωση της προόδου. Δοκιμάστε ξανά.","restartAndOpen":"Επανεκκίνηση και άνοιγμα","restartOpenMsg":"Επανεκκίνηση του Steam τώρα;\nΤο Big Picture επιστρέφει και ανοίγει τη σελίδα αυτού του παιχνιδιού για εγκατάσταση.","restartMsg":"Επανεκκίνηση του Steam τώρα;\nΤο Big Picture επιστρέφει μετά την επανεκκίνηση.","removeMsg":"Αφαίρεση αυτού του παιχνιδιού μέσω BetterLuaTools;\nΘα φύγει από τη βιβλιοθήκη σας.","removedMsg":"Το παιχνίδι αφαιρέθηκε μέσω BetterLuaTools.","cancel":"Ακύρωση","ok":"OK","later":"Αργότερα","hide":"Απόκρυψη","restartBtn":"Επανεκκίνηση Steam","removeBtn":"Αφαίρεση","restartFail":"Δεν ήταν δυνατή η επανεκκίνηση του Steam.","removeFail":"Δεν ήταν δυνατή η αφαίρεση του παιχνιδιού.","uninstallMsg":"Κατάργηση αυτού του παιχνιδιού μέσω BetterLuaTools και απεγκατάσταση;\nΤα αρχεία του διαγράφονται από αυτόν τον υπολογιστή και φεύγει από τη συλλογή σας.","uninstallBtn":"Κατάργηση και απεγκατάσταση","uninstalling":"Γίνεται απεγκατάσταση του παιχνιδιού.","uninstalledMsg":"Το παιχνίδι απεγκαταστάθηκε και καταργήθηκε μέσω BetterLuaTools.","uninstallFail":"Το Steam δεν απεγκατέστησε το παιχνίδι, οπότε δεν καταργήθηκε τίποτα. Κλείστε το παιχνίδι και δοκιμάστε ξανά.","fix":"Διόρθωση","fixAppliedSuffix":"εφαρμόστηκε","fixPickerTitle":"BetterLuaTools — Διορθώσεις","fixPick":"Επιλέξτε διόρθωση για {name}:","fixNone":"Δεν υπάρχουν διαθέσιμες διορθώσεις για αυτό το παιχνίδι.","fixDetailsTitle":"BetterLuaTools — Διόρθωση","fixPartsManifestFix":"Θα εφαρμοστούν: manifest (lua) + αρχεία διόρθωσης (εξάγονται στον φάκελο του παιχνιδιού).","fixPartsManifest":"Θα εφαρμοστεί: manifest (lua) που κλειδώνει το build.","fixPartsFix":"Θα εφαρμοστούν: αρχεία διόρθωσης (εξάγονται στον φάκελο του παιχνιδιού, με αντίγραφο ασφαλείας για επαναφορά).","fixPartsNone":"Αυτή η διόρθωση δεν έχει αρχεία για λήψη.","fixUnavailable":"Αυτή η διόρθωση δεν είναι διαθέσιμη για αυτό το παιχνίδι τώρα.","fixNotInstalled":"Εγκαταστήστε το παιχνίδι πριν εφαρμόσετε τα αρχεία αυτής της διόρθωσης.","fixIsApplied":"Αυτή η διόρθωση έχει ήδη εφαρμοστεί.","fixApply":"Εφαρμογή διόρθωσης","fixRevert":"Επαναφορά διόρθωσης","fixStarting":"Έναρξη διόρθωσης.","fixApplying":"Εφαρμογή διόρθωσης.","fixRunning":"Η διόρθωση εκτελείται.","fixManifestDownload":"Λήψη manifest διόρθωσης.{pct}","fixManifestInstall":"Εφαρμογή manifest (lua).","fixFilesDownload":"Λήψη αρχείων διόρθωσης.{pct}","fixFilesApply":"Εξαγωγή αρχείων διόρθωσης στον φάκελο του παιχνιδιού.","fixDone":"Η διόρθωση εφαρμόστηκε με επιτυχία!","fixFail":"Δεν ήταν δυνατή η εφαρμογή της διόρθωσης.","fixCancelled":"Η διόρθωση ακυρώθηκε.","fixReverting":"Επαναφορά διόρθωσης.","fixReverted":"Η διόρθωση επαναφέρθηκε με επιτυχία.","fixRevertFail":"Δεν ήταν δυνατή η επαναφορά της διόρθωσης.","fixRyuuNote":"Χρησιμοποιεί το κλειδί σου για το Ryuu's Manifest και μετράει στο ημερήσιο όριο του Ryuu, όχι του lua.tools.","noAnswer":"Το BetterLuaTools δεν απάντησε. Ελέγξτε ότι η εφαρμογή είναι ανοιχτή και δοκιμάστε ξανά.","dlcAdded":"DLC που προστέθηκαν: {n}","dlcNotYet":"Η πηγή δεν έχει ακόμη αυτό το DLC.","dlcFix":"Αναιρέστε πρώτα τη διόρθωση και μετά ενημερώστε τα DLC.","dlcBusy":"Εκτελείται άλλη ενέργεια για αυτό το παιχνίδι. Δοκιμάστε ξανά σε λίγο.","dlcFail":"Δεν ήταν δυνατή η ενημέρωση των DLC.","included":"Περιλαμβάνεται ήδη στο βασικό παιχνίδι","dlcInstall":"Εγκατάσταση DLC","dlcInstallN":"Εγκατάσταση DLC ({n})","dlcList":"DLC αυτού του παιχνιδιού:","dlcIncluded":"Ξεκλειδωμένο","dlcOff":"Ανενεργό","dlcMissing":"Λείπει","dlcCost":"Θα χρησιμοποιηθούν {n} από τις σημερινές λήψεις.","dlcConfirm":"Εγκατάσταση","dlcAll":"Όλα τα DLC είναι ήδη ξεκλειδωμένα.","dlcDownload":"Το Steam θα κατεβάσει το περιεχόμενο.","dlcNotInSource":"Η πηγή δεν έχει: {names}","dlcLogin":"Συνδεθείτε πρώτα στον λογαριασμό σας στην εφαρμογή."},"fi":{"add":"Lisää BetterLuaToolsilla","remove":"Poista BetterLuaToolsilla","restart":"Käynnistä Steam uudelleen","addChecking":"Tarkistetaan saatavuutta.","addStarting":"Aloitetaan lataus.","addDownloading":"Ladataan kohteesta {name}{pct}.","addPick":"Valitse latauslähde:","addNoSource":"Tälle pelille ei ole saatavilla latauslähdettä.","addDone":"Peli lisätty BetterLuaToolsilla!\nKäynnistä Steam uudelleen avataksesi pelisivun ja asentaaksesi sen.","addDoneHot":"Peli lisätty BetterLuaToolsilla!\nPelisivu avautuu Big Pictureen, jotta voit asentaa sen.","openGamePage":"Avaa pelisivu","openPageFail":"Pelisivua ei voitu avata.","addFail":"Peliä ei voitu lisätä.","addLost":"Lisäyksen edistymistä ei voitu lukea. Yritä uudelleen.","restartAndOpen":"Käynnistä uudelleen ja avaa","restartOpenMsg":"Käynnistetäänkö Steam uudelleen?\nBig Picture palaa ja avaa tämän pelin sivun asennusta varten.","restartMsg":"Käynnistetäänkö Steam uudelleen?\nBig Picture palaa uudelleenkäynnistyksen jälkeen.","removeMsg":"Poistetaanko tämä peli BetterLuaToolsilla?\nSe poistuu kirjastostasi.","removedMsg":"Peli poistettu BetterLuaToolsilla.","cancel":"Peruuta","ok":"OK","later":"Myöhemmin","hide":"Piilota","restartBtn":"Käynnistä Steam uudelleen","removeBtn":"Poista","restartFail":"Steamia ei voitu käynnistää uudelleen.","removeFail":"Peliä ei voitu poistaa.","uninstallMsg":"Poistetaanko tämä peli BetterLuaToolsin kautta ja samalla sen asennus?\nTiedostot poistetaan tältä tietokoneelta ja peli lähtee kirjastosta.","uninstallBtn":"Poista peli ja asennus","uninstalling":"Pelin asennusta poistetaan.","uninstalledMsg":"Pelin asennus poistettiin ja peli poistettiin BetterLuaToolsin kautta.","uninstallFail":"Steam ei poistanut pelin asennusta, joten mitään ei poistettu. Sulje peli ja yritä uudelleen.","fix":"Korjaa","fixAppliedSuffix":"käytetty","fixPickerTitle":"BetterLuaTools — Korjaukset","fixPick":"Valitse korjaus pelille {name}:","fixNone":"Tälle pelille ei ole saatavilla korjauksia.","fixDetailsTitle":"BetterLuaTools — Korjaus","fixPartsManifestFix":"Käytetään: manifesti (lua) + korjaustiedostot (puretaan pelikansioon).","fixPartsManifest":"Käytetään: manifesti (lua), joka lukitsee buildin.","fixPartsFix":"Käytetään: korjaustiedostot (puretaan pelikansioon, varmuuskopio palautusta varten).","fixPartsNone":"Tässä korjauksessa ei ole ladattavia tiedostoja.","fixUnavailable":"Tämä korjaus ei ole tällä hetkellä saatavilla tälle pelille.","fixNotInstalled":"Asenna peli ennen tämän korjauksen tiedostojen käyttämistä.","fixIsApplied":"Tämä korjaus on jo käytetty.","fixApply":"Käytä korjaus","fixRevert":"Palauta korjaus","fixStarting":"Aloitetaan korjausta.","fixApplying":"Käytetään korjausta.","fixRunning":"Korjaus käynnissä.","fixManifestDownload":"Ladataan korjauksen manifestia.{pct}","fixManifestInstall":"Käytetään manifestia (lua).","fixFilesDownload":"Ladataan korjaustiedostoja.{pct}","fixFilesApply":"Puretaan korjaustiedostoja pelikansioon.","fixDone":"Korjaus käytetty onnistuneesti!","fixFail":"Korjausta ei voitu käyttää.","fixCancelled":"Korjaus peruutettu.","fixReverting":"Palautetaan korjausta.","fixReverted":"Korjaus palautettu onnistuneesti.","fixRevertFail":"Korjausta ei voitu palauttaa.","fixRyuuNote":"Käyttää Ryuu's Manifest -avaintasi ja lasketaan Ryuun päivärajaan, ei lua.toolsin.","noAnswer":"BetterLuaTools ei vastannut. Tarkista, että sovellus on auki, ja yritä uudelleen.","dlcAdded":"Lisätyt DLC:t: {n}","dlcNotYet":"Lähteessä ei ole vielä tätä DLC:tä.","dlcFix":"Kumoa ensin korjaus ja päivitä sitten DLC:t.","dlcBusy":"Tälle pelille on jo toinen toiminto käynnissä. Yritä hetken kuluttua uudelleen.","dlcFail":"DLC:itä ei voitu päivittää.","included":"Sisältyy jo peruspeliin","dlcInstall":"Asenna DLC:t","dlcInstallN":"Asenna DLC:t ({n})","dlcList":"Tämän pelin DLC:t:","dlcIncluded":"Avattu","dlcOff":"Pois käytöstä","dlcMissing":"Puuttuu","dlcCost":"Tämä käyttää {n} päivän latauksista.","dlcConfirm":"Asenna","dlcAll":"Kaikki DLC:t on jo avattu.","dlcDownload":"Steam lataa sisällön.","dlcNotInSource":"Lähteessä ei ole: {names}","dlcLogin":"Kirjaudu ensin tilillesi sovelluksessa."},"he":{"add":"הוספה דרך BetterLuaTools","remove":"הסרה דרך BetterLuaTools","restart":"הפעל מחדש את Steam","addChecking":"בודק זמינות.","addStarting":"מתחיל הורדה.","addDownloading":"מוריד מ-{name}{pct}.","addPick":"בחר מקור הורדה:","addNoSource":"אין מקור הורדה זמין למשחק הזה.","addDone":"המשחק נוסף דרך BetterLuaTools!\nהפעל מחדש את Steam כדי לפתוח את דף המשחק ולהתקין.","addDoneHot":"המשחק נוסף דרך BetterLuaTools!\nדף המשחק ייפתח ב-Big Picture כדי שתוכל להתקין.","openGamePage":"פתח דף משחק","openPageFail":"לא ניתן לפתוח את דף המשחק.","addFail":"לא ניתן להוסיף את המשחק.","addLost":"לא ניתן לקרוא את התקדמות ההוספה. נסה שוב.","restartAndOpen":"הפעל מחדש ופתח","restartOpenMsg":"להפעיל מחדש את Steam עכשיו?\nBig Picture יחזור ויפתח את דף המשחק הזה להתקנה.","restartMsg":"להפעיל מחדש את Steam עכשיו?\nBig Picture יחזור לאחר ההפעלה מחדש.","removeMsg":"להסיר את המשחק הזה דרך BetterLuaTools?\nהוא ייעלם מהספרייה שלך.","removedMsg":"המשחק הוסר דרך BetterLuaTools.","cancel":"ביטול","ok":"אישור","later":"מאוחר יותר","hide":"הסתר","restartBtn":"הפעל מחדש את Steam","removeBtn":"הסר","restartFail":"לא ניתן להפעיל מחדש את Steam.","removeFail":"לא ניתן להסיר את המשחק.","uninstallMsg":"להסיר את המשחק הזה דרך BetterLuaTools ולבטל את התקנתו?\nהקבצים שלו יימחקו מהמחשב הזה והוא ייצא מהספרייה.","uninstallBtn":"הסרה וביטול התקנה","uninstalling":"מבטל את התקנת המשחק.","uninstalledMsg":"התקנת המשחק בוטלה והוא הוסר דרך BetterLuaTools.","uninstallFail":"Steam לא ביטל את התקנת המשחק, ולכן דבר לא הוסר. סגרו את המשחק ונסו שוב.","fix":"תקן","fixAppliedSuffix":"הוחל","fixPickerTitle":"BetterLuaTools — תיקונים","fixPick":"בחר תיקון עבור {name}:","fixNone":"אין תיקונים זמינים למשחק הזה.","fixDetailsTitle":"BetterLuaTools — תיקון","fixPartsManifestFix":"יוחלו: מניפסט (lua) + קובצי תיקון (יחולצו לתיקיית המשחק).","fixPartsManifest":"יוחל: מניפסט (lua) המצמיד את הבילד.","fixPartsFix":"יוחלו: קובצי תיקון (יחולצו לתיקיית המשחק, עם גיבוי לשחזור).","fixPartsNone":"לתיקון הזה אין קבצים להורדה.","fixUnavailable":"התיקון הזה אינו זמין למשחק הזה כרגע.","fixNotInstalled":"התקן את המשחק לפני החלת קובצי התיקון.","fixIsApplied":"התיקון הזה כבר הוחל.","fixApply":"החל תיקון","fixRevert":"בטל תיקון","fixStarting":"מתחיל תיקון.","fixApplying":"מחיל תיקון.","fixRunning":"תיקון בתהליך.","fixManifestDownload":"מוריד את מניפסט התיקון.{pct}","fixManifestInstall":"מחיל את המניפסט (lua).","fixFilesDownload":"מוריד קובצי תיקון.{pct}","fixFilesApply":"מחלץ קובצי תיקון לתיקיית המשחק.","fixDone":"התיקון הוחל בהצלחה!","fixFail":"לא ניתן להחיל את התיקון.","fixCancelled":"התיקון בוטל.","fixReverting":"מבטל את התיקון.","fixReverted":"התיקון בוטל בהצלחה.","fixRevertFail":"לא ניתן לבטל את התיקון.","fixRyuuNote":"משתמש במפתח Ryuu's Manifest שלך ונספר במגבלה היומית של Ryuu, לא של lua.tools.","noAnswer":"BetterLuaTools לא הגיב. ודאו שהאפליקציה פתוחה ונסו שוב.","dlcAdded":"הרחבות שנוספו: {n}","dlcNotYet":"במקור עדיין אין את ההרחבה הזו.","dlcFix":"בטלו קודם את התיקון ואז עדכנו את ההרחבות.","dlcBusy":"פעולה אחרת מתבצעת עבור המשחק הזה. נסו שוב בעוד רגע.","dlcFail":"לא ניתן היה לעדכן את ההרחבות.","included":"כבר כלול במשחק הבסיס","dlcInstall":"התקנת הרחבות","dlcInstallN":"התקנת הרחבות ({n})","dlcList":"ההרחבות של המשחק:","dlcIncluded":"פתוח","dlcOff":"כבוי","dlcMissing":"חסר","dlcCost":"הפעולה תשתמש ב-{n} מההורדות של היום.","dlcConfirm":"התקנה","dlcAll":"כל ההרחבות כבר פתוחות.","dlcDownload":"Steam יוריד את התוכן.","dlcNotInSource":"אין במקור: {names}","dlcLogin":"יש להתחבר קודם לחשבון באפליקציה."},"hu":{"add":"Hozzáadás BetterLuaTools-szal","remove":"Eltávolítás BetterLuaTools-szal","restart":"Steam újraindítása","addChecking":"Elérhetőség ellenőrzése.","addStarting":"Letöltés indítása.","addDownloading":"Letöltés innen: {name}{pct}.","addPick":"Válassz letöltési forrást:","addNoSource":"Ehhez a játékhoz nincs elérhető letöltési forrás.","addDone":"Játék hozzáadva a BetterLuaTools-szal!\nIndítsd újra a Steamet a játékoldal megnyitásához és a telepítéshez.","addDoneHot":"Játék hozzáadva a BetterLuaTools-szal!\nA játékoldal a Big Picture-ben nyílik meg, így telepítheted.","openGamePage":"Játékoldal megnyitása","openPageFail":"Nem sikerült megnyitni a játékoldalt.","addFail":"Nem sikerült hozzáadni a játékot.","addLost":"Nem sikerült olvasni a folyamatot. Próbáld újra.","restartAndOpen":"Újraindítás és megnyitás","restartOpenMsg":"Újraindítsd most a Steamet?\nA Big Picture visszatér, és megnyitja a játék oldalát a telepítéshez.","restartMsg":"Újraindítsd most a Steamet?\nA Big Picture visszatér az újraindítás után.","removeMsg":"Eltávolítod ezt a játékot a BetterLuaTools-szal?\nEltűnik a könyvtáradból.","removedMsg":"Játék eltávolítva a BetterLuaTools-szal.","cancel":"Mégse","ok":"OK","later":"Később","hide":"Elrejtés","restartBtn":"Steam újraindítása","removeBtn":"Eltávolítás","restartFail":"Nem sikerült újraindítani a Steamet.","removeFail":"Nem sikerült eltávolítani a játékot.","uninstallMsg":"Eltávolítod ezt a játékot a BetterLuaToolsszal, és törlöd a telepítését is?\nA fájljai törlődnek erről a gépről, és kikerül a könyvtáradból.","uninstallBtn":"Eltávolítás és törlés","uninstalling":"A játék telepítésének törlése.","uninstalledMsg":"A játék telepítése törölve, és eltávolítva a BetterLuaToolsszal.","uninstallFail":"A Steam nem törölte a játék telepítését, ezért semmi sem lett eltávolítva. Zárd be a játékot, és próbáld újra.","fix":"Javítás","fixAppliedSuffix":"alkalmazva","fixPickerTitle":"BetterLuaTools — Javítások","fixPick":"Válassz javítást ehhez: {name}:","fixNone":"Ehhez a játékhoz nincs elérhető javítás.","fixDetailsTitle":"BetterLuaTools — Javítás","fixPartsManifestFix":"Alkalmazva lesz: manifeszt (lua) + javítási fájlok (kibontva a játékmappába).","fixPartsManifest":"Alkalmazva lesz: a buildet rögzítő manifeszt (lua).","fixPartsFix":"Alkalmazva lesz: javítási fájlok (kibontva a játékmappába, biztonsági mentéssel a visszaállításhoz).","fixPartsNone":"Ehhez a javításhoz nincs letölthető fájl.","fixUnavailable":"Ez a javítás jelenleg nem érhető el ehhez a játékhoz.","fixNotInstalled":"Telepítsd a játékot, mielőtt alkalmazod a javítás fájljait.","fixIsApplied":"Ez a javítás már alkalmazva van.","fixApply":"Javítás alkalmazása","fixRevert":"Javítás visszaállítása","fixStarting":"Javítás indítása.","fixApplying":"Javítás alkalmazása.","fixRunning":"Javítás folyamatban.","fixManifestDownload":"A javítás manifesztjének letöltése.{pct}","fixManifestInstall":"A manifeszt (lua) alkalmazása.","fixFilesDownload":"Javítási fájlok letöltése.{pct}","fixFilesApply":"Javítási fájlok kibontása a játékmappába.","fixDone":"A javítás sikeresen alkalmazva!","fixFail":"Nem sikerült alkalmazni a javítást.","fixCancelled":"A javítás megszakítva.","fixReverting":"Javítás visszaállítása.","fixReverted":"A javítás sikeresen visszaállítva.","fixRevertFail":"Nem sikerült visszaállítani a javítást.","fixRyuuNote":"A Ryuu's Manifest kulcsodat használja, és a Ryuu napi keretébe számít, nem a lua.toolséba.","noAnswer":"A BetterLuaTools nem válaszolt. Ellenőrizd, hogy az alkalmazás fut-e, majd próbáld újra.","dlcAdded":"Hozzáadott DLC-k: {n}","dlcNotYet":"A forrásban még nincs meg ez a DLC.","dlcFix":"Először vond vissza a javítást, majd frissítsd a DLC-ket.","dlcBusy":"Ennél a játéknál másik művelet fut. Próbáld újra egy kicsit később.","dlcFail":"Nem sikerült frissíteni a DLC-ket.","included":"Már benne van az alapjátékban","dlcInstall":"DLC-k telepítése","dlcInstallN":"DLC-k telepítése ({n})","dlcList":"A játék DLC-i:","dlcIncluded":"Feloldva","dlcOff":"Kikapcsolva","dlcMissing":"Hiányzik","dlcCost":"Ez a mai letöltésekből {n} darabot használ el.","dlcConfirm":"Telepítés","dlcAll":"Minden DLC fel van már oldva.","dlcDownload":"A Steam letölti a tartalmat.","dlcNotInSource":"A forrásban nincs meg: {names}","dlcLogin":"Előbb jelentkezz be a fiókodba az alkalmazásban."},"id":{"add":"Tambah via BetterLuaTools","remove":"Hapus via BetterLuaTools","restart":"Mulai ulang Steam","addChecking":"Memeriksa ketersediaan.","addStarting":"Memulai unduhan.","addDownloading":"Mengunduh dari {name}{pct}.","addPick":"Pilih sumber unduhan:","addNoSource":"Tidak ada sumber unduhan yang tersedia untuk game ini.","addDone":"Game ditambahkan via BetterLuaTools!\nMulai ulang Steam untuk membuka halaman game dan memasangnya.","addDoneHot":"Game ditambahkan via BetterLuaTools!\nHalaman game terbuka di Big Picture agar Anda dapat memasangnya.","openGamePage":"Buka halaman game","openPageFail":"Tidak dapat membuka halaman game.","addFail":"Tidak dapat menambahkan game.","addLost":"Tidak dapat membaca kemajuan penambahan. Coba lagi.","restartAndOpen":"Mulai ulang dan buka","restartOpenMsg":"Mulai ulang Steam sekarang?\nBig Picture kembali dan membuka halaman game ini untuk dipasang.","restartMsg":"Mulai ulang Steam sekarang?\nBig Picture kembali setelah mulai ulang.","removeMsg":"Hapus game ini via BetterLuaTools?\nGame akan hilang dari pustaka Anda.","removedMsg":"Game dihapus via BetterLuaTools.","cancel":"Batal","ok":"OK","later":"Nanti","hide":"Sembunyikan","restartBtn":"Mulai ulang Steam","removeBtn":"Hapus","restartFail":"Tidak dapat memulai ulang Steam.","removeFail":"Tidak dapat menghapus game.","uninstallMsg":"Hapus game ini lewat BetterLuaTools dan copot pemasangannya?\nFilenya dihapus dari PC ini dan game keluar dari pustaka.","uninstallBtn":"Hapus dan copot","uninstalling":"Mencopot pemasangan game.","uninstalledMsg":"Game dicopot dan dihapus lewat BetterLuaTools.","uninstallFail":"Steam tidak mencopot game, jadi tidak ada yang dihapus. Tutup game lalu coba lagi.","fix":"Perbaiki","fixAppliedSuffix":"diterapkan","fixPickerTitle":"BetterLuaTools — Perbaikan","fixPick":"Pilih perbaikan untuk {name}:","fixNone":"Tidak ada perbaikan yang tersedia untuk game ini.","fixDetailsTitle":"BetterLuaTools — Perbaikan","fixPartsManifestFix":"Akan diterapkan: manifes (lua) + file perbaikan (diekstrak ke folder game).","fixPartsManifest":"Akan diterapkan: manifes (lua) yang mengunci build.","fixPartsFix":"Akan diterapkan: file perbaikan (diekstrak ke folder game, dengan cadangan untuk dikembalikan).","fixPartsNone":"Perbaikan ini tidak memiliki file untuk diunduh.","fixUnavailable":"Perbaikan ini tidak tersedia untuk game ini saat ini.","fixNotInstalled":"Pasang game sebelum menerapkan file perbaikan ini.","fixIsApplied":"Perbaikan ini sudah diterapkan.","fixApply":"Terapkan perbaikan","fixRevert":"Kembalikan perbaikan","fixStarting":"Memulai perbaikan.","fixApplying":"Menerapkan perbaikan.","fixRunning":"Perbaikan sedang berjalan.","fixManifestDownload":"Mengunduh manifes perbaikan.{pct}","fixManifestInstall":"Menerapkan manifes (lua).","fixFilesDownload":"Mengunduh file perbaikan.{pct}","fixFilesApply":"Mengekstrak file perbaikan ke folder game.","fixDone":"Perbaikan berhasil diterapkan!","fixFail":"Tidak dapat menerapkan perbaikan.","fixCancelled":"Perbaikan dibatalkan.","fixReverting":"Mengembalikan perbaikan.","fixReverted":"Perbaikan berhasil dikembalikan.","fixRevertFail":"Tidak dapat mengembalikan perbaikan.","fixRyuuNote":"Menggunakan kunci Ryuu's Manifest milikmu dan dihitung ke batas harian Ryuu, bukan lua.tools.","noAnswer":"BetterLuaTools tidak merespons. Pastikan aplikasinya terbuka, lalu coba lagi.","dlcAdded":"DLC ditambahkan: {n}","dlcNotYet":"Sumber belum memiliki DLC ini.","dlcFix":"Batalkan perbaikan dulu, lalu perbarui DLC.","dlcBusy":"Ada operasi lain yang berjalan untuk game ini. Coba lagi sebentar lagi.","dlcFail":"Tidak dapat memperbarui DLC.","included":"Sudah termasuk dalam game utama","dlcInstall":"Pasang DLC","dlcInstallN":"Pasang DLC ({n})","dlcList":"DLC game ini:","dlcIncluded":"Terbuka","dlcOff":"Dimatikan","dlcMissing":"Belum ada","dlcCost":"Ini memakai {n} unduhan hari ini.","dlcConfirm":"Pasang","dlcAll":"Semua DLC sudah terbuka.","dlcDownload":"Steam akan mengunduh kontennya.","dlcNotInSource":"Sumber tidak memiliki: {names}","dlcLogin":"Masuk ke akun Anda di aplikasi terlebih dahulu."},"no":{"add":"Legg til via BetterLuaTools","remove":"Fjern via BetterLuaTools","restart":"Start Steam på nytt","addChecking":"Sjekker tilgjengelighet.","addStarting":"Starter nedlasting.","addDownloading":"Laster ned fra {name}{pct}.","addPick":"Velg nedlastingskilde:","addNoSource":"Ingen nedlastingskilde tilgjengelig for dette spillet.","addDone":"Spill lagt til via BetterLuaTools!\nStart Steam på nytt for å åpne spillsiden og installere.","addDoneHot":"Spill lagt til via BetterLuaTools!\nSpillsiden åpnes i Big Picture slik at du kan installere.","openGamePage":"Åpne spillsiden","openPageFail":"Kunne ikke åpne spillsiden.","addFail":"Kunne ikke legge til spillet.","addLost":"Kunne ikke lese fremdriften. Prøv igjen.","restartAndOpen":"Start på nytt og åpne","restartOpenMsg":"Start Steam på nytt nå?\nBig Picture kommer tilbake og åpner denne spillets side for installasjon.","restartMsg":"Start Steam på nytt nå?\nBig Picture kommer tilbake etter omstarten.","removeMsg":"Fjerne dette spillet via BetterLuaTools?\nDet forsvinner fra biblioteket ditt.","removedMsg":"Spill fjernet via BetterLuaTools.","cancel":"Avbryt","ok":"OK","later":"Senere","hide":"Skjul","restartBtn":"Start Steam på nytt","removeBtn":"Fjern","restartFail":"Kunne ikke starte Steam på nytt.","removeFail":"Kunne ikke fjerne spillet.","uninstallMsg":"Fjerne dette spillet via BetterLuaTools og avinstallere det?\nFilene slettes fra denne PC-en, og spillet forsvinner fra biblioteket.","uninstallBtn":"Fjern og avinstaller","uninstalling":"Spillet avinstalleres.","uninstalledMsg":"Spillet er avinstallert og fjernet via BetterLuaTools.","uninstallFail":"Steam avinstallerte ikke spillet, så ingenting ble fjernet. Lukk spillet og prøv igjen.","fix":"Rett opp","fixAppliedSuffix":"lagt til","fixPickerTitle":"BetterLuaTools — Rettelser","fixPick":"Velg rettelsen for {name}:","fixNone":"Ingen rettelser tilgjengelig for dette spillet.","fixDetailsTitle":"BetterLuaTools — Rettelse","fixPartsManifestFix":"Bruker: manifest (lua) + rettelsesfiler (pakket ut i spillmappen).","fixPartsManifest":"Bruker: manifest (lua) som låser builden.","fixPartsFix":"Bruker: rettelsesfiler (pakket ut i spillmappen, med sikkerhetskopi for tilbakestilling).","fixPartsNone":"Denne rettelsen har ingen filer å laste ned.","fixUnavailable":"Denne rettelsen er ikke tilgjengelig for dette spillet akkurat nå.","fixNotInstalled":"Installer spillet før du bruker filene til denne rettelsen.","fixIsApplied":"Denne rettelsen er allerede brukt.","fixApply":"Bruk rettelse","fixRevert":"Tilbakestill rettelse","fixStarting":"Starter rettelse.","fixApplying":"Bruker rettelse.","fixRunning":"Rettelse pågår.","fixManifestDownload":"Laster ned rettelsens manifest.{pct}","fixManifestInstall":"Bruker manifestet (lua).","fixFilesDownload":"Laster ned rettelsesfiler.{pct}","fixFilesApply":"Pakker ut rettelsesfiler i spillmappen.","fixDone":"Rettelse brukt!","fixFail":"Kunne ikke bruke rettelsen.","fixCancelled":"Rettelse avbrutt.","fixReverting":"Tilbakestiller rettelsen.","fixReverted":"Rettelse tilbakestilt!","fixRevertFail":"Kunne ikke tilbakestille rettelsen.","fixRyuuNote":"Bruker Ryuu's Manifest-nøkkelen din og teller mot Ryuus daglige grense, ikke lua.tools sin.","noAnswer":"BetterLuaTools svarte ikke. Sjekk at appen er åpen, og prøv igjen.","dlcAdded":"DLC lagt til: {n}","dlcNotYet":"Kilden har ikke dette DLC-et ennå.","dlcFix":"Angre rettelsen først, og oppdater deretter DLC.","dlcBusy":"En annen operasjon pågår for dette spillet. Prøv igjen om litt.","dlcFail":"Kunne ikke oppdatere DLC.","included":"Allerede inkludert i hovedspillet","dlcInstall":"Installer DLC","dlcInstallN":"Installer DLC ({n})","dlcList":"DLC til dette spillet:","dlcIncluded":"Låst opp","dlcOff":"Slått av","dlcMissing":"Mangler","dlcCost":"Dette bruker {n} av dagens nedlastinger.","dlcConfirm":"Installer","dlcAll":"All DLC er allerede låst opp.","dlcDownload":"Steam laster ned innholdet.","dlcNotInSource":"Kilden har ikke: {names}","dlcLogin":"Logg først inn på kontoen din i appen."},"ro":{"add":"Adaugă prin BetterLuaTools","remove":"Elimină prin BetterLuaTools","restart":"Repornește Steam","addChecking":"Se verifică disponibilitatea.","addStarting":"Se începe descărcarea.","addDownloading":"Se descarcă de la {name}{pct}.","addPick":"Alege sursa de descărcare:","addNoSource":"Nu există nicio sursă de descărcare disponibilă pentru acest joc.","addDone":"Joc adăugat prin BetterLuaTools!\nRepornește Steam pentru a deschide pagina jocului și a-l instala.","addDoneHot":"Joc adăugat prin BetterLuaTools!\nPagina jocului se deschide în Big Picture ca să îl poți instala.","openGamePage":"Deschide pagina jocului","openPageFail":"Nu s-a putut deschide pagina jocului.","addFail":"Nu s-a putut adăuga jocul.","addLost":"Nu s-a putut citi progresul. Încearcă din nou.","restartAndOpen":"Repornește și deschide","restartOpenMsg":"Repornești Steam acum?\nBig Picture revine și deschide pagina acestui joc pentru instalare.","restartMsg":"Repornești Steam acum?\nBig Picture revine după repornire.","removeMsg":"Elimini acest joc prin BetterLuaTools?\nVa dispărea din bibliotecă.","removedMsg":"Joc eliminat prin BetterLuaTools.","cancel":"Anulează","ok":"OK","later":"Mai târziu","hide":"Ascunde","restartBtn":"Repornește Steam","removeBtn":"Elimină","restartFail":"Nu s-a putut reporni Steam.","removeFail":"Nu s-a putut elimina jocul.","uninstallMsg":"Elimini acest joc prin BetterLuaTools și îl dezinstalezi?\nFișierele lui sunt șterse de pe acest PC și jocul iese din bibliotecă.","uninstallBtn":"Elimină și dezinstalează","uninstalling":"Se dezinstalează jocul.","uninstalledMsg":"Joc dezinstalat și eliminat prin BetterLuaTools.","uninstallFail":"Steam nu a dezinstalat jocul, așa că nu s-a eliminat nimic. Închide jocul și încearcă din nou.","fix":"Remediază","fixAppliedSuffix":"aplicat","fixPickerTitle":"BetterLuaTools — Remediere","fixPick":"Alege remedierea pentru {name}:","fixNone":"Nu există remedieri disponibile pentru acest joc.","fixDetailsTitle":"BetterLuaTools — Remediere","fixPartsManifestFix":"Se vor aplica: manifest (lua) + fișierele remedierii (extrase în folderul jocului).","fixPartsManifest":"Se va aplica: manifest (lua) care fixează build-ul.","fixPartsFix":"Se vor aplica: fișierele remedierii (extrase în folderul jocului, cu backup pentru revenire).","fixPartsNone":"Această remediere nu are fișiere de descărcat.","fixUnavailable":"Această remediere nu este disponibilă pentru acest joc acum.","fixNotInstalled":"Instalează jocul înainte de a aplica fișierele acestei remedieri.","fixIsApplied":"Această remediere este deja aplicată.","fixApply":"Aplică remedierea","fixRevert":"Revino la starea inițială","fixStarting":"Se începe remedierea.","fixApplying":"Se aplică remedierea.","fixRunning":"Remediere în curs.","fixManifestDownload":"Se descarcă manifestul remedierii.{pct}","fixManifestInstall":"Se aplică manifestul (lua).","fixFilesDownload":"Se descarcă fișierele remedierii.{pct}","fixFilesApply":"Se extrag fișierele remedierii în folderul jocului.","fixDone":"Remediere aplicată cu succes!","fixFail":"Nu s-a putut aplica remedierea.","fixCancelled":"Remediere anulată.","fixReverting":"Se revine la starea inițială.","fixReverted":"Remediere revenită cu succes.","fixRevertFail":"Nu s-a putut reveni la starea inițială.","fixRyuuNote":"Folosește cheia ta Ryuu's Manifest și se socotește la limita zilnică Ryuu, nu la cea lua.tools.","noAnswer":"BetterLuaTools nu a răspuns. Verifică dacă aplicația este deschisă și încearcă din nou.","dlcAdded":"DLC adăugate: {n}","dlcNotYet":"Sursa nu are încă acest DLC.","dlcFix":"Anulează mai întâi corecția, apoi actualizează DLC-urile.","dlcBusy":"O altă operațiune rulează pentru acest joc. Încearcă din nou imediat.","dlcFail":"DLC-urile nu au putut fi actualizate.","included":"Deja inclus în jocul de bază","dlcInstall":"Instalează DLC-uri","dlcInstallN":"Instalează DLC-uri ({n})","dlcList":"DLC-urile acestui joc:","dlcIncluded":"Deblocat","dlcOff":"Dezactivat","dlcMissing":"Lipsește","dlcCost":"Aceasta folosește {n} din descărcările de azi.","dlcConfirm":"Instalează","dlcAll":"Toate DLC-urile sunt deja deblocate.","dlcDownload":"Steam va descărca conținutul.","dlcNotInSource":"Sursa nu are: {names}","dlcLogin":"Conectează-te mai întâi la contul tău în aplicație."},"sv":{"add":"Lägg till via BetterLuaTools","remove":"Ta bort via BetterLuaTools","restart":"Starta om Steam","addChecking":"Kontrollerar tillgänglighet.","addStarting":"Startar nedladdning.","addDownloading":"Laddar ner från {name}{pct}.","addPick":"Välj nedladdningskälla:","addNoSource":"Ingen nedladdningskälla är tillgänglig för detta spel.","addDone":"Spelet har lagts till via BetterLuaTools!\nStarta om Steam för att öppna spelsidan och installera.","addDoneHot":"Spelet har lagts till via BetterLuaTools!\nSpelsidan öppnas i Big Picture så att du kan installera.","openGamePage":"Öppna spelsidan","openPageFail":"Kunde inte öppna spelsidan.","addFail":"Kunde inte lägga till spelet.","addLost":"Kunde inte läsa förloppet. Försök igen.","restartAndOpen":"Starta om och öppna","restartOpenMsg":"Starta om Steam nu?\nBig Picture kommer tillbaka och öppnar den här spelsidan för installation.","restartMsg":"Starta om Steam nu?\nBig Picture kommer tillbaka efter omstarten.","removeMsg":"Ta bort det här spelet via BetterLuaTools?\nDet försvinner från ditt bibliotek.","removedMsg":"Spelet togs bort via BetterLuaTools.","cancel":"Avbryt","ok":"OK","later":"Senare","hide":"Dölj","restartBtn":"Starta om Steam","removeBtn":"Ta bort","restartFail":"Kunde inte starta om Steam.","removeFail":"Kunde inte ta bort spelet.","uninstallMsg":"Ta bort spelet via BetterLuaTools och avinstallera det?\nFilerna raderas från den här datorn och spelet lämnar ditt bibliotek.","uninstallBtn":"Ta bort och avinstallera","uninstalling":"Spelet avinstalleras.","uninstalledMsg":"Spelet har avinstallerats och tagits bort via BetterLuaTools.","uninstallFail":"Steam avinstallerade inte spelet, så inget togs bort. Stäng spelet och försök igen.","fix":"Åtgärda","fixAppliedSuffix":"tillämpad","fixPickerTitle":"BetterLuaTools — Åtgärder","fixPick":"Välj åtgärden för {name}:","fixNone":"Inga åtgärder tillgängliga för detta spel.","fixDetailsTitle":"BetterLuaTools — Åtgärd","fixPartsManifestFix":"Tillämpar: manifest (lua) + åtgärdsfiler (extraheras i spelmappen).","fixPartsManifest":"Tillämpar: manifest (lua) som låser builden.","fixPartsFix":"Tillämpar: åtgärdsfiler (extraheras i spelmappen, med säkerhetskopia för återställning).","fixPartsNone":"Denna åtgärd har inga filer att ladda ner.","fixUnavailable":"Denna åtgärd är inte tillgänglig för detta spel just nu.","fixNotInstalled":"Installera spelet innan du tillämpar filerna för denna åtgärd.","fixIsApplied":"Denna åtgärd är redan tillämpad.","fixApply":"Tillämpa åtgärd","fixRevert":"Återställ åtgärd","fixStarting":"Startar åtgärd.","fixApplying":"Tillämpar åtgärd.","fixRunning":"Åtgärd pågår.","fixManifestDownload":"Laddar ner åtgärdens manifest.{pct}","fixManifestInstall":"Tillämpar manifestet (lua).","fixFilesDownload":"Laddar ner åtgärdsfiler.{pct}","fixFilesApply":"Extraherar åtgärdsfiler i spelmappen.","fixDone":"Åtgärden tillämpades!","fixFail":"Kunde inte tillämpa åtgärden.","fixCancelled":"Åtgärden avbröts.","fixReverting":"Återställer åtgärden.","fixReverted":"Åtgärden återställdes!","fixRevertFail":"Kunde inte återställa åtgärden.","fixRyuuNote":"Använder din Ryuu's Manifest-nyckel och räknas mot Ryuus dagliga gräns, inte lua.tools.","noAnswer":"BetterLuaTools svarade inte. Kontrollera att appen är öppen och försök igen.","dlcAdded":"DLC tillagda: {n}","dlcNotYet":"Källan har inte detta DLC ännu.","dlcFix":"Ångra korrigeringen först och uppdatera sedan DLC.","dlcBusy":"En annan åtgärd körs för det här spelet. Försök igen om en stund.","dlcFail":"Det gick inte att uppdatera DLC.","included":"Ingår redan i grundspelet","dlcInstall":"Installera DLC","dlcInstallN":"Installera DLC ({n})","dlcList":"DLC till det här spelet:","dlcIncluded":"Upplåst","dlcOff":"Avstängd","dlcMissing":"Saknas","dlcCost":"Detta använder {n} av dagens nedladdningar.","dlcConfirm":"Installera","dlcAll":"Allt DLC är redan upplåst.","dlcDownload":"Steam laddar ner innehållet.","dlcNotInSource":"Källan har inte: {names}","dlcLogin":"Logga först in på ditt konto i appen."},"th":{"add":"เพิ่มผ่าน BetterLuaTools","remove":"ลบผ่าน BetterLuaTools","restart":"รีสตาร์ท Steam","addChecking":"กำลังตรวจสอบความพร้อมใช้งาน","addStarting":"กำลังเริ่มดาวน์โหลด","addDownloading":"กำลังดาวน์โหลดจาก {name}{pct}","addPick":"เลือกแหล่งดาวน์โหลด:","addNoSource":"ไม่มีแหล่งดาวน์โหลดสำหรับเกมนี้","addDone":"เพิ่มเกมผ่าน BetterLuaTools แล้ว!\nรีสตาร์ท Steam เพื่อเปิดหน้าเกมและติดตั้ง","addDoneHot":"เพิ่มเกมผ่าน BetterLuaTools แล้ว!\nหน้าเกมจะเปิดใน Big Picture เพื่อให้คุณติดตั้ง","openGamePage":"เปิดหน้าเกม","openPageFail":"ไม่สามารถเปิดหน้าเกมได้","addFail":"ไม่สามารถเพิ่มเกมได้","addLost":"ไม่สามารถอ่านความคืบหน้าได้ โปรดลองอีกครั้ง","restartAndOpen":"รีสตาร์ทและเปิด","restartOpenMsg":"รีสตาร์ท Steam ตอนนี้หรือไม่?\nBig Picture จะกลับมาและเปิดหน้าเกมนี้เพื่อติดตั้ง","restartMsg":"รีสตาร์ท Steam ตอนนี้หรือไม่?\nBig Picture จะกลับมาหลังรีสตาร์ท","removeMsg":"ลบเกมนี้ผ่าน BetterLuaTools หรือไม่?\nเกมจะออกจากคลังของคุณ","removedMsg":"ลบเกมผ่าน BetterLuaTools แล้ว","cancel":"ยกเลิก","ok":"ตกลง","later":"ภายหลัง","hide":"ซ่อน","restartBtn":"รีสตาร์ท Steam","removeBtn":"ลบ","restartFail":"ไม่สามารถรีสตาร์ท Steam ได้","removeFail":"ไม่สามารถลบเกมได้","uninstallMsg":"นำเกมนี้ออกผ่าน BetterLuaTools และถอนการติดตั้งหรือไม่\nไฟล์ของเกมจะถูกลบออกจากพีซีเครื่องนี้ และเกมจะออกจากคลังของคุณ","uninstallBtn":"นำออกและถอนการติดตั้ง","uninstalling":"กำลังถอนการติดตั้งเกม","uninstalledMsg":"ถอนการติดตั้งเกมและนำออกผ่าน BetterLuaTools แล้ว","uninstallFail":"Steam ไม่ได้ถอนการติดตั้งเกม จึงไม่มีสิ่งใดถูกนำออก ปิดเกมแล้วลองอีกครั้ง","fix":"แก้ไข","fixAppliedSuffix":"ใช้งานแล้ว","fixPickerTitle":"BetterLuaTools — การแก้ไข","fixPick":"เลือกการแก้ไขสำหรับ {name}:","fixNone":"ไม่มีการแก้ไขสำหรับเกมนี้","fixDetailsTitle":"BetterLuaTools — การแก้ไข","fixPartsManifestFix":"จะใช้งาน: แมนิเฟสต์ (lua) + ไฟล์แก้ไข (แตกไฟล์ในโฟลเดอร์เกม)","fixPartsManifest":"จะใช้งาน: แมนิเฟสต์ (lua) ที่ล็อกบิลด์","fixPartsFix":"จะใช้งาน: ไฟล์แก้ไข (แตกไฟล์ในโฟลเดอร์เกม พร้อมสำรองไว้สำหรับย้อนกลับ)","fixPartsNone":"การแก้ไขนี้ไม่มีไฟล์ให้ดาวน์โหลด","fixUnavailable":"การแก้ไขนี้ไม่พร้อมใช้งานสำหรับเกมนี้ในขณะนี้","fixNotInstalled":"ติดตั้งเกมก่อนใช้งานไฟล์ของการแก้ไขนี้","fixIsApplied":"การแก้ไขนี้ใช้งานแล้ว","fixApply":"ใช้การแก้ไข","fixRevert":"ย้อนกลับการแก้ไข","fixStarting":"กำลังเริ่มการแก้ไข","fixApplying":"กำลังใช้การแก้ไข","fixRunning":"กำลังดำเนินการแก้ไข","fixManifestDownload":"กำลังดาวน์โหลดแมนิเฟสต์ของการแก้ไข{pct}","fixManifestInstall":"กำลังใช้แมนิเฟสต์ (lua)","fixFilesDownload":"กำลังดาวน์โหลดไฟล์แก้ไข{pct}","fixFilesApply":"กำลังแตกไฟล์แก้ไขในโฟลเดอร์เกม","fixDone":"ใช้การแก้ไขสำเร็จ!","fixFail":"ไม่สามารถใช้การแก้ไขได้","fixCancelled":"ยกเลิกการแก้ไขแล้ว","fixReverting":"กำลังย้อนกลับการแก้ไข","fixReverted":"ย้อนกลับการแก้ไขสำเร็จ!","fixRevertFail":"ไม่สามารถย้อนกลับการแก้ไขได้","fixRyuuNote":"ใช้คีย์ Ryuu's Manifest ของคุณ และนับรวมในโควตารายวันของ Ryuu ไม่ใช่ของ lua.tools","noAnswer":"BetterLuaTools ไม่ตอบสนอง ตรวจสอบว่าแอปเปิดอยู่แล้วลองอีกครั้ง","dlcAdded":"เพิ่ม DLC แล้ว: {n}","dlcNotYet":"แหล่งดาวน์โหลดยังไม่มี DLC นี้","dlcFix":"เลิกใช้ตัวแก้ไขก่อน แล้วจึงอัปเดต DLC","dlcBusy":"มีการทำงานอื่นของเกมนี้อยู่ ลองอีกครั้งในอีกสักครู่","dlcFail":"ไม่สามารถอัปเดต DLC ได้","included":"รวมอยู่ในเกมหลักแล้ว","dlcInstall":"ติดตั้ง DLC","dlcInstallN":"ติดตั้ง DLC ({n})","dlcList":"DLC ของเกมนี้:","dlcIncluded":"ปลดล็อกแล้ว","dlcOff":"ปิดอยู่","dlcMissing":"ยังไม่มี","dlcCost":"การทำเช่นนี้ใช้การดาวน์โหลดของวันนี้ {n} ครั้ง","dlcConfirm":"ติดตั้ง","dlcAll":"DLC ทั้งหมดปลดล็อกแล้ว","dlcDownload":"Steam จะดาวน์โหลดเนื้อหา","dlcNotInSource":"แหล่งที่มาไม่มี: {names}","dlcLogin":"โปรดลงชื่อเข้าใช้บัญชีในแอปก่อน"},"vi":{"add":"Thêm qua BetterLuaTools","remove":"Xóa qua BetterLuaTools","restart":"Khởi động lại Steam","addChecking":"Đang kiểm tra tính khả dụng.","addStarting":"Đang bắt đầu tải xuống.","addDownloading":"Đang tải xuống từ {name}{pct}.","addPick":"Chọn nguồn tải xuống:","addNoSource":"Không có nguồn tải xuống khả dụng cho trò chơi này.","addDone":"Đã thêm trò chơi qua BetterLuaTools!\nKhởi động lại Steam để mở trang trò chơi và cài đặt.","addDoneHot":"Đã thêm trò chơi qua BetterLuaTools!\nTrang trò chơi sẽ mở trong Big Picture để bạn cài đặt.","openGamePage":"Mở trang trò chơi","openPageFail":"Không thể mở trang trò chơi.","addFail":"Không thể thêm trò chơi.","addLost":"Không thể đọc tiến trình thêm. Hãy thử lại.","restartAndOpen":"Khởi động lại và mở","restartOpenMsg":"Khởi động lại Steam ngay bây giờ?\nBig Picture sẽ quay lại và mở trang của trò chơi này để cài đặt.","restartMsg":"Khởi động lại Steam ngay bây giờ?\nBig Picture sẽ quay lại sau khi khởi động lại.","removeMsg":"Xóa trò chơi này qua BetterLuaTools?\nNó sẽ biến mất khỏi thư viện của bạn.","removedMsg":"Đã xóa trò chơi qua BetterLuaTools.","cancel":"Hủy","ok":"OK","later":"Để sau","hide":"Ẩn","restartBtn":"Khởi động lại Steam","removeBtn":"Xóa","restartFail":"Không thể khởi động lại Steam.","removeFail":"Không thể xóa trò chơi.","uninstallMsg":"Gỡ trò chơi này qua BetterLuaTools và gỡ cài đặt?\nTệp của trò chơi sẽ bị xóa khỏi máy này và trò chơi rời khỏi thư viện.","uninstallBtn":"Gỡ và gỡ cài đặt","uninstalling":"Đang gỡ cài đặt trò chơi.","uninstalledMsg":"Đã gỡ cài đặt và gỡ trò chơi qua BetterLuaTools.","uninstallFail":"Steam không gỡ cài đặt trò chơi nên chưa có gì bị gỡ. Hãy đóng trò chơi rồi thử lại.","fix":"Sửa lỗi","fixAppliedSuffix":"đã áp dụng","fixPickerTitle":"BetterLuaTools — Bản sửa lỗi","fixPick":"Chọn bản sửa lỗi cho {name}:","fixNone":"Không có bản sửa lỗi nào cho trò chơi này.","fixDetailsTitle":"BetterLuaTools — Bản sửa lỗi","fixPartsManifestFix":"Sẽ áp dụng: tệp kê khai (lua) + tệp sửa lỗi (giải nén vào thư mục trò chơi).","fixPartsManifest":"Sẽ áp dụng: tệp kê khai (lua) ghim bản dựng.","fixPartsFix":"Sẽ áp dụng: tệp sửa lỗi (giải nén vào thư mục trò chơi, có sao lưu để khôi phục).","fixPartsNone":"Bản sửa lỗi này không có tệp nào để tải xuống.","fixUnavailable":"Bản sửa lỗi này hiện không khả dụng cho trò chơi này.","fixNotInstalled":"Cài đặt trò chơi trước khi áp dụng tệp của bản sửa lỗi này.","fixIsApplied":"Bản sửa lỗi này đã được áp dụng.","fixApply":"Áp dụng bản sửa lỗi","fixRevert":"Khôi phục bản sửa lỗi","fixStarting":"Đang bắt đầu sửa lỗi.","fixApplying":"Đang áp dụng bản sửa lỗi.","fixRunning":"Đang sửa lỗi.","fixManifestDownload":"Đang tải xuống tệp kê khai sửa lỗi.{pct}","fixManifestInstall":"Đang áp dụng tệp kê khai (lua).","fixFilesDownload":"Đang tải xuống tệp sửa lỗi.{pct}","fixFilesApply":"Đang giải nén tệp sửa lỗi vào thư mục trò chơi.","fixDone":"Đã áp dụng bản sửa lỗi thành công!","fixFail":"Không thể áp dụng bản sửa lỗi.","fixCancelled":"Đã hủy sửa lỗi.","fixReverting":"Đang khôi phục bản sửa lỗi.","fixReverted":"Đã khôi phục bản sửa lỗi thành công.","fixRevertFail":"Không thể khôi phục bản sửa lỗi.","fixRyuuNote":"Dùng khóa Ryuu's Manifest của bạn và tính vào giới hạn hằng ngày của Ryuu, không phải của lua.tools.","noAnswer":"BetterLuaTools không phản hồi. Hãy kiểm tra xem ứng dụng đã mở chưa rồi thử lại.","dlcAdded":"Đã thêm DLC: {n}","dlcNotYet":"Nguồn chưa có DLC này.","dlcFix":"Hãy hoàn tác bản sửa lỗi trước, rồi cập nhật DLC.","dlcBusy":"Trò chơi này đang có thao tác khác. Hãy thử lại sau giây lát.","dlcFail":"Không thể cập nhật DLC.","included":"Đã có trong trò chơi gốc","dlcInstall":"Cài DLC","dlcInstallN":"Cài DLC ({n})","dlcList":"DLC của trò chơi này:","dlcIncluded":"Đã mở khóa","dlcOff":"Đang tắt","dlcMissing":"Còn thiếu","dlcCost":"Thao tác này dùng {n} lượt tải của hôm nay.","dlcConfirm":"Cài đặt","dlcAll":"Tất cả DLC đã được mở khóa.","dlcDownload":"Steam sẽ tải nội dung.","dlcNotInSource":"Nguồn không có: {names}","dlcLogin":"Trước tiên hãy đăng nhập tài khoản trong ứng dụng."}};
  var BPM_EN = BPM_LOCALES.en;
  function bpmResolveLocale(raw) {
    var s = String(raw || "").trim();
    if (!s) return "en";
    if (BPM_LOCALES[s]) return s;
    var low = s.toLowerCase();
    if (low === "pt-br") return "pt-BR";
    if (low === "pt-pt") return "pt";
    if (low === "zh-cn" || low === "zh-hans") return "zh-CN";
    if (low === "zh-tw" || low === "zh-hant") return "zh-TW";
    if (low === "es-419" || low === "latam") return "es";
    if (low === "nb" || low === "nb-no" || low === "no-no") return "no";
    if (low === "iw") return "he";
    for (var k in BPM_LOCALES) {
      if (Object.prototype.hasOwnProperty.call(BPM_LOCALES, k) && k.toLowerCase() === low) return k;
    }
    var base = low.split("-")[0];
    for (var k2 in BPM_LOCALES) {
      if (Object.prototype.hasOwnProperty.call(BPM_LOCALES, k2) && k2.toLowerCase() === base) return k2;
    }
    return "en";
  }
  function bpmCurrentLocale() {
    try {
      if (window.__LuaToolsSteamLang) return bpmResolveLocale(window.__LuaToolsSteamLang);
    } catch (_) {}
    try { return bpmResolveLocale(navigator.language || ""); } catch (_) { return "en"; }
  }
  var BPM_LANG = bpmCurrentLocale();
  var BPM_STRINGS = BPM_LOCALES[BPM_LANG] || BPM_EN;
  function T(key) {
    var s = BPM_STRINGS[key];
    if (s === undefined || s === null || s === "") s = BPM_EN[key];
    return s === undefined ? key : s;
  }
  function Tfmt(key, vars) {
    var s = T(key);
    if (vars) {
      for (var k in vars) {
        if (Object.prototype.hasOwnProperty.call(vars, k)) {
          s = s.replace(new RegExp("\\{" + k + "\\}", "g"), function () {
            return String(vars[k]);
          });
        }
      }
    }
    return s;
  }

  // ── LuaTools app bridge (CDP-injected polyfill -> CefInjectorService -> HTTP 6767) ──
  function parse(res) {
    return typeof res === "string" ? JSON.parse(res) : res;
  }
  // rpc() has its own timeout: the polyfill also times out, but this is the defense that guarantees
  // flow.busy / flow.starting / modals can never stay stuck if the backend dies (rejection after
  // timeoutMs, default 15 s; polls pass a shorter one).
  function rpc(method, args, timeoutMs) {
    return new Promise(function (resolve, reject) {
      var settled = false;
      var timer = setTimeout(function () {
        if (settled) return;
        settled = true;
        reject(new Error("timeout: " + method));
      }, timeoutMs || 15000);
      function wrap(fn) {
        return function (v) {
          if (settled) return;
          settled = true;
          clearTimeout(timer);
          fn(v);
        };
      }
      try {
        if (
          !window.Millennium ||
          typeof window.Millennium.callServerMethod !== "function"
        ) {
          wrap(reject)(new Error("LuaTools bridge unavailable"));
          return;
        }
        Promise.resolve(
          window.Millennium.callServerMethod("luatools", method, args || {}),
        ).then(wrap(resolve), wrap(reject));
      } catch (err) {
        wrap(reject)(err);
      }
    });
  }

  // ── Styles (button look comes from cloned Steam controls; modals + focus fallback here) ──
  function ensureStyle() {
    if (document.getElementById(STYLE_ID)) return;
    var style = document.createElement("style");
    style.id = STYLE_ID;
    style.textContent = [
      "/* LuaTools BPM mod: library game page row + modals */",
      "#" + ROW_ID + " { display: flex; flex-direction: column; gap: 8px; width: 100%; margin-top: 8px; }",
      "#" + ROW_ID + " .ltbpm-wrap { width: 100%; }",
      "#" + ROW_ID + " .ltbpm-btn { width: 100% !important; min-height: 38px !important; height: auto !important; align-self: stretch; padding: 0 10px !important; box-sizing: border-box; cursor: pointer; }",
      "#" + ROW_ID + " .ltbpm-label { font-size: 13px !important; line-height: 1.15; white-space: normal; overflow-wrap: anywhere; }",
      "#" + ROW_ID + " .ltbpm-btn.gpfocus, #" + ROW_ID + " .ltbpm-btn:focus { outline: 3px solid #fff !important; outline-offset: 2px; box-shadow: 0 0 18px rgba(255,255,255,.35); }",
      "." + DESK_CLASS + " { width: auto !important; min-width: 32px; height: 32px; box-sizing: border-box; padding: 0 10px; margin: 0 10px 0 0 !important; display: flex; align-items: center; justify-content: center; gap: 7px; flex: 0 0 auto; border-radius: 4px; background: rgba(172,178,201,.14); color: #dcdedf; font-family: 'Motiva Sans', Arial, sans-serif; font-size: 13px; line-height: 1; white-space: nowrap; cursor: pointer; user-select: none; outline: none; }",
      "." + DESK_CLASS + ":hover { background: rgba(172,178,201,.3); color: #fff; }",
      "." + DESK_CLASS + ":focus-visible { box-shadow: 0 0 0 2px #fff; }",
      "." + DESK_CLASS + " svg { width: 16px !important; height: 16px !important; margin: 0 !important; fill: currentColor; flex: 0 0 auto; }",
      "." + DESK_CLASS + ".ltbpm-compact { padding: 0; width: 32px !important; }",
      "." + DESK_CLASS + ".ltbpm-compact span { display: none; }",
      ".ltbpm-modal-overlay { position: fixed; inset: 0; z-index: 200000; display: flex; align-items: center; justify-content: center; background: rgba(0,0,0,.72); font-family: 'Motiva Sans', Arial, sans-serif; }",
      ".ltbpm-modal { width: 480px; max-width: calc(100vw - 64px); box-sizing: border-box; background: #1b2838; color: #fff; border: 1px solid #34495e; border-radius: 14px; padding: 28px 30px; max-height: calc(100vh - 48px); display: flex; flex-direction: column; box-shadow: 0 24px 80px rgba(0,0,0,.75); text-align: center; }",
      ".ltbpm-modal-title { font-size: 22px; font-weight: 700; margin-bottom: 12px; }",
      ".ltbpm-modal-msg { font-size: 16px; line-height: 1.55; color: #c6d4df; margin-bottom: 24px; white-space: pre-line; overflow-wrap: anywhere; min-height: 48px; flex: 0 1 auto; overflow-y: auto; }",
      ".ltbpm-modal-row { display: flex; flex-direction: row; flex-wrap: wrap; gap: 12px; justify-content: center; flex: 0 1 auto; min-height: 58px; padding: 6px; overflow-y: auto; }",
      ".ltbpm-modal-btn { flex: 1 1 130px; max-width: 220px; min-width: 120px; min-height: 46px; line-height: 1.2; text-align: center; display: flex; align-items: center; justify-content: center; padding: 6px 10px; box-sizing: border-box; border-radius: 6px; background: linear-gradient(90deg, #3d4450 0%, #4a5361 100%); color: #fff; font-size: 15px; font-weight: 700; cursor: pointer; user-select: none; outline: none; white-space: normal; overflow-wrap: anywhere; }",
      // Arabic and Hebrew: each line takes its own direction, so punctuation lands on the right side.
      ".ltbpm-modal-title, .ltbpm-modal-msg, .ltbpm-modal-btn, #" + ROW_ID + " .ltbpm-label { unicode-bidi: plaintext; }",
      ".ltbpm-stacked { flex-direction: column; flex-wrap: nowrap; justify-content: flex-start; }",
      ".ltbpm-stacked .ltbpm-modal-btn { flex: 0 0 auto; width: 100%; max-width: none; height: auto; min-height: 46px; padding: 8px 12px; white-space: normal; overflow-wrap: anywhere; line-height: 1.25; }",
      ".ltbpm-modal-btn.ltbpm-primary { background: linear-gradient(90deg, #1a6fb5 0%, #2a8ad8 100%); }",
      ".ltbpm-modal-btn.ltbpm-danger { background: linear-gradient(90deg, #8a3434 0%, #b04545 100%); }",
      ".ltbpm-modal-btn:focus, .ltbpm-modal-btn.gpfocus { box-shadow: 0 0 0 3px #fff, 0 0 18px rgba(255,255,255,.45); }",
    ].join("\n");
    (document.head || document.documentElement).appendChild(style);
  }

  // ── React fiber / Steam GamepadUI navigation helpers ──
  function fiberOf(el) {
    if (!el) return null;
    var keys = Object.keys(el);
    for (var i = 0; i < keys.length; i++) {
      if (keys[i].indexOf("__reactFiber") === 0) return el[keys[i]];
    }
    return null;
  }

  function navNodeOf(el) {
    for (var f = fiberOf(el); f; f = f.return) {
      var p = f.memoizedProps;
      if (
        f.tag === 10 &&
        p &&
        p.value &&
        p.value.m_Parent !== undefined &&
        Array.isArray(p.value.m_rgChildren) &&
        p.value.m_Tree
      ) {
        return p.value;
      }
    }
    return null;
  }

  function overviewOf(el) {
    for (var f = fiberOf(el); f; f = f.return) {
      var p = f.memoizedProps;
      if (p && p.overview && typeof p.overview.appid === "number") {
        return p.overview;
      }
    }
    return null;
  }

  function dummyRing() {
    return {
      OnFocus: function () {},
      OnBlur: function () {},
      OnFocusChange: function () {},
      OnForceMeasureFocusRing: function () {},
    };
  }

  function addFocusClasses(el) {
    el.addEventListener("focus", function () {
      el.classList.add("gpfocus");
    });
    el.addEventListener("blur", function () {
      el.classList.remove("gpfocus");
    });
  }

  // Controller A / Enter arrives as a "vgp_onok" CustomEvent on the focused element in Steam's
  // GamepadUI (the native Focusable component wires onActivate to that event + onClick). We
  // wire the same event on our hand-built nav nodes; mouse click and Enter/Space are fallbacks.
  function bindActivation(el, handler) {
    var last = 0;
    function fire(ev) {
      if (ev) {
        try {
          ev.preventDefault();
        } catch (_) {}
        try {
          ev.stopPropagation();
        } catch (_) {}
      }
      var now = Date.now();
      if (now - last < 300) return;
      try {
        // false = ignored on purpose, so it must not swallow the next real press.
        if (handler(ev) !== false) last = now;
      } catch (err) {
        last = now;
        log("action error: " + err);
      }
    }
    el.addEventListener("vgp_onok", fire);
    el.addEventListener("click", fire);
    el.addEventListener("keydown", function (ev) {
      if (ev.key === "Enter" || ev.key === " " || ev.key === "Spacebar") fire(ev);
    });
  }

  // Find the game page's primary action button ("Jogar"/"Play"/"Instalar"/"Comprar"/...).
  // Language-independent signals: the nav node has autoFocus:true and a React ancestor carries
  // overview.appid; a small word list is only the fallback.
  var PRIMARY_WORDS = [
    "jogar",
    "play",
    "instalar",
    "install",
    "comprar",
    "buy",
    "adicionar ao carrinho",
    "add to cart",
    "играть",
    "установить",
    "купить",
    "spielen",
    "kaufen",
    "jouer",
    "acheter",
    "jugar",
    "comprar",
    "gioca",
    "acquista",
    "graj",
    "kup",
    "zagraj",
    "kup",
    "oyna",
    "satın al",
    "开始游戏",
    "安装",
    "购买",
    "プレイ",
    "インストール",
    "購入",
    "플레이",
    "설치",
    "구매",
    "chơi",
    "cài đặt",
    "mua",
    "spela",
    "köp",
    "starta",
    "pelaa",
    "osta",
    "spustit",
    "koupit",
    "nainstalovat",
    "spil",
    "køb",
    "kjøp",
    "istal",
  ];
  function findPlayTarget() {
    var els = document.querySelectorAll('[role="button"], button');
    var fallback = null;
    for (var i = 0; i < els.length; i++) {
      var el = els[i];
      if (!el.children || !el.children.length) continue;
      var r = el.getBoundingClientRect();
      if (r.width < 60 || r.height < 24) continue;
      var node = navNodeOf(el);
      if (!node) continue;
      var ov = overviewOf(el);
      if (!ov) continue;
      var txt = (el.innerText || "").replace(/\s+/g, " ").trim().toLowerCase();
      var props = node.m_Properties || {};
      if (props.autoFocus) return { btn: el, node: node, overview: ov };
      if (!fallback && PRIMARY_WORDS.indexOf(txt) >= 0) {
        fallback = { btn: el, node: node, overview: ov };
      }
    }
    if (fallback) return fallback;
    // Last resort: any focusable button carrying overview (first in DOM order).
    for (var j = 0; j < els.length; j++) {
      var el2 = els[j];
      if (!el2.children || !el2.children.length) continue;
      var node2 = navNodeOf(el2);
      if (!node2) continue;
      var ov2 = overviewOf(el2);
      if (ov2) return { btn: el2, node: node2, overview: ov2 };
    }
    return fallback;
  }

  // The nav node of the primary button is a leaf; its parent is the button wrapper and the
  // grandparent is the column that holds the Play/Install/Buy button. We mount our buttons as
  // extra nav children of that column (so d-pad Down/Up reaches them) and append our DOM row
  // right after the native button block.
  function getPlayParent(node) {
    if (!node) return null;
    var p1 = node.m_Parent;
    var p2 = p1 && p1.m_Parent;
    if (p2 && p2.m_element) return { parent: p2, wrapEl: p1.m_element };
    if (p1 && p1.m_element) return { parent: p1, wrapEl: p1.m_element };
    return null;
  }

  function rememberPlayTarget(target) {
    state.lastTree = target.node.m_Tree;
    state.lastRootEl = target.node.m_Tree.m_Root
      ? target.node.m_Tree.m_Root.m_element
      : null;
    state.navCtor = Object.getPrototypeOf(target.node).constructor;
    state.lastPlayBtn = target.btn;
    state.overview = target.overview;
  }

  function unmountNodes(nodes) {
    if (!nodes) return;
    for (var i = nodes.length - 1; i >= 0; i--) {
      try {
        nodes[i].OnUnmount();
      } catch (_) {}
    }
  }

  function clearFocusMarks() {
    // Only our row: clearing `.gpfocus` on modal buttons here dropped the keyboard/controller focus
    // ring of the dialog when a background row remount happened.
    try {
      var els = document.querySelectorAll("#" + ROW_ID + " .gpfocus");
      for (var i = 0; i < els.length; i++) els[i].classList.remove("gpfocus");
    } catch (_) {}
  }

  function cleanupRow() {
    unmountNodes(state.rowNodes);
    state.rowNodes = [];
    if (DESKTOP) removeDesktopButtons(null);
    clearFocusMarks();
    if (state.rowEl) {
      try {
        state.rowEl.remove();
      } catch (_) {}
    }
    state.rowEl = null;
  }

  function makeRowButton(kind, label) {
    if (!state.nativeWrap || !state.playBtn) return null;
    var wrap = state.nativeWrap.cloneNode(true);
    wrap.classList.add("ltbpm-wrap");
    wrap.removeAttribute("id");
    // Native focus classes are copied by cloneNode when the primary button happens to be focused;
    // remove them from the clone (wrap + descendants) so our own focus class is the only indicator.
    var focusEls = [wrap].concat(
      Array.prototype.slice.call(wrap.querySelectorAll("*")),
    );
    focusEls.forEach(function (node) {
      if (node.classList) {
        node.classList.remove("gpfocus", "gpfocuswithin", "active-focus");
      }
    });
    // Some primary buttons (e.g. Buy with price badges) have extra elements; keep only the
    // first clickable button + our label so the clone is a clean one-line button.
    var btns = wrap.querySelectorAll('[role="button"], button');
    var btn = btns[0] || null;
    if (!btn) return null;
    // Remove any sibling blocks inside the wrapper that are not the button (price labels etc.).
    var wrapperChildren = wrap.children;
    for (var w = wrapperChildren.length - 1; w >= 0; w--) {
      if (wrapperChildren[w] !== btn && !wrapperChildren[w].contains(btn)) {
        wrapperChildren[w].remove();
      }
    }
    // If the button is nested deeper than the cloned wrapper, hoist it so the wrapper has a
    // single child and the width overrides apply predictably.
    if (btn.parentElement !== wrap) {
      // Removing an ancestor does not detach the button from that ancestor.
      // Move the button first so nested native wrappers cannot loop forever.
      var buttonBranch = btn;
      while (buttonBranch.parentElement && buttonBranch.parentElement !== wrap) {
        buttonBranch = buttonBranch.parentElement;
      }
      wrap.appendChild(btn);
      if (buttonBranch !== btn && buttonBranch.parentElement === wrap) {
        buttonBranch.remove();
      }
    }
    var svgs = btn.querySelectorAll("svg");
    for (var i = 0; i < svgs.length; i++) svgs[i].remove();
    btn.removeAttribute("id");
    btn.classList.add("ltbpm-btn", "ltbpm-" + kind);
    btn.setAttribute("tabindex", "0");
    btn.setAttribute("aria-label", label);
    btn.title = label;
    btn.setAttribute("data-ltbpm-kind", kind);
    var labelEl = null;
    for (var j = 0; j < btn.children.length; j++) {
      if (btn.children[j].tagName === "DIV") {
        labelEl = btn.children[j];
        break;
      }
    }
    // Drop any extra non-label children so only the text remains.
    for (var c = btn.children.length - 1; c >= 0; c--) {
      if (labelEl && btn.children[c] !== labelEl) btn.children[c].remove();
    }
    if (!labelEl) {
      // No DIV label in the native button (e.g. a <span>): drop the other children so the native
      // text does not stay duplicated next to our label.
      while (btn.firstChild) btn.removeChild(btn.firstChild);
      labelEl = document.createElement("div");
      btn.appendChild(labelEl);
    }
    labelEl.className = labelEl.className || "";
    labelEl.classList.add("ltbpm-label");
    labelEl.textContent = label;
    return { wrap: wrap, btn: btn };
  }

  function mountRow() {
    if (state.destroyed) return; // a late answer after destroy must not bring the row back
    // The row is remounted whenever presence or the fixes list changes; remember which of our
    // buttons held controller focus so the focus can be put back on the same button kind.
    var focusedKind = null;
    try {
      var ae = document.activeElement;
      if (ae && state.rowEl && state.rowEl.contains(ae)) {
        focusedKind = ae.getAttribute("data-ltbpm-kind");
      }
    } catch (_) {}
    cleanupRow();
    if (!state.appid || !state.playNode) return;
    // Presence not known yet: wait for HasLuaToolsForApp instead of guessing "Add" on a managed game.
    // If it keeps failing, show the actions that do not depend on it rather than nothing at all.
    var unknown = state.added === null || state.added === undefined;
    if (unknown && !(state.presenceFails >= 3)) return;
    ensureStyle();
    var target = getPlayParent(state.playNode);
    if (!target || !target.parent.m_element || !state.playBtn || !state.playBtn.isConnected) return;
    state.playParent = target.parent;
    state.nativeWrap = target.wrapEl;

    var specs = [];
    if (unknown) {
      // neither Add nor Remove: either could be the wrong one
    } else if (state.added) {
      specs.push({
        kind: "remove",
        label: T("remove"),
        handler: function () {
          onRemoveClick(state.appid);
        },
      });
    } else if (state.includedIn) {
      // A state, not an action: it keeps the "add" place so the controller focus has somewhere to stay.
      specs.push({ kind: "add", label: T("included"), disabled: true, handler: function () {} });
    } else {
      specs.push({
        kind: "add",
        label: T("add"),
        handler: function () {
          onAddClick(state.appid);
        },
      });
    }
    if (!unknown && dlcToInstall()) {
      specs.push({
        kind: "dlc",
        label: dlcButtonLabel(),
        handler: function () {
          onDlcClick(state.appid);
        },
      });
    }
    // LuaTools fixes ("Correções": Denuvo / Online-Fix / Rockstar / generic) for this appid.
    if (state.fixes && state.fixes.length > 0) {
      specs.push({
        kind: "fix",
        label: fixButtonLabel(),
        handler: function () {
          onFixClick();
        },
      });
    }
    specs.push({
      kind: "restart",
      label: T("restart"),
      handler: function () {
        onRestartClick(state.appid);
      },
    });

    var rowEl = document.createElement("div");
    rowEl.id = ROW_ID;
    var items = [];
    for (var i = 0; i < specs.length; i++) {
      var parts = makeRowButton(specs[i].kind, specs[i].label);
      if (specs[i].disabled) {
        parts.btn.setAttribute("aria-disabled", "true");
        parts.btn.style.opacity = "0.6";
      }
      if (!parts) continue;
      rowEl.appendChild(parts.wrap);
      items.push({
        kind: specs[i].kind,
        btn: parts.btn,
        wrap: parts.wrap,
        handler: specs[i].handler,
      });
    }
    if (!items.length) return;
    target.parent.m_element.appendChild(rowEl);

    var tree = state.playNode.m_Tree;
    var Ctor = Object.getPrototypeOf(state.playNode).constructor;
    // The native parent may use a horizontal layout. Give the vertical DOM row its own
    // navigation container so Up/Down can move between its child buttons.
    var rowNode;
    try {
      rowNode = new Ctor(tree, target.parent, dummyRing());
      rowNode.SetProperties({ layout: 1, actionDescriptionMap: {} });
      rowNode.OnMount(rowEl);
      state.rowNodes.push(rowNode);
    } catch (err) {
      log("row nav mount failed: " + err);
      rowEl.remove();
      return;
    }
    for (var j = 0; j < items.length; j++) {
      (function (item) {
        addFocusClasses(item.btn);
        bindActivation(item.btn, function () {
          item.handler();
        });
        try {
          var node = new Ctor(tree, rowNode, dummyRing());
          node.SetProperties({
            layout: 0,
            focusable: true,
            noFocusRing: true,
            actionDescriptionMap: {},
          });
          node.OnMount(item.btn);
          state.rowNodes.push(node);
        } catch (err) {
          log("nav node mount failed: " + err);
        }
      })(items[j]);
    }
    state.rowEl = rowEl;
    state.rowSig = rowSigForCurrent();
    if (focusedKind) {
      try {
        // The focused action can be gone (fix list emptied, Add became Remove): stay in the row
        // instead of leaving the controller on nothing.
        var again =
          rowEl.querySelector('[data-ltbpm-kind="' + focusedKind + '"]') || items[0].btn;
        if (again && again.focus) again.focus();
      } catch (_) {}
    }
    log(
      "row mounted (" +
        (state.added ? "manage" : "add") +
        ") for appid " +
        state.appid,
    );
  }

  // ── Modal dialogs (controller-navigable through the same Steam nav tree) ──
  function makeModalButton(label, kind) {
    var btn = document.createElement("div");
    btn.setAttribute("role", "button");
    btn.setAttribute("tabindex", "0");
    btn.className = "ltbpm-modal-btn" + (kind ? " ltbpm-" + kind : "");
    btn.textContent = label;
    return btn;
  }

  // Focus goes back to the button that opened the dialog; the native button is the fallback.
  function restorePlayFocus() {
    var kind = state.openerKind;
    var openerApp = state.openerAppId;
    var openerEl = state.openerEl;
    state.openerKind = null;
    state.openerEl = null;
    if (kind && openerApp === state.appid) {
      // The desktop bar exists twice, so the very button is preferred over one of the same kind.
      var own =
        openerEl && openerEl.isConnected
          ? openerEl
          : document.querySelector(
              "#" + ROW_ID + ' [data-ltbpm-kind="' + kind + '"], .' + DESK_CLASS + '[data-ltbpm-kind="' + kind + '"]',
            );
      if (own) {
        try {
          own.focus();
          return;
        } catch (_) {}
      }
    }
    // "Update DLCs" goes away once used: stay among our own buttons.
    if (kind === "dlc" && openerApp === state.appid) {
      var other = state.rowEl
        ? state.rowEl.querySelector("[data-ltbpm-kind]")
        : document.querySelector("." + DESK_CLASS);
      if (other) {
        try {
          other.focus();
          return;
        } catch (_) {}
      }
    }
    var b =
      state.playBtn && state.playBtn.isConnected
        ? state.playBtn
        : state.lastPlayBtn && state.lastPlayBtn.isConnected
          ? state.lastPlayBtn
          : null;
    if (b) {
      try {
        b.focus();
      } catch (_) {}
    }
  }

  function rememberOpener(btn) {
    state.openerKind = btn.getAttribute("data-ltbpm-kind");
    state.openerAppId = state.appid;
    state.openerEl = btn;
  }

  function closeModal(restoreFocus) {
    var m = state.modal;
    if (!m) return;
    m.closed = true;
    state.modal = null;
    clearFocusMarks();
    unmountNodes(m.nodes);
    unmountNodes([m.rowNode]);
    if (m.overlay && m.overlay.parentElement) {
      try {
        m.overlay.remove();
      } catch (_) {}
    }
    if (restoreFocus) restorePlayFocus();
  }

  function openModal(opts) {
    if (!document.body || state.destroyed) return null;
    try {
      // Dialogs that follow one another keep the button that started the chain.
      var opener = document.activeElement;
      if (opener && opener.matches && opener.matches("#" + ROW_ID + " [data-ltbpm-kind], ." + DESK_CLASS)) {
        rememberOpener(opener);
      }
    } catch (_) {}
    closeModal(false);
    ensureStyle();
    opts = opts || {};

    var overlay = document.createElement("div");
    overlay.className = "ltbpm-modal-overlay";
    var dialog = document.createElement("div");
    dialog.className = "ltbpm-modal";
    var titleEl = document.createElement("div");
    titleEl.className = "ltbpm-modal-title";
    titleEl.textContent = opts.title || "BetterLuaTools";
    var msgEl = document.createElement("div");
    msgEl.className = "ltbpm-modal-msg";
    msgEl.textContent = opts.message || "";
    var rowEl = document.createElement("div");
    // Long labels (one per fix) go one below the other, so none is cut off; Up/Down moves between them.
    rowEl.className = "ltbpm-modal-row" + (opts.stacked ? " ltbpm-stacked" : "");

    var tree = (state.playNode && state.playNode.m_Tree) || state.lastTree;
    var Ctor =
      state.navCtor ||
      (state.playNode ? Object.getPrototypeOf(state.playNode).constructor : null);
    var host = (tree && tree.m_Root && tree.m_Root.m_element) || state.lastRootEl;

    dialog.appendChild(titleEl);
    dialog.appendChild(msgEl);
    dialog.appendChild(rowEl);
    overlay.appendChild(dialog);
    // Mount inside the GamepadUI root element, not <body>: raw vgp_onbuttondown events must bubble
    // through #GamepadUI_Full_Root's nav handler so Steam maps A/B/d-pad into vgp_onok /
    // vgp_oncancel / vgp_ondirection for our modal buttons.
    (host || document.body).appendChild(overlay);

    var modalState = {
      overlay: overlay,
      dialog: dialog,
      titleEl: titleEl,
      msgEl: msgEl,
      rowEl: rowEl,
      rowNode: null,
      nodes: [],
      btns: [],
      closed: false,
      openedAt: Date.now(),
      guardUntil: Date.now() + 350,
      defaultBtn: null,
      tree: tree,
      Ctor: Ctor,
      onCancel: typeof opts.onCancel === "function" ? opts.onCancel : null,
    };

    // Navigation container node for the button row.
    try {
      if (tree && tree.m_Root && Ctor) {
        var rowNode = new Ctor(tree, tree.m_Root, dummyRing());
        rowNode.SetProperties({ layout: opts.stacked ? 1 : 0, actionDescriptionMap: {} });
        rowNode.OnMount(rowEl);
        modalState.rowNode = rowNode;
      }
    } catch (err) {
      log("modal nav mount failed: " + err);
    }

    modalState.setMessage = function (text) {
      msgEl.textContent = String(text == null ? "" : text);
    };

    modalState.focusDefault = function () {
      if (state.modal !== modalState || modalState.closed) return;
      if (overlay.contains(document.activeElement)) return;
      var b = modalState.defaultBtn || modalState.btns[0];
      if (b && b.isConnected) {
        try {
          b.focus();
        } catch (_) {}
      }
    };

    modalState.close = function (restore) {
      if (modalState.closed) return;
      modalState.closed = true;
      closeModal(restore);
    };

    modalState.cancel = function () {
      if (modalState.closed) return;
      if (Date.now() < modalState.guardUntil) return;
      modalState.closed = true;
      var cb = modalState.onCancel;
      closeModal(true);
      if (cb) {
        try {
          cb();
        } catch (err) {
          log("modal cancel error: " + err);
        }
      }
    };

    (opts.buttons || []).forEach(function (spec) {
      var b = makeModalButton(spec.label, spec.kind);
      addFocusClasses(b);
      bindActivation(b, function () {
        // Guard against the Enter/A key-up (or a follow-up synthetic click) that opened this
        // modal landing on the freshly focused default button and instantly dismissing it.
        if (modalState.closed || Date.now() < modalState.guardUntil) return false;
        if (spec.stay) {
          if (spec.action) spec.action(b);
          return;
        }
        modalState.closed = true;
        var hasAction = typeof spec.action === "function";
        closeModal(!hasAction);
        if (hasAction) {
          try {
            spec.action();
          } catch (err) {
            log("modal action error: " + err);
          }
          // The action answers later (or never opens anything): do not leave the controller on nothing.
          if (!state.modal) restorePlayFocus();
        }
      });
      b.addEventListener("vgp_oncancel", function (ev) {
        try {
          ev.preventDefault();
          ev.stopPropagation();
        } catch (_) {}
        modalState.cancel();
      });
      rowEl.appendChild(b);
      modalState.btns.push(b);
      if (modalState.rowNode && Ctor) {
        try {
          var n = new Ctor(tree, rowNode, dummyRing());
          n.SetProperties({
            layout: 0,
            focusable: true,
            noFocusRing: true,
            actionDescriptionMap: {},
          });
          n.OnMount(b);
          modalState.nodes.push(n);
        } catch (err) {
          log("modal button nav mount failed: " + err);
        }
      }
    });

    var idx = typeof opts.defaultIndex === "number" ? opts.defaultIndex : 0;
    modalState.defaultBtn = modalState.btns[idx] || modalState.btns[0] || null;
    state.modal = modalState;
    // Focus synchronously: CEF throttles timers in this hidden-by-CEF view (setTimeout(80) can
    // take a full second), but DOM focus works immediately.
    modalState.focusDefault();
    setTimeout(function () {
      modalState.focusDefault();
    }, 400);
    overlay.addEventListener("keydown", function (ev) {
      if (ev.key === "Escape") {
        ev.preventDefault();
        ev.stopPropagation();
        modalState.cancel();
      }
    });
    return modalState;
  }

  // Internal reasons ("timeout: StartLuaToolsAdd") tell the user nothing: say what to do, in their
  // language. A bare "request failed" adds nothing to the sentence above it.
  function plainMessage(message) {
    return String(message)
      .replace(/\(?(?:timeout: [\w.]+|LuaTools did not respond|LuaTools bridge unavailable|status (?:timeout|unavailable)|invalid status)\)?/, function () {
        return T("noAnswer");
      })
      .replace(/\n\(?(?:request failed|cancel failed)\)?$/i, "");
  }

  function openAlert(message) {
    openModal({
      title: "BetterLuaTools",
      message: plainMessage(message),
      defaultIndex: 0,
      buttons: [{ label: T("ok"), kind: "primary" }],
    });
  }

  function ensureModalFocus() {
    var m = state.modal;
    if (!m || m.closed) return;
    if (m.overlay && m.overlay.contains(document.activeElement)) return;
    if (typeof m.focusDefault === "function") m.focusDefault();
  }

  // ── Restart / remove actions ──
  // Adding a lua while Steam is running hot-reloads the license but Steam's library overview and
  // installer state only settle after a client restart (fresh appinfo + overview). So instead of
  // trying to install right after the add, we restart Steam back into Big Picture and the injector
  // opens the game's page automatically, with the native Install/Play button focused.
  function restartSteamBigPicture(appid) {
    rpc("RestartSteamBigPicture", { appid: appid || 0 }).then(
      function (res) {
        var p = parse(res);
        if (!p || p.success !== true) {
          throw new Error((p && p.error) || "request failed");
        }
      },
      function (err) {
        openAlert(
          T("restartFail") +
            (err && err.message ? "\n(" + err.message + ")" : ""),
        );
      },
    ).catch(function (err) {
      openAlert(
        T("restartFail") + (err && err.message ? "\n(" + err.message + ")" : ""),
      );
    });
  }

  function onRestartClick(appid) {
    openModal({
      title: "BetterLuaTools",
      message: appid ? T("restartOpenMsg") : T("restartMsg"),
      defaultIndex: 0,
      buttons: [
        { label: T("cancel") },
        {
          label: T("restartBtn"),
          kind: "primary",
          action: function () {
            restartSteamBigPicture(appid);
          },
        },
      ],
    });
  }

  // Steam's own uninstall command. It is only in the window that opened this one.
  function steamInstalls() {
    try {
      var has = function (w) {
        return !!(w && w.SteamClient && w.SteamClient.Installs && typeof w.SteamClient.Installs.OpenUninstallWizard === "function");
      };
      return has(window) ? window.SteamClient.Installs : has(window.opener) ? window.opener.SteamClient.Installs : null;
    } catch (_) {
      return null;
    }
  }

  function onRemoveClick(appid, isTargetCurrent) {
    var flow = state.removeFlow;
    if (flow) {
      // One at a time. The same game's may have been hidden: show it again.
      if (flow.appid === appid && !flow.asking) flow.modal = openUninstalling();
      return;
    }
    flow = { appid: appid, asking: true };
    state.removeFlow = flow;
    function ask(installed) {
      state.removeFlow = null;
      if (state.destroyed || state.appid !== appid || (isTargetCurrent && !isTargetCurrent())) return;
      var uninstall = installed === true && !!steamInstalls();
      openModal({
        title: "BetterLuaTools",
        message: T(uninstall ? "uninstallMsg" : "removeMsg"),
        defaultIndex: 0,
        buttons: [
          { label: T("cancel") },
          {
            label: T(uninstall ? "uninstallBtn" : "removeBtn"),
            kind: "danger",
            action: function () {
              if (uninstall) uninstallThenRemove(appid);
              else removeLua(appid, "removedMsg");
            },
          },
        ],
      });
    }
    // Asked now: the game may have been installed or uninstalled since the page opened.
    rpc("HasLuaToolsForApp", { appid: appid }, 3000).then(
      function (res) {
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        ask(!!p && p.installed === true);
      },
      function () {
        ask(false);
      },
    );
  }

  function openUninstalling() {
    return openModal({
      title: "BetterLuaTools",
      message: T("uninstalling"),
      defaultIndex: 0,
      buttons: [{ label: T("hide") }],
    });
  }

  // Steam uninstalls first, and the lua goes only when the game is gone: if Steam cannot do it (the game is
  // open), everything stays as it was.
  function uninstallThenRemove(appid) {
    var installs = steamInstalls();
    var flow = { appid: appid, modal: openUninstalling() };
    var ends = Date.now() + UNINSTALL_WAIT_MS;
    var refused = false;
    var gone = 0;
    var watch = null;
    state.removeFlow = flow;
    function finish() {
      if (state.removeFlow === flow) state.removeFlow = null;
      try {
        if (watch && typeof watch.unregister === "function") watch.unregister();
      } catch (_) {}
      if (flow.modal && !flow.modal.closed && state.modal === flow.modal) flow.modal.close(false);
    }
    function check() {
      if (state.destroyed) {
        finish();
        return;
      }
      rpc("HasLuaToolsForApp", { appid: appid }, 5000)
        .then(
          function (res) {
            return parse(res);
          },
        )
        .catch(function () {
          return null;
        })
        .then(function (p) {
          // Twice: one answer can come while Steam is still writing the game's manifest.
          gone = p && p.installed === false ? gone + 1 : 0;
          if (gone > 1) {
            finish();
            removeLua(appid, "uninstalledMsg");
          } else if (!gone && (refused || Date.now() > ends)) {
            finish();
            openAlert(T("uninstallFail"));
          } else {
            setTimeout(check, 1000);
          }
        });
    }
    try {
      watch = installs.RegisterForShowFailedUninstall(function (id) {
        if (Number(id) === appid) refused = true;
      });
    } catch (_) {}
    try {
      installs.OpenUninstallWizard([appid], "0", true);
    } catch (_) {
      refused = true;
    }
    setTimeout(check, 1000);
  }

  function removeLua(appid, doneKey) {
    rpc("DeleteLuaToolsForApp", { appid: appid }).then(
      function (res) {
        var p = parse(res);
        if (!p || p.success !== true) {
          throw new Error((p && p.error) || "request failed");
        }
        if (state.appid === appid) {
          cancelPresenceCheck();
          state.added = false;
          clearDlc();
          askDlc(appid);
          state.lastPresenceAt = Date.now();
          if (DESKTOP) {
            mountDesktopButtons(findDesktopSlots());
          } else if (state.playNode && state.playBtn && state.playBtn.isConnected) {
            mountRow();
          } else {
            cleanupRow();
          }
        }
        // Hot-remove: the lua is deleted and BetterSteamTools drops the license live, so no restart is
        // needed (the old dialog told the user to restart to apply).
        openAlert(T(doneKey));
      },
    ).catch(function (err) {
      openAlert(
        T("removeFail") +
          (err && err.message ? "\n(" + err.message + ")" : ""),
      );
    });
  }

  // ── Fixes (LuaTools "Correções": Denuvo / Online-Fix / Rockstar / generic) ──
  // The desktop app's Fixes tab data comes from GET /api/denuvo/fixes?appid=. The patched backend
  // exposes the same list per appid (/fixes/{appid}) plus apply/status/cancel/revert through the
  // shared DownloadQueue + ManifestJobFactory, and the button below lets the whole flow run from the
  // game's main page in Big Picture with the controller.
  var FIXES_REFRESH_MS = 15000;
  // Big games on a slow disk take a while to be deleted.
  var UNINSTALL_WAIT_MS = 180000;
  var FIX_POLL_MS = 700;

  function rowSigForCurrent() {
    var fx = state.fixes || [];
    // "?" = presence not known yet: mountRow is held back until HasLuaToolsForApp answers, instead
    // of mounting an optimistic Add row that is remounted 2-3 times within a second.
    var sig = state.added === null || state.added === undefined ? "?" : state.added ? "1" : "0";
    if (dlcToInstall()) sig += "|D" + dlcToInstall() + "/" + dlcMissingCount();
    if (state.includedIn) sig += "|I";
    for (var i = 0; i < fx.length; i++) {
      var f = fx[i];
      sig += "|" + f.id + (f.applied ? "A" : "N") + (f.active && f.active.status === "running" ? "R" : "");
    }
    return sig;
  }

  function applyFixesPayload(appid, p) {
    if (state.appid !== appid) return false;
    // Only accept a well-formed successful payload: a transient backend error / bad JSON must keep
    // the cached list (clearing it made the "Corrigir via LuaTools" button vanish for 15 s).
    if (!p || p.success !== true || !Array.isArray(p.fixes)) return false;
    state.fixes = p.fixes;
    state.fixInstalled = !!p.installed;
    state.fixAppId = appid;
    state.fixLoadedAt = Date.now();
    if (p.name && !(state.overview && state.overview.display_name)) state.gameName = p.name;
    if (DESKTOP) {
      mountDesktopButtons(findDesktopSlots());
      return true;
    }
    // Re-mount the row only when the button set/state actually changed (avoids stealing focus). While
    // the presence is unknown mountRow itself decides whether the row still waits for it.
    if (
      state.playNode &&
      state.playBtn &&
      state.playBtn.isConnected &&
      !(state.addFlow && state.addFlow.appid === appid) &&
      state.rowSig !== rowSigForCurrent()
    ) {
      mountRow();
    }
    return true;
  }

  function loadFixes(appid, force) {
    if (appid >= SHORTCUT_IDS) return; // no provider knows these
    var now = Date.now();
    if (!force && state.fixAppId === appid && now - state.fixLoadedAt < FIXES_REFRESH_MS) return;
    state.fixAppId = appid;
    state.fixLoadedAt = now;
    function retrySoon() {
      // Failed / timed out: retry in ~3 s instead of waiting the full refresh interval.
      if (state.fixAppId === appid) state.fixLoadedAt = Date.now() - FIXES_REFRESH_MS + 3000;
    }
    rpc("GetGameFixes", { appid: appid }, 8000).then(
      function (res) {
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (state.appid === appid && !(p && p.success === true)) retrySoon();
        applyFixesPayload(appid, p); // ignores invalid payloads, keeping the cache
        // One provider has not answered yet, so its fixes are missing from this list.
        if (state.appid === appid && p && p.partial === true) retrySoon();
      },
      retrySoon,
    );
  }

  function fixTagNames(f) {
    var names = [];
    var tags = (f && f.tags) || [];
    for (var i = 0; i < tags.length; i++) {
      if (tags[i] && tags[i].name) names.push(String(tags[i].name));
    }
    return names.join(" + ");
  }

  // Provider prefix so the fix buttons/details clearly say which source a fix comes from:
  // lua.tools fixes -> "LuaTools Fix"; Ryuu's Manifest fixes (id "ryuu:...") -> "Ryuu's Manifest Fix";
  // those of the site itself (id "onlinefix:...") -> "Online-Fix.me"; the one put together here for a
  // game without any (id "betteronline:...") -> "BetterOnlineFix".
  function isRyuuFix(f) {
    var id = f && f.id ? String(f.id) : "";
    var prov = f && f.provider ? String(f.provider).toLowerCase() : "";
    return prov === "ryuu" || id.indexOf("ryuu:") === 0;
  }

  function fixProviderLabel(f) {
    if (String((f && f.id) || "").indexOf("onlinefix:") === 0) return "Online-Fix.me";
    if (String((f && f.id) || "").indexOf("betteronline:") === 0) return "BetterOnlineFix";
    return isRyuuFix(f) ? "Ryuu's Manifest Fix" : "LuaTools Fix";
  }

  function fixDisplayTitle(f) {
    var t = f && f.title ? String(f.title).trim() : "";
    if (!t) t = fixTagNames(f);
    var provider = fixProviderLabel(f);
    return t ? provider + " — " + t : provider;
  }

  // In the picker the kind of fix (Online Fix, Bypass...) is what people choose by.
  function fixPickerTitle(f) {
    var t = f && f.title ? String(f.title).trim() : "";
    var tags = fixTagNames(f);
    var head = fixProviderLabel(f) + (tags && tags !== t ? " \u00b7 " + tags : "");
    return t ? head + " \u2014 " + t : head;
  }

  function fixPlainText(s) {
    return String(s || "")
      .replace(/\r\n/g, "\n")
      .replace(/!\[([^\]]*)\]\([^)]*\)/g, "$1")
      .replace(/\[([^\]]+)\]\([^)]*\)/g, "$1")
      .replace(/^\s*#{1,6}\s+/gm, "")
      .replace(/\*\*([^*]+)\*\*/g, "$1")
      .replace(/__([^_]+)__/g, "$1")
      .replace(/(^|[^*])\*([^*\n]+)\*/g, "$1$2")
      .replace(/(^|[^\w])_([^_\n]+)_(?=[^\w]|$)/g, "$1$2")
      .replace(/`([^`]+)`/g, "$1")
      .replace(/^\s*[-*+]\s+/gm, "• ")
      .replace(/^\s*\d+[.)]\s+/gm, "• ")
      .replace(/<\/?[a-z][^>]*>/gi, "")
      .replace(/\n{3,}/g, "\n\n")
      .trim();
  }

  function fixPartsText(f) {
    if (f.hasManifest && f.hasFix) return T("fixPartsManifestFix");
    if (f.hasManifest) return T("fixPartsManifest");
    if (f.hasFix) return T("fixPartsFix");
    return T("fixPartsNone");
  }

  function fixButtonLabel() {
    var fx = state.fixes || [];
    var applied = 0;
    for (var i = 0; i < fx.length; i++) if (fx[i].applied) applied++;
    if (applied > 0) return T("fix") + " (" + applied + " " + T("fixAppliedSuffix") + ")";
    return T("fix");
  }

  function gameNameForFix() {
    var n = state.overview && state.overview.display_name ? String(state.overview.display_name) : "";
    if (!n && state.gameName) n = String(state.gameName);
    return n || String(state.appid || "");
  }

  function onFixClick(isTargetCurrent) {
    if (state.fixBusy && state.fixBusy.appid === state.appid) return;
    if (state.fixFlow && state.fixFlow.appid === state.appid && !state.fixFlow.done) {
      // A fix is still running (its progress modal may have been closed with B): show it again.
      openFixProgressModal(state.fixFlow);
      return;
    }
    // Always re-read the fixes list from the backend before showing a dialog: the cached copy can be
    // up to 15 s old, so right after installing the game it still says "install the game first".
    var appid = state.appid;
    var busy = { appid: appid };
    state.fixBusy = busy;
    var waiting = null;
    var dismissed = false;
    function targetStillCurrent() {
      return !state.destroyed && state.appid === appid && (!isTargetCurrent || isTargetCurrent());
    }
    // Giving up frees the button at once; a late answer of this request must not free a newer one.
    function dismiss() {
      dismissed = true;
      if (state.fixBusy === busy) state.fixBusy = null;
    }
    // A slow provider used to leave the button looking dead for up to 8 s: say what is going on.
    var slow = setTimeout(function () {
      if (dismissed || !targetStillCurrent() || (state.modal && !state.modal.closed)) return;
      waiting = openModal({
        title: T("fixPickerTitle"),
        message: T("addChecking"),
        defaultIndex: 0,
        onCancel: dismiss,
        buttons: [{ label: T("cancel"), action: dismiss }],
      });
    }, 400);
    function done() {
      clearTimeout(slow);
      if (state.fixBusy === busy) state.fixBusy = null;
      if (waiting && !waiting.closed && state.modal === waiting) waiting.close(false);
    }
    function fallback() {
      done();
      if (dismissed || !targetStillCurrent()) return;
      if (state.fixes && state.fixes.length) openFixPicker();
      else openAlert(T("fixNone"));
    }
    var asked = Date.now();
    function ask() {
      return rpc("GetGameFixes", { appid: appid }, 8000).then(function (res) {
        // One provider has not answered yet. The dialog does not grow once it is open, so what is
        // missing now would stay missing: ask again for a moment before showing it.
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || p.partial !== true || dismissed || !targetStillCurrent() || Date.now() - asked > 6000) return res;
        return new Promise(function (again) {
          setTimeout(again, 300);
        }).then(ask).catch(function () {
          return res;
        });
      });
    }
    ask().then(
      function (res) {
        done();
        if (!targetStillCurrent()) return;
        if (dismissed) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (p && p.success === true) {
          if (!applyFixesPayload(appid, p)) return;
          if (state.fixes.length) openFixPicker();
          else openAlert(T("fixNone"));
        } else {
          fallback();
        }
      },
      fallback,
    );
  }

  // What can be taken off this game, whichever fix was opened.
  function revertableFixes() {
    return (state.fixes || []).filter(function (f) {
      return f.applied && f.canRevert;
    });
  }

  function openFixPicker() {
    var fx = state.fixes || [];
    if (!fx.length) {
      openAlert(T("fixNone"));
      return;
    }
    if (fx.length === 1) {
      openFixDetails(fx[0]);
      return;
    }
    var buttons = [];
    for (var i = 0; i < fx.length; i++) {
      (function (f) {
        var label = fixPickerTitle(f);
        if (f.applied) label += " (" + T("fixAppliedSuffix") + ")";
        buttons.push({
          label: label,
          kind: f.applied ? undefined : "primary",
          action: function () {
            openFixDetails(f);
          },
        });
      })(fx[i]);
    }
    // Said in the list too: nobody looks for it inside the fix that is applied. It asks before doing it.
    revertableFixes().forEach(function (f, i, all) {
      buttons.push({
        label: all.length > 1 ? T("fixRevert") + ": " + fixPickerTitle(f) : T("fixRevert"),
        kind: "danger",
        action: function () {
          openFixDetails(f);
        },
      });
    });
    buttons.push({ label: T("cancel") });
    openModal({
      title: T("fixPickerTitle"),
      message: Tfmt("fixPick", { name: gameNameForFix() }),
      defaultIndex: 0,
      stacked: true,
      buttons: buttons,
    });
  }

  function openFixDetails(f) {
    // A job already running for this fix: jump straight to its progress modal.
    if (f.active && f.active.status === "running") {
      openFixProgressModal(ensureFixFlow(f, f.active));
      return;
    }
    var lines = [];
    var title = fixDisplayTitle(f);
    var tags = fixTagNames(f);
    lines.push(tags && tags !== title ? title + "\n" + tags : title);
    var desc = fixPlainText(f.description);
    if (desc) lines.push(desc);
    if (isRyuuFix(f)) lines.push(T("fixRyuuNote"));
    lines.push(fixPartsText(f));
    if (f.applied) lines.push(T("fixIsApplied"));
    else if (!f.canApply) lines.push(f.hasFix && !state.fixInstalled ? T("fixNotInstalled") : T("fixUnavailable"));

    var buttons = [];
    if (f.applied && f.canRevert) {
      // Safe default: Cancelar first so A does not revert by accident; D-pad moves to Reverter.
      buttons.push({ label: T("cancel") });
      buttons.push({
        label: T("fixRevert"),
        kind: "danger",
        action: function () {
          startFixRevert(f);
        },
      });
    } else if (f.canApply) {
      buttons.push({
        label: T("fixApply"),
        kind: "primary",
        action: function () {
          startFixApply(f);
        },
      });
      // Two online fixes do not go together: the one in the game can be taken off from here.
      var other = revertableFixes()[0];
      if (other) {
        lines.push(fixDisplayTitle(other) + " (" + T("fixAppliedSuffix") + ")");
        buttons.push({
          label: T("fixRevert"),
          kind: "danger",
          action: function () {
            openFixDetails(other);
          },
        });
      }
      buttons.push({ label: T("cancel") });
    } else {
      buttons.push({ label: T("ok"), kind: "primary" });
    }
    openModal({
      title: T("fixDetailsTitle"),
      message: lines.join("\n\n"),
      defaultIndex: 0,
      buttons: buttons,
    });
  }

  function fixProgressText(st) {
    if (!st) return T("fixApplying");
    if (st.status === "done") return T("fixDone");
    if (st.status === "error") return T("fixFail") + (st.message ? "\n" + st.message : "");
    if (st.status === "cancelled") return T("fixCancelled");
    var pct = st.percent && st.percent > 0 ? " " + Math.floor(st.percent) + "%" : "";
    if (st.step === "manifest") {
      return st.stepStatus === "Installing" ? T("fixManifestInstall") : Tfmt("fixManifestDownload", { pct: pct });
    }
    if (st.step === "fix") {
      return st.stepStatus === "Installing" ? T("fixFilesApply") : Tfmt("fixFilesDownload", { pct: pct });
    }
    return T("fixRunning");
  }

  function stopFixFlow(flow, clear) {
    if (!flow) return;
    if (flow.timer) {
      try {
        clearInterval(flow.timer);
      } catch (_) {}
      flow.timer = null;
    }
    if (clear && state.fixFlow === flow) state.fixFlow = null;
  }

  function ensureFixFlow(f, status) {
    if (state.fixFlow && state.fixFlow.appid === state.appid && state.fixFlow.fixId === f.id) return state.fixFlow;
    // Never reuse another appid's flow (it showed that game's progress and Cancel cancelled its job).
    // Retire the old flow if it belongs to a different appid (its job keeps running server-side);
    // same appid, different fix: stop its timer as before.
    if (state.fixFlow) {
      var old = state.fixFlow;
      old.done = true;
      stopFixFlow(old, true);
    }
    var flow = {
      appid: state.appid,
      fix: f,
      fixId: f.id,
      modal: null,
      timer: null,
      busy: false,
      starting: false,
      cancelRequested: false,
      cancelTimer: null,
      errors: 0,
      last: status || null,
      done: false,
      startedAt: Date.now(),
    };
    state.fixFlow = flow;
    flow.timer = setInterval(function () {
      pollFixFlow(flow);
    }, FIX_POLL_MS);
    pollFixFlow(flow);
    return flow;
  }

  function updateFixProgressText(flow) {
    var m = flow.modal;
    if (!m || m.closed || state.modal !== m) return;
    m.setMessage(fixDisplayTitle(flow.fix) + "\n\n" + fixProgressText(flow.last));
  }

  function openFixProgressModal(flow) {
    // Safe default: "Hide" is focused first. The destructive Cancel is the second button (D-pad right)
    // and is styled as danger, so pressing A by reflex cannot cancel the fix.
    var m = openModal({
      title: "BetterLuaTools",
      message: fixDisplayTitle(flow.fix) + "\n\n" + fixProgressText(flow.last),
      defaultIndex: 0,
      buttons: [
        { label: T("hide") },
        {
          label: T("cancel"),
          kind: "danger",
          action: function () {
            cancelFixFlow(flow);
          },
        },
      ],
    });
    flow.modal = m;
    return m;
  }

  function startFixApply(f) {
    var appid = state.appid;
    if (state.fixFlow) {
      var old = state.fixFlow;
      if (old.appid === appid && !old.done) {
        if (old.fixId !== f.id) {
          openAlert(T("fixRunning"));
          return;
        }
        openFixProgressModal(old);
        return;
      }
      // Flow of another appid (its job keeps running in the backend): stop observing it and create a
      // fresh flow for THIS appid/fix instead of reusing the other game's modal and cancel button.
      old.done = true;
      stopFixFlow(old, true);
    }
    var flow = {
      appid: appid,
      fix: f,
      fixId: f.id,
      modal: null,
      timer: null,
      busy: false,
      starting: true,
      cancelRequested: false,
      cancelTimer: null,
      errors: 0,
      last: null,
      done: false,
      startedAt: Date.now(),
    };
    state.fixFlow = flow;
    openFixProgressModal(flow);
    if (flow.modal && flow.modal.setMessage) flow.modal.setMessage(fixDisplayTitle(f) + "\n\n" + T("fixStarting"));
    // Start polling right away (pollFixFlow is a no-op while flow.starting): the progress modal used
    // to stay frozen on "Iniciando correção…" until ApplyGameFix answered.
    flow.timer = setInterval(function () {
      pollFixFlow(flow);
    }, FIX_POLL_MS);
    function fail(errMsg) {
      if (flow.done) return;
      flow.done = true;
      flow.starting = false;
      stopFixFlow(flow, true);
      if (flow.modal && !flow.modal.closed && state.modal === flow.modal) flow.modal.close(false);
      if (state.appid === appid) openAlert(T("fixFail") + (errMsg ? "\n" + errMsg : ""));
    }
    // Cancel pressed before the backend answered must survive another game's flow replacing this one.
    function cancelRetired() {
      if (!flow.cancelRequested) return;
      flow.cancelRequested = false;
      rpc("CancelGameFix", { appid: appid, fix: f.id }, 8000).catch(function () {});
    }
    rpc(
      "ApplyGameFix",
      {
        appid: appid,
        fix: f.id,
        title: fixDisplayTitle(f),
        gameName: gameNameForFix(),
      },
      15000,
    ).then(
      function (res) {
        if (flow.done) return cancelRetired();
        flow.starting = false;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || p.success !== true) {
          fail(p && p.error ? p.error : "");
          return;
        }
        if (p.status) flow.last = p.status;
        if (flow.cancelRequested) {
          // The user pressed Cancel while ApplyGameFix was still in flight: now that the job exists,
          // run the real cancel (and confirm what actually happened on the backend).
          flow.cancelRequested = false;
          cancelFixFlow(flow);
          return;
        }
        updateFixProgressText(flow);
        pollFixFlow(flow);
      },
      function () {
        // No answer does not mean no job: it may be starting right now. Ask for its status instead of
        // reporting a failure while the fix is being applied.
        if (flow.done) return cancelRetired();
        flow.starting = false;
        flow.unsure = true;
        if (flow.cancelRequested) {
          flow.cancelRequested = false;
          cancelFixFlow(flow);
          return;
        }
        pollFixFlow(flow);
      },
    );
  }

  function abortFixFlow(flow, msg) {
    if (!flow || flow.done) return;
    flow.done = true;
    stopFixFlow(flow, true);
    if (flow.cancelTimer) {
      try {
        clearTimeout(flow.cancelTimer);
      } catch (_) {}
      flow.cancelTimer = null;
    }
    if (flow.modal && !flow.modal.closed && state.modal === flow.modal) flow.modal.close(false);
    if (state.appid === flow.appid) {
      openAlert(T("fixFail") + (msg ? "\n" + msg : ""));
      loadFixes(flow.appid, true);
    }
  }

  function pollFixFlow(flow) {
    if (!flow || flow.done || flow.busy) return;
    if (flow.starting) return; // ApplyGameFix has not answered yet
    flow.busy = true;
    rpc("GetGameFixStatus", { appid: flow.appid, fix: flow.fixId }, 5000).then(
      function (res) {
        flow.busy = false;
        if (flow.done) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || p.success !== true) {
          flow.errors = (flow.errors || 0) + 1;
          if (flow.errors >= 12) abortFixFlow(flow, "status unavailable");
          return;
        }
        flow.errors = 0;
        if (!p.found) {
          if (flow.last && flow.last.status === "done") {
            finishFixFlow(flow, flow.last);
            return;
          }
          if (flow.unsure && !flow.last) {
            flow.missing = (flow.missing || 0) + 1;
            if (flow.missing < 12) return;
          }
          abortFixFlow(flow, "");
          return;
        }
        var st = p.status || null;
        flow.last = st;
        updateFixProgressText(flow);
        if (st && (st.status === "done" || st.status === "error" || st.status === "cancelled")) {
          finishFixFlow(flow, st);
        }
      },
      function () {
        flow.busy = false;
        if (flow.done) return;
        flow.errors = (flow.errors || 0) + 1;
        if (flow.errors >= 12) abortFixFlow(flow, "status timeout");
      },
    );
  }

  function finishFixFlow(flow, st) {
    if (flow.done) return;
    flow.done = true;
    stopFixFlow(flow, true);
    var m = flow.modal;
    if (m && !m.closed && state.modal === m) m.close(false);
    var appid = flow.appid;
    if (state.appid !== appid) return;
    loadFixes(appid, true);
    // Another dialog (e.g. the add flow) took over meanwhile: do not stack our result modal on it.
    if (state.modal && !state.modal.closed) return;
    if (st.status === "done") {
      var lines = [T("fixDone"), fixDisplayTitle(flow.fix)];
      var desc = fixPlainText(flow.fix.description);
      if (desc) lines.push(desc);
      openModal({
        title: "BetterLuaTools",
        message: lines.join("\n\n"),
        defaultIndex: 0,
        buttons: [{ label: T("ok"), kind: "primary" }],
      });
    } else if (st.status === "cancelled") {
      openAlert(T("fixCancelled"));
    } else {
      openAlert(T("fixFail") + (st && st.message ? "\n" + st.message : ""));
    }
  }

  function cancelFixFlow(flow) {
    if (!flow || flow.done) return;
    if (flow.starting) {
      // ApplyGameFix is still in flight (tracker may not exist yet on the backend). Remember the
      // request and execute the real cancel as soon as ApplyGameFix answers.
      flow.cancelRequested = true;
      var m0 = flow.modal;
      if (m0 && !m0.closed && state.modal === m0) m0.close(false);
      return;
    }
    flow.done = true;
    stopFixFlow(flow, true);
    if (flow.cancelTimer) {
      try {
        clearTimeout(flow.cancelTimer);
      } catch (_) {}
      flow.cancelTimer = null;
    }
    var appid = flow.appid;
    var fixId = flow.fixId;
    var fix = flow.fix;
    function statusAfter() {
      return rpc("GetGameFixStatus", { appid: appid, fix: fixId }, 5000).then(
        function (r) {
          var p2 = null;
          try {
            p2 = parse(r);
          } catch (_) {}
          return p2 && p2.success === true && p2.found ? p2.status : null;
        },
        function () {
          return null;
        },
      );
    }
    function report(st, p, err) {
      if (state.appid !== appid) return;
      if (st && st.status === "done") {
        // The job had already finished (or finished while cancelling): do not claim it was cancelled.
        openAlert(T("fixDone") + "\n\n" + fixDisplayTitle(fix));
      } else if (st && st.status === "error") {
        // It had already failed before the cancel reached it: report the real failure.
        openAlert(T("fixFail") + (st.message ? "\n" + st.message : ""));
      } else if (!err && p && p.success === true) {
        openAlert(T("fixCancelled"));
      } else {
        openAlert(
          T("fixFail") +
            "\n" +
            ((p && (p.error || p.message)) || (err && err.message ? err.message : "cancel failed")),
        );
      }
      loadFixes(appid, true);
    }
    rpc("CancelGameFix", { appid: appid, fix: fixId }, 8000).then(
      function (res) {
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        return statusAfter().then(function (st) {
          report(st, p, null);
        });
      },
      function (err) {
        return statusAfter().then(function (st) {
          report(st, null, err || {});
        });
      },
    ).catch(function () {});
  }

  function startFixRevert(f) {
    var appid = state.appid;
    if (state.revertFlow) {
      // Only one revert at a time; another game's revert is still running in the backend.
      openAlert(state.revertFlow.appid === appid && state.revertFlow.fixId === f.id ? T("fixReverting") : T("fixRunning"));
      return;
    }
    var waiting = openModal({
      title: "BetterLuaTools",
      message: fixDisplayTitle(f) + "\n\n" + T("fixReverting"),
      defaultIndex: 0,
      buttons: [{ label: T("hide") }],
    });
    var rf = { appid: appid, fixId: f.id, modal: waiting };
    state.revertFlow = rf;
    function isWaitingOpen() {
      return waiting && !waiting.closed && state.modal === waiting;
    }
    function finish() {
      if (state.revertFlow === rf) state.revertFlow = null;
    }
    function report(ok, msg) {
      // Result alerts only on the game page that started the revert; after navigating away the result
      // is silently applied to the fixes list when that page is revisited.
      if (state.appid !== appid) return;
      loadFixes(appid, true);
      if (ok) openAlert(T("fixReverted"));
      else openAlert(T("fixRevertFail") + (msg ? "\n" + msg : ""));
    }
    var gameName = gameNameForFix();
    var lost = 0;
    // The backend answers "reverting" while a long revert is still running; asking again with join
    // waits for that same revert, so a slow success is not reported as a failure.
    function ask(join) {
      return rpc("RevertGameFix", { appid: appid, fix: f.id, gameName: gameName, join: join }, 15000).then(
        function (res) {
          var p = null;
          try {
            p = parse(res);
          } catch (_) {}
          lost = 0;
          return p && p.code === "reverting" ? ask(true) : p;
        },
        function (err) {
          if (++lost >= 4) throw err;
          return ask(true);
        },
      );
    }
    ask(false).then(
      function (p) {
        if (isWaitingOpen()) waiting.close(false);
        finish();
        if (p && p.success === true && p.ok === true) report(true, "");
        else if (p && p.code === "running") report(false, T("fixRunning"));
        else report(false, p && (p.message || p.error) ? p.message || p.error : "");
      },
      function (err) {
        if (isWaitingOpen()) waiting.close(false);
        finish();
        report(false, err && err.message ? err.message : "");
      },
    );
  }

  // ── DLC of the game on screen ──
  function clearDlc() {
    state.dlcList = [];
    state.dlcCost = 0;
    state.dlcAsked = null;
    state.dlcRequest = null;
    state.dlcPerDlc = false;
    state.dlcRetries = 0;
    if (state.dlcRetry) clearTimeout(state.dlcRetry);
    state.dlcRetry = null;
  }

  function refreshDlcButtons() {
    if (DESKTOP) {
      mountDesktopButtons(findDesktopSlots());
      return;
    }
    if (
      state.playNode &&
      state.playBtn &&
      state.playBtn.isConnected &&
      !(state.addFlow && state.addFlow.appid === state.appid) &&
      state.rowSig !== rowSigForCurrent()
    ) {
      mountRow();
    }
  }

  // Once per game page. An app that does not know the method, or any failure, simply shows nothing.
  function askDlc(appid) {
    if (state.dlcAsked === appid) return;
    state.dlcAsked = appid;
    var request = {};
    state.dlcRequest = request;
    rpc("GetNewDlc", { appid: appid }, 25000).then(
      function (res) {
        if (state.dlcRequest !== request || state.appid !== appid) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        var ok = p && p.success === true && Array.isArray(p.all);
        state.dlcList = ok ? p.all : [];
        state.dlcCost = ok ? Number(p.cost) || 0 : 0;
        state.dlcPerDlc = ok && p.perDlc === true;
        refreshDlcButtons();
        // Steam had not answered the app yet: ask again shortly, a few times at most.
        if (ok && p.pending === true && state.dlcRetries < 5) {
          state.dlcRetries++;
          state.dlcRetry = setTimeout(function () {
            state.dlcRetry = null;
            if (state.appid !== appid || state.dlcRequest !== request) return;
            state.dlcAsked = null;
            askDlc(appid);
          }, 4000);
        }
      },
      function () {},
    );
  }

  function dlcMissingCount() {
    return state.dlcList.filter(function (d) {
      return d.state === "missing";
    }).length;
  }

  // Missing or switched off: with none of them there is nothing to press the button for.
  function dlcToInstall() {
    return state.dlcList.filter(function (d) {
      return d.state === "missing" || d.state === "off";
    }).length;
  }

  function dlcButtonLabel() {
    var n = dlcMissingCount();
    return n ? Tfmt("dlcInstallN", { n: n }) : T("dlcInstall");
  }

  function dlcName(d) {
    return String((d && (d.name || d.appid)) || "?");
  }

  // One button per DLC, stacked and scrollable: up/down reaches all of them and A ticks.
  function onDlcClick(appid) {
    var list = state.dlcList;
    if (!list.length || state.appid !== appid) return;
    var choosable = list.filter(function (d) {
      return d.state === "missing" || d.state === "off";
    });
    var picked = {};
    var buttons = list.map(function (d) {
      var can = d.state === "missing" || d.state === "off";
      var text = dlcName(d) + " — " + T(d.state === "missing" ? "dlcMissing" : d.state === "off" ? "dlcOff" : "dlcIncluded");
      if (can) picked[d.appid] = d.state === "missing";
      return {
        label: (can ? (picked[d.appid] ? "☑ " : "☐ ") : "✓ ") + text,
        stay: true,
        action: function (btn) {
          if (!can) return;
          picked[d.appid] = !picked[d.appid];
          btn.textContent = (picked[d.appid] ? "☑ " : "☐ ") + text;
          if (state.modal) state.modal.setMessage(message());
        },
      };
    });
    // Only missing ones use downloads: one each, or one price for all of them.
    var message = function () {
      if (!choosable.length) return T("dlcList") + "\n" + T("dlcAll");
      var n = choosable.filter(function (d) {
        return picked[d.appid] && d.state === "missing";
      }).length;
      var cost = state.dlcPerDlc ? n : n ? state.dlcCost : 0;
      return T("dlcList") + (cost > 0 ? "\n" + Tfmt("dlcCost", { n: cost }) : "");
    };
    if (!choosable.length) {
      buttons.push({ label: T("ok"), kind: "primary" });
    } else {
      var confirm = function () {
        var chosen = choosable.filter(function (d) {
          return picked[d.appid];
        });
        if (!chosen.length || state.appid !== appid) return;
        closeModal(false);
        onAddClick(appid, chosen);
      };
      buttons.push({ label: T("dlcConfirm"), kind: "primary", stay: true, action: confirm });
      buttons.push({ label: T("cancel") });
    }
    var modal = openModal({ title: "BetterLuaTools", message: message(), stacked: true, buttons: buttons });
    var included = list.length;
    for (var i = 0; modal && i < included; i++) {
      if (list[i].state !== "missing" && list[i].state !== "off") {
        modal.btns[i].setAttribute("aria-disabled", "true");
      }
    }
  }

  function completeDlcFlow(flow, st) {
    if (!flow || flow.finished) return;
    finishAddFlow(flow);
    closeModal(false);
    if (state.appid === flow.appid) {
      clearDlc();
      refreshDlcButtons();
      askDlc(flow.appid);
    }
    var added = st.dlcAdded || 0;
    var missing = Array.isArray(st.dlcMissing) ? st.dlcMissing : [];
    var gone = {};
    missing.forEach(function (d) {
      gone[d.appid] = true;
    });
    // Ones that were only switched off count even when nothing new came in.
    var unlocked = flow.dlc.filter(function (d) {
      return !gone[d.appid] && (added > 0 || d.state === "off");
    });
    var lines = [];
    if (added > 0) lines.push(Tfmt("dlcAdded", { n: added }));
    // A DLC that was only switched off and stayed off is not something the source lacks.
    var stayedOff = missing.filter(function (m) {
      return flow.dlc.some(function (d) {
        return d.appid === m.appid && d.state === "off";
      });
    });
    var lacking = missing.filter(function (m) {
      return stayedOff.indexOf(m) === -1;
    });
    if (lacking.length) lines.push(Tfmt("dlcNotInSource", { names: lacking.map(dlcName).join(", ") }));
    if (stayedOff.length) lines.push(T("dlcFail") + " " + stayedOff.map(dlcName).join(", "));
    if (unlocked.length) {
      lines.push(T("dlcDownload"));
    }
    openAlert(lines.join("\n") || T("dlcNotYet"));
  }

  function addFailText(flow) {
    return T(flow && flow.dlc ? "dlcFail" : "addFail");
  }

  // ── Add flow (works directly from the game's main page in Big Picture) ──
  // Unanswered cancels by appid. The app serves requests side by side, so a Cancel sent while Start is
  // still in flight can arrive first and the "cancelled" game gets added anyway.
  var pendingCancels = {};

  function finishAddFlow(flow) {
    if (!flow) return;
    flow.finished = true;
    if (flow.timer) {
      clearInterval(flow.timer);
      flow.timer = null;
    }
    if (flow.modal) flow.modal.closed = true;
    if (state.addFlow === flow) state.addFlow = null;
    // The row waits for a fresh presence check; a finished/cancelled add must not leave the row
    // unmounted until the next 15 s refresh.
    if (state.appid === flow.appid && (state.added === null || state.added === undefined)) {
      state.lastPresenceAt = 0;
    }
  }

  function cancelAddFlow(flow) {
    if (!flow) {
      flow = state.addFlow;
      if (!flow) return;
    }
    var appid = flow.appid;
    if (flow.finished) return;
    finishAddFlow(flow);
    if (!appid) return;
    function send() {
      return rpc("CancelAddViaLuaTools", { appid: appid }).catch(function () {});
    }
    var cancel = flow.started ? flow.started.then(send, send) : send();
    pendingCancels[appid] = cancel;
    cancel.then(function () {
      if (pendingCancels[appid] === cancel) delete pendingCancels[appid];
      // The download may have finished before the cancel reached it: ask again instead of showing
      // "Add" on an added game until the next refresh.
      if (state.appid === appid && !state.addFlow) state.lastPresenceAt = 0;
    });
  }

  function addCancelButton(flow) {
    return {
      label: T("cancel"),
      action: function () {
        cancelAddFlow(flow);
      },
    };
  }

  function openProgressModal(flow, message) {
    flow.modal = openModal({
      title: "BetterLuaTools",
      message: message || T("addStarting"),
      defaultIndex: 0,
      onCancel: function () {
        cancelAddFlow(flow);
      },
      buttons: [addCancelButton(flow)],
    });
    flow.modalKind = "progress";
  }

  function pickAddSource(flow, sourceName, displayName) {
    if (!flow || flow.finished || state.addFlow !== flow) return;
    flow.picked = sourceName;
    openProgressModal(flow, Tfmt("addDownloading", { name: displayName, pct: "" }));
    rpc(
      "PickLuaToolsAddSource",
      {
        appid: flow.appid,
        source: sourceName,
      },
      10000,
    ).then(
      function (res) {
        if (!flow || flow.finished || state.addFlow !== flow) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || p.success !== true) {
          failAddFlow(
            flow,
            addFailText(flow) + "\n" + ((p && p.error) || "request failed"),
          );
        }
      },
      function (err) {
        if (flow && !flow.finished && state.addFlow === flow) {
          failAddFlow(
            flow,
            addFailText(flow) + (err && err.message ? "\n(" + err.message + ")" : ""),
          );
        }
      },
    );
  }

  function openPickerModal(flow, sources) {
    var dl = sources.filter(function (s) {
      return s && s.canDownload;
    });
    if (!dl.length) {
      failAddFlow(flow, T("addNoSource"));
      return;
    }
    var btns = dl.map(function (s) {
      var nm = s.displayName || s.name || "?";
      var label = nm + (s.stats ? "  " + s.stats : "");
      return {
        label: label,
        kind: "primary",
        action: function () {
          pickAddSource(flow, s.name, nm);
        },
      };
    });
    btns.push(addCancelButton(flow));
    flow.pickerKey = sources
      .map(function (s) {
        return (s.name || "") + ":" + (s.canDownload ? 1 : 0);
      })
      .join("|");
    flow.modal = openModal({
      title: "BetterLuaTools",
      message: T("addPick"),
      defaultIndex: 0,
      onCancel: function () {
        cancelAddFlow(flow);
      },
      buttons: btns,
    });
    flow.modalKind = "picker";
  }

  function failAddFlow(flow, message) {
    if (!flow || flow.finished) return;
    finishAddFlow(flow);
    closeModal(false);
    openAlert(message);
  }

  function completeAddFlow(flow, provider) {
    if (!flow || flow.finished) return;
    finishAddFlow(flow);
    closeModal(false);
    if (state.appid === flow.appid) {
      cancelPresenceCheck();
      state.added = true;
      clearDlc();
      askDlc(flow.appid);
      state.lastPresenceAt = Date.now();
      if (state.playNode && state.playBtn && state.playBtn.isConnected) {
        mountRow();
      }
    }
    openModal({
      title: "BetterLuaTools",
      message: T("addDoneHot") + (provider ? "\n(" + provider + ")" : ""),
      defaultIndex: 0,
      buttons: [
        {
          label: T("openGamePage"),
          kind: "primary",
          action: function () {
            openSteamAppPage(flow.appid, function (err) {
              openAlert(
                T("openPageFail") +
                  (err && err.message ? "\n" + err.message : ""),
              );
            });
          },
        },
        { label: T("later") },
      ],
    });
  }

  function openSteamAppPage(appid, onFail) {
    rpc("OpenSteamAppPage", { appid: appid }, 10000).then(
      function (res) {
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || p.success !== true) {
          onFail(new Error((p && p.error) || "request failed"));
        }
      },
      function (err) {
        onFail(err);
      },
    );
  }

  function handleAddStatus(flow, st) {
    if (!flow || flow.finished || state.addFlow !== flow) return;
    if (!st || st.success === false) {
      if (st && st.error) {
        failAddFlow(flow, addFailText(flow) + "\n" + st.error);
        return;
      }
      flow.noState = (flow.noState || 0) + 1;
      if (flow.noState >= 3) failAddFlow(flow, T("addLost"));
      return;
    }
    if (st.error || st.installFailed) {
      failAddFlow(flow, addFailText(flow) + (st.error ? "\n" + st.error : ""));
      return;
    }
    // Backend restarted / forgot this add (stateAvailable:false): without this the modal stayed on
    // "Verificando disponibilidade…" forever. Give it a few polls, then report.
    if (st.stateAvailable === false) {
      flow.noState = (flow.noState || 0) + 1;
      if (flow.noState >= 3) failAddFlow(flow, T("addLost"));
      return;
    }
    flow.noState = 0;
    if (flow.dlc && (typeof st.dlcAdded === "number" || st.installed || st.installStatus)) {
      completeDlcFlow(flow, st);
      return;
    }
    if (st.installed || st.installStatus) {
      completeAddFlow(flow, st.provider);
      return;
    }
    var sources = st.sources || [];
    var dl = null;
    for (var i = 0; i < sources.length; i++) {
      if (sources[i] && sources[i].downloading) {
        dl = sources[i];
        break;
      }
    }
    if (dl) {
      var pct = dl.indeterminate
        ? ""
        : " " + Math.max(0, Math.min(100, Math.floor(dl.progress))) + "%";
      var text = Tfmt("addDownloading", {
        name: dl.displayName || dl.name || "?",
        pct: pct,
      });
      // !state.modal: a late alert replaced this add's dialog and was dismissed; show it again.
      if (flow.modalKind !== "progress" || !state.modal) openProgressModal(flow, text);
      else if (flow.modal && flow.modal.setMessage) flow.modal.setMessage(text);
      return;
    }
    if (st.sourcesLoaded && !sources.length) {
      failAddFlow(flow, T("addNoSource"));
      return;
    }
    if (st.sourcesLoaded && sources.length) {
      if (st.fastFetch) {
        if (flow.modalKind !== "progress" || !state.modal) openProgressModal(flow, T("addStarting"));
        else if (flow.modal && flow.modal.setMessage)
          flow.modal.setMessage(T("addStarting"));
      } else if (!flow.picked) {
        var key = sources
          .map(function (s) {
            return (s.name || "") + ":" + (s.canDownload ? 1 : 0);
          })
          .join("|");
        if (flow.pickerKey !== key || flow.modalKind !== "picker" || !state.modal) {
          openPickerModal(flow, sources);
        }
      } else if (!state.modal) {
        openProgressModal(flow, T("addStarting"));
      } else if (flow.modal && flow.modal.setMessage) {
        flow.modal.setMessage(T("addStarting"));
      }
      return;
    }
    if (st.checking) {
      if (flow.modal && flow.modal.setMessage)
        flow.modal.setMessage(T("addChecking"));
      return;
    }
  }

  function addPollError(flow, msg) {
    if (!flow || flow.finished || state.addFlow !== flow) return;
    flow.errors = (flow.errors || 0) + 1;
    if (flow.errors >= 12) {
      failAddFlow(flow, addFailText(flow) + (msg ? "\n(" + msg + ")" : ""));
    }
  }

  function pollAddStatus(flow) {
    if (!flow || flow.finished || state.addFlow !== flow || flow.busy) return;
    flow.busy = true;
    rpc("GetLuaToolsAddStatus", { appid: flow.appid }, 5000).then(
      function (res) {
        flow.busy = false;
        if (!flow || flow.finished || state.addFlow !== flow) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        if (!p || typeof p !== "object") {
          addPollError(flow, "invalid status");
          return;
        }
        flow.errors = 0;
        handleAddStatus(flow, p);
      },
      function (err) {
        flow.busy = false;
        addPollError(flow, err && err.message ? err.message : "request failed");
      },
    );
  }

  // dlc: the DLC chosen for install; progress, source choice and cancel are those of an add.
  function onAddClick(appid, dlc) {
    if (!appid) return;
    if (state.addFlow) cancelAddFlow(state.addFlow);
    if (state.appid === appid) cancelPresenceCheck();
    var name = "";
    try {
      if (state.overview) {
        name = state.overview.display_name || state.overview.name || "";
      }
    } catch (_) {}
    var flow = {
      appid: appid,
      dlc: dlc || null,
      timer: null,
      modal: null,
      modalKind: "checking",
      pickerKey: "",
      picked: null,
      finished: false,
      busy: false,
      errors: 0,
      noState: 0,
    };
    state.addFlow = flow;
    flow.modal = openModal({
      title: "BetterLuaTools",
      message: T("addChecking"),
      defaultIndex: 0,
      onCancel: function () {
        cancelAddFlow(flow);
      },
      buttons: [addCancelButton(flow)],
    });
    function start() {
      if (flow.finished) return null; // cancelled while waiting for the previous cancel
      return flow.dlc
        ? rpc("UpdateGameDlc", { appid: appid, dlc: flow.dlc.map(function (d) { return d.appid; }) }, 19000)
        : rpc("StartLuaToolsAdd", { appid: appid, name: name }, 10000);
    }
    flow.started = pendingCancels[appid] ? pendingCancels[appid].then(start) : start();
    flow.started.then(
      function (res) {
        if (!flow || flow.finished || state.addFlow !== flow) return;
        var p = null;
        try {
          p = parse(res);
        } catch (_) {}
        var refused = flow.dlc && p && p.success !== true && { fix: "dlcFix", busy: "dlcBusy", login: "dlcLogin" }[p.code];
        if (refused) {
          failAddFlow(flow, T(refused));
          return;
        }
        if (!p || p.success !== true) {
          failAddFlow(
            flow,
            addFailText(flow) + "\n" + ((p && p.error) || "request failed"),
          );
          return;
        }
        // A status response from an earlier attempt may still exist until Start succeeds.
        flow.timer = setInterval(function () {
          pollAddStatus(flow);
        }, ADD_POLL_MS);
        pollAddStatus(flow);
      },
      function (err) {
        if (!flow || flow.finished || state.addFlow !== flow) return;
        failAddFlow(
          flow,
          addFailText(flow) + (err && err.message ? "\n(" + err.message + ")" : ""),
        );
      },
    );
  }

  // ── Page state / polling ──
  function cancelPresenceCheck() {
    if (state.presenceRequest) {
      clearTimeout(state.presenceRequest.timeout);
      state.presenceRequest = null;
    }
    state.checkingAppId = null;
  }

  function checkAdded(appid) {
    if (state.checkingAppId === appid) return;
    cancelPresenceCheck();
    state.checkingAppId = appid;
    state.lastPresenceAt = Date.now();
    var request = {};
    state.presenceRequest = request;
    function retry() {
      if (state.presenceRequest !== request) return;
      cancelPresenceCheck();
      if (state.appid === appid) state.presenceFails = (state.presenceFails || 0) + 1;
      // Retry failures shortly without polling the backend on every tick.
      state.lastPresenceAt = Date.now() - PRESENCE_REFRESH_MS + 3000;
    }
    request.timeout = setTimeout(retry, 8000);
    rpc("HasLuaToolsForApp", { appid: appid }).then(
      function (res) {
        if (state.presenceRequest !== request) return;
        var p;
        try {
          p = parse(res);
        } catch (_) {
          retry();
          return;
        }
        if (!p || p.success !== true || typeof p.exists !== "boolean") {
          retry();
          return;
        }
        cancelPresenceCheck();
        if (state.appid !== appid) return;
        // Don't flip the row mid-add; the add flow owns the state until it completes.
        if (state.addFlow && state.addFlow.appid === appid) return;
        // App 1.0.4 sends no includedIn: everything stays as before.
        var included = (!p.exists && p.includedIn) || 0;
        var sameIncluded = state.includedIn === included;
        state.includedIn = included;
        setAdded(p.exists);
        if (!sameIncluded && state.rowEl && state.rowSig !== rowSigForCurrent()) mountRow();
      },
      retry,
    );
  }

  function setAdded(exists) {
    state.presenceFails = 0;
    var changed = state.added !== exists;
    state.added = exists;
    if (DESKTOP) {
      if (changed && state.appid) mountDesktopButtons(findDesktopSlots());
      return;
    }
    if (!state.appid || !state.playNode) return;
    if (changed) clearDlc();
    askDlc(state.appid);
    // Row is mounted in both states (Add when absent, Remove+Restart when managed); remount only when
    // the button set really changed or our row is gone (mountRow keeps controller focus by button kind).
    if (changed || !state.rowEl || !state.rowEl.isConnected || state.rowSig !== rowSigForCurrent()) {
      mountRow();
    }
  }

  function resetPage() {
    // Do NOT close an open modal here: LuaTools removing the game can make the game page vanish
    // right as the "removed, restart to apply" dialog opens. The dialog owns its own lifetime.
    if (state.playBtn && state.playBtn.isConnected) state.lastPlayBtn = state.playBtn;
    cancelPresenceCheck();
    cleanupRow();
    state.appid = null;
    state.added = false;
    state.includedIn = 0;
    state.overview = null;
    state.gameName = "";
    state.checkingAppId = null;
    state.lastPresenceAt = 0;
    state.fixes = [];
    state.fixInstalled = false;
    state.fixAppId = null;
    state.fixLoadedAt = 0;
    state.rowSig = "";
    clearDlc();
    state.playBtn = null;
    state.playNode = null;
    state.playParent = null;
    state.nativeWrap = null;
  }

  function tick() {
    state.lastTick = Date.now();
    if (!document.body) return;
    // If Steam tore down the game page right after a modal opened (e.g. the library entry
    // vanished on remove) DOM focus falls back to <body>; pull it back onto the dialog.
    ensureModalFocus();
    if (DESKTOP) {
      tickDesktop();
      return;
    }
    var target = findPlayTarget();
    // A non-Steam shortcut has nothing to add, remove or fix: its id is made up by Steam.
    if (!target || target.overview.appid >= SHORTCUT_IDS) {
      if (state.appid !== null) resetPage();
      return;
    }
    var appid = target.overview.appid;
    if (state.appid !== appid) {
      // A real navigation dismisses any leftover confirm; an add flow owns its own modal.
      if (state.modal && !(state.addFlow && state.addFlow.modal === state.modal)) {
        closeModal(false);
      }
      cleanupRow();
      cancelPresenceCheck();
      state.appid = appid;
      // null = presence unknown: the row waits for HasLuaToolsForApp instead of mounting a guess
      // (Add -> Remove -> Remove+Fix remounted 2-3 times in under a second and lost focus).
      state.added = null;
      state.includedIn = 0;
      state.presenceFails = 0;
      state.gameName = "";
      state.checkingAppId = null;
      state.lastPresenceAt = 0;
      state.fixes = [];
      state.fixInstalled = false;
      state.fixAppId = null;
      state.fixLoadedAt = 0;
      state.rowSig = "";
      clearDlc();
      state.playBtn = target.btn;
      state.playNode = target.node;
      rememberPlayTarget(target);
      var p = getPlayParent(target.node);
      state.playParent = p ? p.parent : null;
      state.nativeWrap = p ? p.wrapEl : null;
      checkAdded(appid);
      loadFixes(appid, false);
      return;
    }

    // Same game page. React can re-render or replace the play block; detect that and remount.
    var p2 = getPlayParent(target.node);
    var oldParentEl = state.playParent ? state.playParent.m_element : null;
    var newParentEl = p2 ? p2.parent.m_element : null;
    var replaced =
      state.playNode !== target.node ||
      !state.playBtn ||
      !state.playBtn.isConnected ||
      oldParentEl !== newParentEl ||
      !state.nativeWrap ||
      !state.nativeWrap.isConnected;

    var prevBtn = state.playBtn;
    var prevNode = state.playNode;
    state.playBtn = target.btn;
    state.playNode = target.node;
    state.playParent = p2 ? p2.parent : null;
    state.nativeWrap = p2 ? p2.wrapEl : null;
    rememberPlayTarget(target);

    if (replaced && prevBtn !== target.btn) {
      // Only treat as replaced when the actual button DOM changed; rememberPlayTarget above
      // updates the stored tree/root for the modal machinery.
    }
    if (replaced) {
      var sameDom =
        prevBtn === target.btn &&
        prevNode === target.node &&
        oldParentEl === newParentEl &&
        state.rowEl &&
        state.rowEl.isConnected;
      if (!sameDom) {
        // mountRow remembers the focused action before removing the old row.
        mountRow();
      }
    } else if (
      !state.rowEl ||
      !state.rowEl.isConnected ||
      (newParentEl && !newParentEl.contains(state.rowEl))
    ) {
      mountRow();
    }

    // Keep in sync if the game was added/removed elsewhere while this page stayed open.
    if (
      state.checkingAppId !== appid &&
      !(state.addFlow && state.addFlow.appid === appid) &&
      Date.now() - state.lastPresenceAt > PRESENCE_REFRESH_MS
    ) {
      checkAdded(appid);
    }
    // Same for the LuaTools fixes list (e.g. a fix applied from the desktop app, or the "applied"
    // flag after our own apply/revert flow finished).
    if (
      !(state.addFlow && state.addFlow.appid === appid) &&
      !(state.fixFlow && state.fixFlow.appid === appid && !state.fixFlow.done) &&
      Date.now() - state.fixLoadedAt > FIXES_REFRESH_MS
    ) {
      loadFixes(appid, false);
    }
  }

  // ── Desktop library ──
  // The game page has no language-independent text to look for, but its gear icon has a stable class
  // and a React ancestor with overview.appid. Steam keeps two copies of that bar (the page one and the
  // one that sticks to the top while scrolling), so there can be two slots.
  function findDesktopSlots() {
    var slots = [];
    var icons = document.querySelectorAll("svg.SVGIcon_Settings");
    for (var i = 0; i < icons.length; i++) {
      var gear = icons[i].closest('[role="button"], button');
      if (!gear) continue;
      var r = gear.getBoundingClientRect();
      if (r.width < 20 || r.width > 60 || r.height < 20) continue;
      var ov = overviewOf(gear);
      if (!ov) continue;
      // Climb to the child of the icon group: the first ancestor that has other buttons beside the gear.
      var slot = gear;
      while (
        slot.parentElement &&
        slot.parentElement !== document.body &&
        slot.parentElement.querySelectorAll('[role="button"]:not(.' + DESK_CLASS + "), button").length < 2
      ) {
        slot = slot.parentElement;
      }
      if (!slot.parentElement || slot.parentElement === document.body) continue;
      // Climbed out of the icon bar into the page: better no button than one in the wrong place.
      if (slot.parentElement.getBoundingClientRect().height > DESK_BAR_MAX_HEIGHT) continue;
      slots.push({ gear: gear, before: slot, group: slot.parentElement, overview: ov });
    }
    return slots;
  }

  function removeDesktopButtons(keep) {
    var els = document.querySelectorAll("." + DESK_CLASS);
    for (var i = 0; i < els.length; i++) if (!keep || keep.indexOf(els[i]) < 0) els[i].remove();
  }

  function desktopFixLabel() {
    var flow = state.fixFlow;
    if (flow && flow.appid === state.appid && !flow.done) {
      var pct = flow.last && flow.last.percent > 0 ? " " + Math.floor(flow.last.percent) + "%" : "\u2026";
      return T("fix") + pct;
    }
    return fixButtonLabel();
  }

  function makeDesktopButton(slot, kind) {
    kind = kind || "fix";
    var btn = document.createElement("div");
    // Steam's own icon-button class brings its hover and theme; DESK_CLASS only makes room for text.
    btn.className = slot.gear.className + " " + DESK_CLASS;
    btn.setAttribute("role", "button");
    btn.setAttribute("tabindex", "0");
    btn.setAttribute("data-ltbpm-kind", kind);
    var ns = "http://www.w3.org/2000/svg";
    var svg = document.createElementNS(ns, "svg");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("aria-hidden", "true");
    var path = document.createElementNS(ns, "path");
    path.setAttribute("d", kind === "dlc" ? "M19 9h-4V3H9v6H5l7 7 7-7zM5 18v2h14v-2H5z" : kind === "remove" ? "M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z" : "M22.7 19l-9.1-9.1c.9-2.3.4-5-1.5-6.9-2-2-5-2.4-7.4-1.3L9 6 6 9 1.6 4.7C.4 7.1.9 10.1 2.9 12.1c1.9 1.9 4.6 2.4 6.9 1.5l9.1 9.1c.4.4 1 .4 1.4 0l2.3-2.3c.5-.4.5-1.1.1-1.4z");
    svg.appendChild(path);
    btn.appendChild(svg);
    btn.appendChild(document.createElement("span"));
    // Steam can already show another game in this same bar before our next tick.
    // Check the live bar again when the asynchronous lookup completes.
    function isCurrent() {
      return findDesktopSlots().some(function (s) {
        var el = s.before.previousElementSibling;
        while (el && el !== btn) el = el.previousElementSibling;
        return !!el && s.overview.appid === state.appid;
      });
    }
    bindActivation(btn, function () {
      if (!isCurrent()) {
        scheduleTick(0);
        return false;
      }
      rememberOpener(btn);
      if (kind === "dlc") onDlcClick(state.appid);
      else if (kind === "remove") onRemoveClick(state.appid, isCurrent);
      else onFixClick(isCurrent);
    });
    return btn;
  }

  function mountDesktopButtons(slots) {
    if (state.destroyed) return;
    var keep = [];
    var focused = -1;
    var focusedKind = null;
    var wanted = [];
    if (state.appid !== null) {
      if (dlcToInstall()) wanted.push({ kind: "dlc", label: dlcButtonLabel() });
      if (state.fixes && state.fixes.length > 0) wanted.push({ kind: "fix", label: desktopFixLabel() });
      // Only for what was added: a bought game has nothing to remove.
      if (state.added === true) wanted.push({ kind: "remove", label: T("remove") });
    }
    if (wanted.length) {
      ensureStyle();
      for (var i = 0; i < slots.length; i++) {
        var s = slots[i];
        if (s.overview.appid !== state.appid) continue;
        var have = {};
        var el = s.before.previousElementSibling;
        for (; el && el.classList.contains(DESK_CLASS); el = el.previousElementSibling) {
          have[el.getAttribute("data-ltbpm-kind") || "fix"] = el;
        }
        var bar = s.group.parentElement && s.group.parentElement.parentElement;
        var barWidth = bar ? bar.getBoundingClientRect().width : Infinity;
        var next = s.before;
        // Right to left, so each missing button goes just before the one that follows it.
        for (var w = wanted.length - 1; w >= 0; w--) {
          var kind = wanted[w].kind;
          var label = wanted[w].label;
          var narrow = barWidth < (kind === "remove" ? DESK_REMOVE_COMPACT_BELOW : DESK_COMPACT_BELOW);
          var btn = have[kind];
          if (!btn) {
            btn = makeDesktopButton(s, kind);
            s.group.insertBefore(btn, next);
            // Steam drew the bar again and dropped the button that had the keyboard focus.
            if (state.deskFocused === i && state.deskFocusedKind === kind && !state.modal && (!document.activeElement || document.activeElement === document.body)) {
              btn.focus();
            }
          }
          next = btn;
          // Write only what changed: every write wakes our own MutationObserver.
          var text = btn.lastElementChild;
          if (text.textContent !== label) text.textContent = label;
          if (btn.title !== label) {
            btn.title = label;
            btn.setAttribute("aria-label", label);
          }
          if (btn.classList.contains("ltbpm-compact") !== narrow) btn.classList.toggle("ltbpm-compact", narrow);
          keep.push(btn);
          if (document.activeElement === btn) {
            focused = i;
            focusedKind = kind;
          }
        }
      }
    }
    state.deskFocused = focused;
    state.deskFocusedKind = focusedKind;
    removeDesktopButtons(keep);
  }

  function tickDesktop() {
    var slots = findDesktopSlots();
    if (!slots.length) {
      if (state.appid !== null) resetPage();
      return;
    }
    var appid = slots[0].overview.appid;
    if (state.appid !== appid) {
      if (state.modal && !(state.addFlow && state.addFlow.modal === state.modal)) closeModal(false);
      resetPage();
      state.appid = appid;
      state.overview = slots[0].overview;
      state.added = null;
      checkAdded(appid);
      loadFixes(appid, false);
      askDlc(appid);
      return;
    }
    mountDesktopButtons(slots);
    if (state.checkingAppId !== appid && Date.now() - state.lastPresenceAt > PRESENCE_REFRESH_MS) checkAdded(appid);
    if (
      !(state.fixFlow && state.fixFlow.appid === appid && !state.fixFlow.done) &&
      Date.now() - state.fixLoadedAt > FIXES_REFRESH_MS
    ) {
      loadFixes(appid, false);
    }
  }

  function runTick() {
    state.scheduled = null;
    try {
      tick();
    } catch (err) {
      log("tick error: " + err);
    }
  }

  function scheduleTick(delay) {
    if (state.scheduled) return;
    var wait = Math.max(delay || 0, TICK_MIN_MS - (Date.now() - state.lastTick));
    state.scheduled = setTimeout(runTick, wait);
  }

  function boot() {
    if (state.destroyed) return;
    ensureStyle();
    try {
      tick();
    } catch (err) {
      log("initial tick error: " + err);
    }
    try {
      if (typeof MutationObserver !== "undefined" && document.body) {
        state.observer = new MutationObserver(function () {
          scheduleTick(200);
        });
        state.observer.observe(document.body, { childList: true, subtree: true });
      }
    } catch (_) {}
    // Polling fallback: React route changes and Steam's CEF timer throttling.
    state.poll = setInterval(function () {
      scheduleTick(0);
    }, 1000);
  }

  var api = {
    state: state,
    refresh: function () {
      scheduleTick(0);
    },
    closeModal: function () {
      closeModal(true);
    },
    destroy: function () {
      if (state.destroyed) return;
      state.destroyed = true;
      document.removeEventListener("DOMContentLoaded", boot);
      try {
        if (state.scheduled) clearTimeout(state.scheduled);
        state.scheduled = null;
        if (state.poll) clearInterval(state.poll);
        if (state.observer) state.observer.disconnect();
      } catch (_) {}
      if (state.addFlow) cancelAddFlow(state.addFlow);
      if (state.fixFlow) {
        state.fixFlow.done = true;
        stopFixFlow(state.fixFlow, true);
      }
      state.revertFlow = null;
      cancelPresenceCheck();
      closeModal(false);
      cleanupRow();
      // The style and the flag belong to whoever took over meanwhile.
      if (window.__LuaToolsBpm !== api) return;
      var st = document.getElementById(STYLE_ID);
      if (st && st.parentElement) st.remove();
      window.__LuaToolsBpmReady = false;
    },
  };
  window.__LuaToolsBpm = api;
  window.__LuaToolsBpmReady = true;

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", boot);
  } else {
    boot();
  }
})();
