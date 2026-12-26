; BetterLuaTools - single-file setup (.exe), built with Inno Setup 6.
; Build:  powershell -ExecutionPolicy Bypass -File scripts\New-Installer.ps1 -Version 1.0.0
; (which runs ISCC.exe /DAppVersion=1.0.0 installer\BetterLuaTools.iss)
;
; What it does:
;  1. Extracts the BetterLuaTools payload (scripts, patched LuaTools.dll, patched BetterSteamTools
;     DLLs, frontends, docs) into {app} plus the unmodified official prerequisites under {app}\prereq
;     (LuaTools 1.3.4 portable zip, BetterSteamTools v1.1.1 Release zip) - offline bootstrap.
;  2. Runs install.ps1 -Bootstrap (elevated): backs up originals, installs the patched LuaTools.dll +
;     bpm-mod, replaces OpenSteamTool.dll/dwmapi.dll in Steam, disables the BST updater in
;     opensteamtool.toml, relaunches LuaTools and Steam (Big Picture) as the normal desktop user.
;  3. Registers "BetterLuaTools" in Apps & Features; uninstalling runs uninstall.ps1 first to restore
;     the original LuaTools/Steam files (and removes a TOML created from scratch).

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#define AppName "BetterLuaTools"
#define AppPublisher "brafLake"
#define AppURL "https://github.com/brafLake/BetterLuaTools"

[Setup]
AppId={{7C1E2A54-5B7D-4E3C-9A11-0B7E5D2C4F88}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup - Steam Big Picture (GamepadUI) fork of LuaTools with hot-add/hot-remove and game fixes
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=BetterLuaTools-win-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupLogging=yes
CloseApplications=no
UninstallDisplayName={#AppName} {#AppVersion}
UninstallDisplayIcon={uninstallexe}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[CustomMessages]
english.InstallingMod=Installing BetterLuaTools... This can restart LuaTools and Steam (Big Picture).
brazilianportuguese.InstallingMod=Instalando o BetterLuaTools... Isso pode reiniciar o LuaTools e a Steam (Big Picture).
english.InstallFailed=BetterLuaTools installation failed (exit code %1).%n%nThe log is at:%n%2
brazilianportuguese.InstallFailed=A instalacao do BetterLuaTools falhou (codigo %1).%n%nO log esta em:%n%2
english.UninstallingMod=Restoring the original LuaTools and Steam files...
brazilianportuguese.UninstallingMod=Restaurando os arquivos originais do LuaTools e da Steam...
english.UninstallFailed=Could not fully restore the original files (exit code %1).%n%nThe log is at:%n%2
brazilianportuguese.UninstallFailed=Nao foi possivel restaurar tudo (codigo %1).%n%nO log esta em:%n%2
english.UninstallShortcut=Uninstall BetterLuaTools
brazilianportuguese.UninstallShortcut=Desinstalar o BetterLuaTools

[Files]
Source: "..\install.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\uninstall.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.pt-BR.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.es.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.zh-CN.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.ru.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\licenses\GPL-3.0.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\doc\*"; DestDir: "{app}\doc"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\frontend\luatools.js"; DestDir: "{app}\frontend"; Flags: ignoreversion
Source: "..\frontend\luatools-bpm.js"; DestDir: "{app}\frontend"; Flags: ignoreversion
Source: "..\build\LuaTools.dll"; DestDir: "{app}\build"; Flags: ignoreversion
Source: "..\build\bst\OpenSteamTool.dll"; DestDir: "{app}\build\bst"; Flags: ignoreversion
Source: "..\build\bst\dwmapi.dll"; DestDir: "{app}\build\bst"; Flags: ignoreversion
Source: "..\bst\btl-hotadd.patch"; DestDir: "{app}\bst"; Flags: ignoreversion
Source: "..\bst\build-bst-release.ps1"; DestDir: "{app}\bst"; Flags: ignoreversion
Source: "..\scripts\Test-InstallScripts.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
; Unmodified official prerequisites for the offline bootstrap (install.ps1 looks in prereq\ first).
Source: "..\build\prereq\LuaTools-win-Portable.zip"; DestDir: "{app}\prereq"; Flags: ignoreversion
Source: "..\build\prereq\OpenSteamTool-v1.1.1-Release.zip"; DestDir: "{app}\prereq"; Flags: ignoreversion

[Icons]
Name: "{group}\{cm:UninstallShortcut}"; Filename: "{uninstallexe}"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\backup"
Type: files; Name: "{app}\install.log"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  LogPath, Cmd: String;
begin
  if CurStep = ssPostInstall then
  begin
    LogPath := ExpandConstant('{app}\install.log');
    WizardForm.StatusLabel.Caption := CustomMessage('InstallingMod');
    // Run the installer payload elevated (setup already runs as administrator) with output logged.
    Cmd := '/c ""powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\install.ps1') + '" -Bootstrap > "' + LogPath + '" 2>&1"';
    if not Exec('cmd.exe', Cmd, ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) then
      MsgBox(FmtMessage(CustomMessage('InstallFailed'), ['-1', LogPath]), mbError, MB_OK)
    else if Code <> 0 then
      MsgBox(FmtMessage(CustomMessage('InstallFailed'), [IntToStr(Code), LogPath]), mbError, MB_OK);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  LogPath, Cmd: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    // Restore the original LuaTools.dll and Steam DLLs/TOML BEFORE the uninstaller removes {app}.
    LogPath := ExpandConstant('{userappdata}\BetterLuaTools-uninstall.log');
    Cmd := '/c ""powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\uninstall.ps1') + ' > "' + LogPath + '" 2>&1"';
    if Exec('cmd.exe', Cmd, ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) then
    begin
      if Code <> 0 then
        MsgBox(FmtMessage(CustomMessage('UninstallFailed'), [IntToStr(Code), LogPath]), mbError, MB_OK);
    end;
  end;
end;