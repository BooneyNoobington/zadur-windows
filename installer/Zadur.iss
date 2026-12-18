; Zadur für Windows – Inno Setup 6 Installer Script
; Per-user installation by default (no admin rights needed), optional all-users dialog.
; Bundles self-contained .NET 10, WinUI 3 / Windows App SDK 2.7, WebView2 Editor, and MinGit.

#ifndef MyAppVersion
  #define MyAppVersion "1.2.0-beta.2"
#endif

#ifndef PublishDir
  #define PublishDir "..\publish\Zadur-1.2.0-beta.2-win-x64"
#endif

#define MyAppName "Zadur"
#define MyAppPublisher "Zadur"
#define MyAppURL "https://github.com/BooneyNoobington/zadur-windows"
#define MyAppExeName "Zadur.exe"

[Setup]
AppId={{8E5F8F9C-6F36-4B7A-9F2F-1C3E6E24B891}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=..\LICENSE
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\releases
OutputBaseFilename=Zadur-Setup-{#MyAppVersion}-win-x64
SetupIconFile=..\src\Zadur.App\Assets\Zadur.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
german.TaskExplorer=„Mit Zadur öffnen“ zum Windows-Explorer hinzufügen (.crea / .stet)
english.TaskExplorer=Add "Open with Zadur" to Windows Explorer (.crea / .stet)
german.TaskDesktop=Desktop-Verknüpfung erstellen
english.TaskDesktop=Create a desktop shortcut
german.LaunchApp=Zadur jetzt starten
english.LaunchApp=Launch Zadur now

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "explorercontext"; Description: "{cm:TaskExplorer}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\Zadur.ico"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\Zadur.ico"; Tasks: desktopicon

[Registry]
; Per-user or all-users Explorer context menu on .crea and .stet book folders (removed cleanly on uninstall)
Root: HKA; Subkey: "Software\Classes\Directory\shell\ZadurOpen"; ValueType: string; ValueName: ""; ValueData: "Mit Zadur öffnen"; Flags: uninsdeletekey; Tasks: explorercontext
Root: HKA; Subkey: "Software\Classes\Directory\shell\ZadurOpen"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\Assets\Zadur.ico"; Tasks: explorercontext
Root: HKA; Subkey: "Software\Classes\Directory\shell\ZadurOpen"; ValueType: string; ValueName: "AppliesTo"; ValueData: "System.FileName:""*.crea"" OR System.FileName:""*.stet"""; Tasks: explorercontext
Root: HKA; Subkey: "Software\Classes\Directory\shell\ZadurOpen\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: explorercontext

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent
