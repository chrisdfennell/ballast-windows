; Ballast for Windows installer (Inno Setup 6).
; Installs for the current user only, so it needs no admin rights.
; Build: iscc /DAppVersion=1.2.3 /DSourceExe=..\publish\Ballast.exe installer\Ballast.iss

#ifndef AppVersion
  #define AppVersion "1.3.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\publish\Ballast.exe"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{6F0B3C2E-4A8D-4E57-9B1E-BA11A5700001}
AppName=Ballast
AppVersion={#AppVersion}
AppVerName=Ballast {#AppVersion}
AppPublisher=Ballast for Windows
AppPublisherURL=https://github.com/chrisdfennell/ballast-windows
AppSupportURL=https://github.com/chrisdfennell/ballast-windows/issues
AppUpdatesURL=https://github.com/chrisdfennell/ballast-windows/releases
AppComments=Docker containers on your NAS, from the Windows system tray. A Windows port of Ballast by Bryan Manio.
DefaultDirName={localappdata}\Programs\Ballast
DefaultGroupName=Ballast
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
LicenseFile=..\LICENSE
SetupIconFile=..\src\Ballast.Windows\ballast.ico
UninstallDisplayIcon={app}\Ballast.exe
UninstallDisplayName=Ballast
OutputDir={#OutputDir}
OutputBaseFilename=Ballast-Setup-{#AppVersion}-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Close a running copy before upgrading or uninstalling.
AppMutex=Local\Ballast
CloseApplications=force
RestartApplications=no
VersionInfoVersion={#AppVersion}

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "Ballast.exe"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\NOTICE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\nas\*"; DestDir: "{app}\nas"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Ballast"; Filename: "{app}\Ballast.exe"
Name: "{autoprograms}\Ballast (demo)"; Filename: "{app}\Ballast.exe"; Parameters: "--demo"
Name: "{autodesktop}\Ballast"; Filename: "{app}\Ballast.exe"; Tasks: desktopicon

[Registry]
; Ballast adds this itself when "Start with Windows" is on; remove it on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Ballast"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\Ballast.exe"; Description: "Start Ballast now"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Takes Ballast's notifications and their registration with Windows away.
Filename: "{app}\Ballast.exe"; Parameters: "--cleanup-notifications"; RunOnceId: "CleanupNotifications"; Flags: runhidden waituntilterminated

[UninstallDelete]
; Settings and history live in %APPDATA%\Ballast and are kept, so a reinstall picks them up.
Type: files; Name: "{app}\ballast.log"
