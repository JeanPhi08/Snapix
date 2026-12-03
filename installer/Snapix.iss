; Inno Setup script for Snapix
; Build: iscc /DAppVersion=1.0.0 /DPublishDir=..\publish installer\Snapix.iss

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish"
#endif

#define AppName "Snapix"
#define AppExe "Snapix.exe"

[Setup]
AppId={{6F3E2A91-5B7C-4D1E-9A8F-2C4B7E1D9F30}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Snapix
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Per-user install by default: no administrator rights needed.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\out
OutputBaseFilename=Snapix-Setup-{#AppVersion}
SetupIconFile=..\src\Snapix\Assets\snapix.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no
ShowLanguageDialog=no

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "startup"; Description: "Lancer Snapix au démarrage de Windows"; GroupDescription: "Options :"
Name: "printscreen"; Description: "Utiliser la touche Impr. écran pour Snapix (au lieu de l'Outil Capture de Windows)"; GroupDescription: "Options :"
Name: "desktopicon"; Description: "Créer une icône sur le Bureau"; GroupDescription: "Raccourcis :"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Snapix"; ValueData: """{app}\{#AppExe}"" --background"; Flags: uninsdeletevalue; Tasks: startup
Root: HKCU; Subkey: "Control Panel\Keyboard"; ValueType: dword; ValueName: "PrintScreenKeyForSnippingEnabled"; ValueData: 0; Flags: uninsdeletevalue; Tasks: printscreen

[Run]
Filename: "{app}\{#AppExe}"; Description: "Lancer Snapix maintenant"; Flags: nowait postinstall skipifsilent
; Silent install = automatic update: restart Snapix in the background.
Filename: "{app}\{#AppExe}"; Parameters: "--background --updated"; Flags: nowait; Check: WizardSilent

[UninstallRun]
Filename: "{cmd}"; Parameters: "/C taskkill /F /IM Snapix.exe & taskkill /F /IM Snapix-Portable*"; Flags: runhidden; RunOnceId: "KillSnapix"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
procedure KillRunning();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{cmd}'), '/C taskkill /F /IM Snapix.exe & taskkill /F /IM Snapix-Portable*', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(300);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  KillRunning();
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  StartupValue: String;
begin
  // Keep the app's own setting in sync: if the user unticked "startup", remove an older Run entry.
  if (CurStep = ssPostInstall) and (not WizardIsTaskSelected('startup')) then
  begin
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Snapix', StartupValue) then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Snapix');
  end;
end;
