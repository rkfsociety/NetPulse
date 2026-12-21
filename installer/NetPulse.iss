#ifndef AppVersion
  #error AppVersion must be supplied
#endif
#ifndef PublishDir
  #define PublishDir "..\publish\standalone"
#endif
[Setup]
AppId={{038D459A-5E74-4935-938F-7C0651C78D45}
AppName=NetPulse
AppVersion={#AppVersion}
AppPublisher=rkfsociety
AppPublisherURL=https://github.com/rkfsociety/NetPulse
DefaultDirName={localappdata}\Programs\NetPulse
DefaultGroupName=NetPulse
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=NetPulse-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "netpulse-install.ini"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\NetPulse"; Filename: "{app}\NetPulse.App.exe"
Name: "{autodesktop}\NetPulse"; Filename: "{app}\NetPulse.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\NetPulse.App.exe"; Description: "{cm:LaunchProgram,NetPulse}"; Flags: nowait postinstall skipifsilent
