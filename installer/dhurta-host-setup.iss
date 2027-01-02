; Dhurta Host — Windows installer script
; Build locally:  iscc /DMyAppVersion=0.1.0 installer\dhurta-host-setup.iss
; CI runs this automatically via .github/workflows/release.yml on a v* tag push.

#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif

; Part of the icon file's name, taken from the artwork itself, so a new picture always gets a new name
#define IconTag Copy(GetSHA1OfFile(SourcePath + "..\host-agent\src\DhurtaHost\Resources\icon.ico"), 1, 8)
#define MyAppName      "Dhurta Host"
#define MyAppPublisher "Dhurta"
#define MyAppURL       "https://github.com/prashantkeshr/hstoct26.du.gtpg"
#define MyAppExeName   "DhurtaHost.exe"

[Setup]
AppId={{FA3C8E02-D4B7-4A9F-B521-3C6E9D2F0A84}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\DhurtaHost
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=dist
OutputBaseFilename=DhurtaHost-Setup-v{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64os
ArchitecturesAllowed=x64os
MinVersion=10.0.19041
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=..\host-agent\src\DhurtaHost\Resources\icon.ico
WizardImageFile=wizard.bmp
WizardSmallImageFile=wizard-small.bmp
; Tells Windows to read the icons again, so an update does not keep showing the old one
ChangesAssociations=yes
UninstallDisplayName={#MyAppName}
VersionInfoVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} — browser-based remote desktop

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked
Name: "startup";     Description: "Start automatically when Windows starts"; GroupDescription: "Startup:"

[Files]
; All runtime files (self-contained publish — includes .NET runtime DLLs)
; appsettings.json excluded here and handled separately below
Source: "publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion; Excludes: "appsettings.json"

; The icon under its own file name: Windows keeps a saved picture per file, and a new name gets a fresh one.
Source: "..\host-agent\src\DhurtaHost\Resources\icon.ico"; DestDir: "{app}"; DestName: "dhurta-{#IconTag}.ico"; Flags: ignoreversion

; Default config — always install fresh copy; user-modified values are in %AppData%
Source: "publish\appsettings.json"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}";             Filename: "{app}\{#MyAppExeName}"; AppUserModelID: "Dhurta.Host"; IconFilename: "{app}\dhurta-{#IconTag}.ico"
Name: "{commondesktop}\{#MyAppName}";     Filename: "{app}\{#MyAppExeName}"; AppUserModelID: "Dhurta.Host"; IconFilename: "{app}\dhurta-{#IconTag}.ico"; Check: DesktopIcon
Name: "{group}\Uninstall {#MyAppName}";   Filename: "{uninstallexe}"

[Registry]
; HKCU run key — starts the tray agent with Windows (no admin required at login time)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; \
  ValueType: string; ValueName: "DhurtaHost"; \
  ValueData: """{app}\{#MyAppExeName}"" --tray"; \
  Flags: uninsdeletevalue; Tasks: startup

[UninstallRun]
; Removes the task that reopens the app, before the app is taken away
Filename: "{sys}\schtasks.exe"; Parameters: "/delete /tn ""Dhurta Host keep open"" /f"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveKeepOpen"
; Removes the lock screen helper, if it was turned on
Filename: "{app}\{#MyAppExeName}"; Parameters: "--remove-service"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveHelper"

[Run]
; Starts the lock screen helper again after an update
Filename: "{sys}\sc.exe"; Parameters: "start DhurtaHostSecure"; Flags: runhidden; Check: HelperInstalled
Filename: "{app}\{#MyAppExeName}"; \
  Description: "Launch {#MyAppName} now"; \
  Flags: nowait postinstall skipifsilent
; An update started from the app opens it again. The update itself runs as administrator, so the app is
; opened through Explorer, which starts it as the normal user
Filename: "{win}\explorer.exe"; Parameters: """{app}\{#MyAppExeName}"""; Flags: nowait; Check: Relaunch

[Code]
// An update does not offer the tick box again, so an existing shortcut is rewritten too
function DesktopIcon: Boolean;
begin
  Result := WizardIsTaskSelected('desktopicon') or FileExists(ExpandConstant('{commondesktop}\{#MyAppName}.lnk'));
end;

function HelperInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\DhurtaHostSecure');
end;

// The helper runs the program being replaced, so it is stopped first
function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  Result := '';
  // So the app is not reopened while its files are being replaced
  DeleteFile(ExpandConstant('{userappdata}\DhurtaHost\keep-open.txt'));
  if HelperInstalled then
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop DhurtaHostSecure', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Sleep(3000);
  end;
end;

function Relaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;
