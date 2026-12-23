; Installazione di ConnectionMonitor (Inno Setup 6).
; Installa l'app e il servizio di Windows in Program Files, con il runtime .NET incluso: non serve altro.
; Il servizio ha l'avvio manuale: lo accende l'app quando si apre e si ferma da solo quando la si chiude.
;
; Si compila dopo aver pubblicato app e servizio (vedi .github/workflows/release.yml):
;   iscc /DAppVersion=1.0.0 installer\ConnectionMonitor.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define ServiceName "ConnectionMonitor"
#define PublishDir "..\artifacts\publish"

[Setup]
AppId={{7F3C2A61-4E8B-4F5D-9C1A-2B6E8D0F4A37}
AppName=ConnectionMonitor
AppVersion={#AppVersion}
AppPublisher=ConnectionMonitor
DefaultDirName={autopf}\ConnectionMonitor
; Cartella fissa: fuori da Program Files un utente qualsiasi potrebbe sostituire l'exe del servizio, che gira
; con i privilegi di sistema.
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\artifacts\installer
OutputBaseFilename=ConnectionMonitor-Setup-{#AppVersion}
SetupIconFile=..\src\ConnectionMonitor.App\Assets\app.ico
UninstallDisplayIcon={app}\App\ConnectionMonitor.App.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\app\*"; DestDir: "{app}\App"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PublishDir}\service\*"; DestDir: "{app}\Service"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\ConnectionMonitor"; Filename: "{app}\App\ConnectionMonitor.App.exe"
Name: "{autodesktop}\ConnectionMonitor"; Filename: "{app}\App\ConnectionMonitor.App.exe"; Tasks: desktopicon

[Run]
; Registra il servizio (o ne aggiorna il percorso se c'era già), ad avvio manuale e con riavvio in caso di crash.
Filename: "{sys}\sc.exe"; Parameters: "create {#ServiceName} binPath= ""\""{app}\Service\ConnectionMonitor.Service.exe\"""" start= demand DisplayName= ConnectionMonitor"; Flags: runhidden; Check: not ServiceExists
Filename: "{sys}\sc.exe"; Parameters: "config {#ServiceName} binPath= ""\""{app}\Service\ConnectionMonitor.Service.exe\"""" start= demand"; Flags: runhidden; Check: ServiceExists
Filename: "{sys}\sc.exe"; Parameters: "description {#ServiceName} ""Monitora la connessione di rete (latenza, perdita, interruzioni) per l'app ConnectionMonitor."""; Flags: runhidden
; Gli utenti collegati al PC possono avviarlo e fermarlo: così l'app, senza privilegi, lo accende e lo spegne.
Filename: "{sys}\sc.exe"; Parameters: "sdset {#ServiceName} D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPWPLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)"; Flags: runhidden
Filename: "{sys}\sc.exe"; Parameters: "failure {#ServiceName} reset= 86400 actions= restart/60000/restart/60000/restart/60000"; Flags: runhidden
Filename: "{app}\App\ConnectionMonitor.App.exe"; Description: "{cm:LaunchProgram,ConnectionMonitor}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM ConnectionMonitor.App.exe"; Flags: runhidden; RunOnceId: "StopApp"
Filename: "{sys}\sc.exe"; Parameters: "stop {#ServiceName}"; Flags: runhidden waituntilterminated; RunOnceId: "StopService"
Filename: "{sys}\sc.exe"; Parameters: "delete {#ServiceName}"; Flags: runhidden; RunOnceId: "DeleteService"

[Code]
function ServiceExists(): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\sc.exe'), 'query {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

{ Prima di copiare i file: chiude l'app e ferma il servizio, altrimenti i file in uso non si sovrascrivono. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code, I: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ConnectionMonitor.App.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if ServiceExists() then
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, Code);
    for I := 1 to 30 do
    begin
      Exec(ExpandConstant('{cmd}'), ExpandConstant('/C {sys}\sc.exe query {#ServiceName} | {sys}\find.exe "STOPPED"'), '', SW_HIDE, ewWaitUntilTerminated, Code);
      if Code = 0 then Break;
      Sleep(1000);
    end;
  end;
  Result := '';
end;
