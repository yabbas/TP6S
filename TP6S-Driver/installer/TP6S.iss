; Inno Setup 6 script for the TP6-S Windows printer.
; Build with build.ps1 (publishes the self-contained exe into payload\ first).

#define AppName      "TP6-S Printer"
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define PrinterName  "TP6-S"
#define Port         "8631"

[Setup]
AppId={{28DFEF07-4D40-479C-AA76-1F379475C77F}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
DefaultDirName={autopf}\TP6S
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
InfoBeforeFile=before.txt
OutputDir=..\dist
OutputBaseFilename=TP6S-Printer-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\tp6s.exe
SetupLogging=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "payload\tp6s.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "setup.ps1";        DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md";     DestDir: "{app}"; Flags: ignoreversion

[INI]
Filename: "{autoprograms}\TP6-S printer status.url"; Section: "InternetShortcut"; Key: "URL"; String: "http://127.0.0.1:{#Port}/"

[UninstallDelete]
Type: files; Name: "{autoprograms}\TP6-S printer status.url"

[Run]
Filename: "{app}\tp6s.exe"; Parameters: "test-page"; Description: "Print a test page (the TP6-S must be on and paired)"; \
  Flags: postinstall runasoriginaluser nowait skipifsilent unchecked
Filename: "http://127.0.0.1:{#Port}/"; Description: "Open the printer status page"; \
  Flags: postinstall shellexec runasoriginaluser nowait skipifsilent unchecked

[Code]
function PowerShell(const Script, Args: String): Integer;
var
  Code: Integer;
begin
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + Script + '" ' + Args,
      '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Code := -1;
  Log(Format('setup.ps1 %s -> %d', [Args, Code]));
  Result := Code;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  { Stop a running service (this install or an older script install) so its exe can be replaced }
  ExtractTemporaryFile('setup.ps1');
  PowerShell(ExpandConstant('{tmp}\setup.ps1'), 'stop -AppDir "' + ExpandConstant('{app}') + '"');
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Script: String;
begin
  if CurStep <> ssPostInstall then Exit;
  Script := ExpandConstant('{app}\setup.ps1');

  WizardForm.StatusLabel.Caption := 'Registering the TP6-S print service...';
  if PowerShell(Script, 'register -AppDir "' + ExpandConstant('{app}') + '"') <> 0 then
    SuppressibleMsgBox('The sign-in task could not be registered. The service will not start automatically.' + #13#10 +
      'Details: ' + ExpandConstant('{%TEMP}\tp6s-setup.log'), mbError, MB_OK, IDOK);

  { Start the service now, as the signed-in user (it keeps its settings in that user's profile) }
  ExecAsOriginalUser(ExpandConstant('{app}\tp6s.exe'), 'serve', ExpandConstant('{app}'), SW_HIDE, ewNoWait, Code);

  WizardForm.StatusLabel.Caption := 'Adding the {#PrinterName} printer...';
  Code := PowerShell(Script, 'printer -Port {#Port} -PrinterName "{#PrinterName}"');
  if Code = 2 then
    SuppressibleMsgBox('The TP6-S print service did not start, so the printer was not added.' + #13#10 +
      'Sign out and back in, then run Setup again.', mbError, MB_OK, IDOK)
  else if Code <> 0 then
    SuppressibleMsgBox('The "{#PrinterName}" printer could not be added.' + #13#10 +
      'Details: ' + ExpandConstant('{%TEMP}\tp6s-setup.log'), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    PowerShell(ExpandConstant('{app}\setup.ps1'),
      'uninstall -AppDir "' + ExpandConstant('{app}') + '" -PrinterName "{#PrinterName}"');
end;
