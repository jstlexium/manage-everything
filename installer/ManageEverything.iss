; Installeur de Track Anything (Inno Setup 6). Ne pas compiler à la main :
; install.ps1 compile l'app puis appelle ISCC avec /DAppVersion et /DSourceDir.
; Le .NET et le Windows App SDK sont embarqués dans l'app (self-contained) : rien d'autre à installer.

#ifndef AppVersion
  #define AppVersion "0.0.0.0"
#endif
#ifndef SourceDir
  #error SourceDir manquant : lancer install.ps1
#endif

[Setup]
; Ne jamais changer AppId : c'est lui qui fait qu'un nouveau setup met à jour l'ancienne installation.
AppId={{6E3B1C52-9A47-4D0B-B8F1-2C7E5D9A4F13}
AppName=Track Anything
AppVersion={#AppVersion}
AppVerName=Track Anything {#AppVersion}
AppPublisher=Tino
VersionInfoVersion={#AppVersion}
; Installation pour l'utilisateur courant, sans droits administrateur (même dossier que l'ancien install.ps1).
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Manage Everything
DisableProgramGroupPage=yes
DisableDirPage=auto
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile={#SourceDir}\Assets\AppIcon2.ico
UninstallDisplayIcon={app}\ManageEverything.exe
UninstallDisplayName=Track Anything
OutputDir=..\dist
OutputBaseFilename=ManageEverything-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci sur le Bureau"; GroupDescription: "Raccourcis :"

[InstallDelete]
; Anciens raccourcis d'avant le renommage en Track Anything (ex-Manage Everything, puis Track Everything).
Type: files; Name: "{userprograms}\Manage Everything.lnk"
Type: files; Name: "{userdesktop}\Manage Everything.lnk"
Type: files; Name: "{userprograms}\Track Everything.lnk"
Type: files; Name: "{userdesktop}\Track Everything.lnk"
; Repart d'un dossier propre à chaque mise à jour (l'app ne stocke rien dedans).
Type: filesandordirs; Name: "{app}\*"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Track Anything"; Filename: "{app}\ManageEverything.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\AppIcon2.ico"
Name: "{userdesktop}\Track Anything"; Filename: "{app}\ManageEverything.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\AppIcon2.ico"; Tasks: desktopicon

[Run]
; Icône renommée (AppIcon2.ico) + rafraîchissement : sinon le cache d'icônes de Windows garde l'ancien logo.
Filename: "{sys}\ie4uinit.exe"; Parameters: "-show"; Flags: runhidden nowait
Filename: "{app}\ManageEverything.exe"; Description: "Lancer Track Anything"; Flags: nowait postinstall skipifsilent

[Code]
// L'app reste dans la zone de notification : on la ferme avant de remplacer ou supprimer ses fichiers.
procedure CloseRunningApp();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ManageEverything.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningApp();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseRunningApp();
  Result := True;
end;
