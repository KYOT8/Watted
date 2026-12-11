; Watted installer (Inno Setup 6)
; Build: scripts\build.ps1  (or: ISCC.exe /DAppVersion=1.0.0 installer\Watted.iss)

#ifndef AppVersion
  #define AppVersion "1.9.2"
#endif

#define AppName "Watted"
#define AppExe "Watted.exe"
#define AppAuthor "Maciej Adamczyk (KYOTO)"
; Repository address
#define AppURL "https://github.com/KYOT8/Watted"

[Setup]
; Fixed application ID - do NOT change between versions (updates replace the previous one)
AppId={{6E1B8C2A-4F7D-4C1E-9A3B-57D2E0B9F1A4}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppAuthor}
AppCopyright=© 2026 {#AppAuthor}
VersionInfoCompany={#AppAuthor}
VersionInfoCopyright=© 2026 {#AppAuthor}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup

; C:\Program Files\Watted (can be changed in the wizard)
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=no

; Administrator rights needed for Program Files and the PawnIO driver
PrivilegesRequired=admin
; Only Watted's own settings in %AppData% are removed on uninstall - intentional
UsedUserAreasWarning=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 1809 or newer (.NET 8 requirement)
MinVersion=10.0.17763

; Detects the running app (same name as in App.xaml.cs)
AppMutex=Watted_SingleInstance_7F3A
CloseApplications=yes
RestartApplications=no

SetupIconFile=..\Assets\watted.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
LicenseFile=..\LICENSE
WizardStyle=modern
DisableWelcomePage=no
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
OutputDir=..\dist
OutputBaseFilename=Watted-Setup-{#AppVersion}

#ifdef Sign
; Signs the installer and uninstaller (the "signtool" command is passed in by scripts\build.ps1)
SignTool=signtool
SignedUninstaller=yes
#endif

[Languages]
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
polish.WelcomeLabel2=Ten kreator zainstaluje [name/ver] na Twoim komputerze.%n%nRazem z programem zostanie zainstalowany bezpłatny sterownik PawnIO, potrzebny do odczytu mocy i temperatury procesora. Nic więcej nie trzeba pobierać.
english.WelcomeLabel2=This will install [name/ver] on your computer.%n%nThe free PawnIO driver, needed to read CPU power and temperature, will be installed as well. Nothing else needs to be downloaded.

[CustomMessages]
polish.AutostartTask=Uruchamiaj Watted razem z systemem Windows
english.AutostartTask=Start Watted with Windows
polish.OtherGroup=Inne:
english.OtherGroup=Other:
polish.InstallingPawnIo=Instalowanie sterownika PawnIO…
english.InstallingPawnIo=Installing the PawnIO driver…

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "{cm:AutostartTask}"; GroupDescription: "{cm:OtherGroup}"; Flags: unchecked

[Files]
; Watted.exe + native WPF libraries
Source: "..\build\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
; Official, signed PawnIO installer (downloaded by scripts\build.ps1)
Source: "redist\PawnIO_setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: not IsPawnIoInstalled

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{tmp}\PawnIO_setup.exe"; Parameters: "-install -silent"; StatusMsg: "{cm:InstallingPawnIo}"; Flags: waituntilterminated runhidden; Check: not IsPawnIoInstalled
Filename: "{app}\{#AppExe}"; Parameters: "--register-autostart"; Flags: waituntilterminated runhidden; Tasks: autostart
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
; Removes the autostart task from Task Scheduler
Filename: "{app}\{#AppExe}"; Parameters: "--unregister-autostart"; Flags: waituntilterminated runhidden; RunOnceId: "RemoveAutostart"

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\Watted"

[Code]
function IsPawnIoInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\PawnIO');
end;

// "Uninstall" in Windows Settings runs Watted.exe --uninstall instead of the Inno uninstaller.
// The Inno uninstaller copies itself to %TEMP% as an unsigned .tmp file, which Smart App Control
// in Windows 11 may block. unins000.exe stays as a fallback.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Key, Exe: String;
begin
  if CurStep = ssPostInstall then
  begin
    Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E1B8C2A-4F7D-4C1E-9A3B-57D2E0B9F1A4}_is1';
    Exe := '"' + ExpandConstant('{app}\{#AppExe}') + '"';
    RegWriteStringValue(HKLM64, Key, 'UninstallString', Exe + ' --uninstall');
    RegWriteStringValue(HKLM64, Key, 'QuietUninstallString', Exe + ' --uninstall --quiet');
  end;
end;
