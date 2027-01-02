; Builds RichEMU-Setup-<version>.exe from the finished program folder.
; usage: ISCC /DAppVersion=0.1.0 /DSource=<folder with RichEMU.exe> installer\RichEMU.iss
[Setup]
; Never change AppId: it is how an update finds the installed copy.
AppId={{5B7B0E52-3C0B-4B8E-9A55-6C2C9B7E1F40}
AppName=RichEMU
AppVersion={#AppVersion}
AppVerName=RichEMU {#AppVersion}
AppPublisher=RichEMU
VersionInfoVersion={#AppVersion}
; For this Windows user only, so no administrator password is needed.
PrivilegesRequired=lowest
DefaultDirName={autopf}\RichEMU
DisableProgramGroupPage=yes
DisableDirPage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=RichEMU-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
SetupIconFile=..\src\RichEmu.App\Assets\RichEMU.ico
UninstallDisplayIcon={app}\RichEMU.exe
WizardStyle=modern
WizardImageFile=side.bmp
DisableWelcomePage=no
; Every open RichEMU holds this mutex. Setup waits for it, so an update never closes a running game.
AppMutex=RichEMU-Running
; Offers to close anything else that is using RichEMU's files.
CloseApplications=yes

[Messages]
WelcomeLabel2=This installs RichEMU, for playing games from Nintendo, Sega, Sony and Microsoft consoles and handhelds.%n%nYou supply your own games.
FinishedLabel=RichEMU is installed. Open it and choose the folder that holds your games.

[Tasks]
Name: desktopicon; Description: "Put RichEMU on the &desktop"

[InstallDelete]
; Engine files from an older version must not be mixed with new ones.
Type: filesandordirs; Name: "{app}\engines"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{autoprograms}\RichEMU"; Filename: "{app}\RichEMU.exe"
Name: "{autodesktop}\RichEMU"; Filename: "{app}\RichEMU.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\RichEMU.exe"; Description: "Open RichEMU"; Flags: nowait postinstall skipifsilent
; When RichEMU updated itself, open it again.
Filename: "{app}\RichEMU.exe"; Flags: nowait; Check: Reopen

[UninstallDelete]
; A downloaded update that was never installed.
Type: filesandordirs; Name: "{userappdata}\RichEMU\updates"

; Saves, settings and artwork are in %APPDATA%\RichEMU. Uninstalling leaves them, so progress is never lost by accident.

[Code]
function Reopen: Boolean;
begin
  Result := ExpandConstant('{param:REOPEN|0}') = '1';
end;
