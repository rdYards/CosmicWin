; Per-user installer for CosmicWin. Never asks for administrator rights: it installs under
; %LOCALAPPDATA%\Programs, writes only to HKCU, and adds a normal entry to "Installed apps".
;
; Built by .github/workflows/release.yml:
;   ISCC.exe /DAppVersion=2.1.0-beta.1 /DNumericVersion=2.1.0 /DSourceDir=<self-contained publish folder>
;            /DOutputDir=<dir> installer\cosmicwin.iss

#ifndef AppVersion
  #error Pass /DAppVersion=x.y.z
#endif
#ifndef NumericVersion
  #define NumericVersion AppVersion
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=<folder holding CosmicWin.exe>
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

[Setup]
; Identifies the product for upgrades and uninstall. Never change it.
AppId={{6E0C6B0B-6C1E-4E0B-9B1D-3B6C2B7D8E21}
AppName=CosmicWin
AppVersion={#AppVersion}
AppVerName=CosmicWin {#AppVersion}
AppPublisher=CosmicWin contributors
AppPublisherURL=https://github.com/rdYards/CosmicWin
AppSupportURL=https://github.com/rdYards/CosmicWin/issues
AppUpdatesURL=https://github.com/rdYards/CosmicWin/releases
VersionInfoVersion={#NumericVersion}

; Per-user only: no UAC prompt, nothing outside the user's profile.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\CosmicWin
DisableProgramGroupPage=yes
DisableDirPage=auto
UsePreviousAppDir=yes

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

; Same name as the app's single-instance mutex (COSMICWIN_INSTANCE unset): setup and
; uninstall ask the user to quit a running CosmicWin instead of replacing files in use.
AppMutex=CosmicWin-cosmicwin-ipc

LicenseFile=..\LICENSE
SetupIconFile=..\src\CosmicWin.App\cosmicwin.ico
UninstallDisplayIcon={app}\CosmicWin.exe
UninstallDisplayName=CosmicWin
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=CosmicWin-Setup-{#AppVersion}

[Tasks]
Name: "autostart"; Description: "Start CosmicWin when I sign in to Windows"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{autoprograms}\CosmicWin"; Filename: "{app}\CosmicWin.exe"; Comment: "COSMIC-style tiling for Windows"

[Registry]
; The same value the tray menu's "Start at logon" writes, so the two stay in step.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "CosmicWin"; ValueData: """{app}\CosmicWin.exe"""; Tasks: autostart
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "CosmicWin"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\CosmicWin.exe"; Description: "Start CosmicWin now"; Flags: nowait postinstall skipifsilent

; The config and log in %APPDATA%\CosmicWin are the user's and are left in place on uninstall.
