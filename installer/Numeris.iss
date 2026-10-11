#ifndef AppVersion
  #error AppVersion must be supplied by tools/build-installer.ps1.
#endif
#ifndef PublishDir
  #error PublishDir must be supplied by tools/build-installer.ps1.
#endif
#ifndef InstallerOutputDir
  #error InstallerOutputDir must be supplied by tools/build-installer.ps1.
#endif

[Setup]
; Keep this identity unchanged when releasing later versions.
AppId={{f359ee98-cb9d-43d7-8d49-6c9d6db4bcf5}
AppName=Numeris
AppVersion={#AppVersion}
AppPublisher=emmah
DefaultDirName={localappdata}\Programs\Numeris
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
OutputDir={#InstallerOutputDir}
OutputBaseFilename=Numeris-{#AppVersion}-Setup-x64
SetupIconFile=..\Numeris\Assets\Numeris.ico
UninstallDisplayIcon={app}\Numeris.exe
VersionInfoVersion={#AppVersion}.0
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "finnish"; MessagesFile: "compiler:Languages\Finnish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Numeris"; Filename: "{app}\Numeris.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\Numeris"; Filename: "{app}\Numeris.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Numeris.exe"; Description: "{cm:LaunchProgram,Numeris}"; Flags: nowait postinstall skipifsilent
