; Installeur de Track Anything (Inno Setup 6). Ne pas compiler à la main :
; install.ps1 compile l'app puis appelle ISCC avec /DAppVersion et /DSourceDir.
; App Rust (Tauri) : un seul exe, l'interface est dedans ; WebView2 vient avec Windows 10/11.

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
; Installation pour l'utilisateur courant, sans droits administrateur.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Track Anything
; Les mises à jour quittent aussi l'ancien dossier « Manage Everything » (supprimé plus bas).
UsePreviousAppDir=no
DisableProgramGroupPage=yes
DisableDirPage=auto
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile={#SourceDir}\Assets\AppIcon2.ico
UninstallDisplayIcon={app}\TrackAnything.exe
UninstallDisplayName=Track Anything
OutputDir=..\dist
OutputBaseFilename=TrackAnything-Setup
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
; Ancien dossier d'installation (avant le renommage) ; l'app C# à part est dans « Manage Everything CS », pas touchée.
Type: filesandordirs; Name: "{localappdata}\Programs\Manage Everything"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Track Anything"; Filename: "{app}\TrackAnything.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\AppIcon2.ico"
Name: "{userdesktop}\Track Anything"; Filename: "{app}\TrackAnything.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\AppIcon2.ico"; Tasks: desktopicon

[Run]
; Icône renommée (AppIcon2.ico) + rafraîchissement : sinon le cache d'icônes de Windows garde l'ancien logo.
Filename: "{sys}\ie4uinit.exe"; Parameters: "-show"; Flags: runhidden nowait
Filename: "{app}\TrackAnything.exe"; Description: "Lancer Track Anything"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Liens créés par LinkOldPath.
Type: files; Name: "{app}\ManageEverything.exe"
Type: dirifempty; Name: "{localappdata}\Programs\Manage Everything"

[Code]
var
  HadOldDir: Boolean;

// L'app reste dans la zone de notification : on la ferme avant de remplacer ou supprimer ses fichiers.
procedure CloseRunningApp();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM TrackAnything.exe /IM ManageEverything.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningApp();
  HadOldDir := DirExists(ExpandConstant('{localappdata}\Programs\Manage Everything'));
  Result := '';
end;

// Jusqu'à la 3.7, l'app relance son ancien chemin après la mise à jour (et les épingles le visent) :
// ce chemin mène à la nouvelle app par des liens, sans droits administrateur.
procedure LinkOldPath();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{cmd}'), ExpandConstant('/C mklink /H "{app}\ManageEverything.exe" "{app}\TrackAnything.exe" & mklink /J "{localappdata}\Programs\Manage Everything" "{app}"'), '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and HadOldDir then LinkOldPath();
end;

function InitializeUninstall(): Boolean;
begin
  CloseRunningApp();
  Result := True;
end;
