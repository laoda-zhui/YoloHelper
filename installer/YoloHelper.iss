#ifndef AppVersion
  #error AppVersion must be defined
#endif
#ifndef PayloadDir
  #error PayloadDir must be defined
#endif
#ifndef OutputDir
  #error OutputDir must be defined
#endif

[Setup]
AppId={{E5770C82-3D28-46A9-95DA-F46972D4288A}
AppName=YoloHelper
AppVersion={#AppVersion}
AppPublisher=YoloHelper
AppPublisherURL=https://github.com/laoda-zhui/YoloHelper
DefaultDirName={localappdata}\Programs\YoloHelper
UninstallFilesDir={app}\uninstall
UninstallDisplayIcon={app}\YoloHelper.exe
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.14393
DisableProgramGroupPage=yes
WizardStyle=modern
SetupIconFile=..\Assets\YoloHelper.ico
OutputDir={#OutputDir}
OutputBaseFilename=YoloHelper-{#AppVersion}-win-x64-setup
VersionInfoVersion={#AppVersion}
Compression=lzma2
SolidCompression=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[CustomMessages]
english.NewerVersionInstalled=A newer version of YoloHelper is already in this folder. Use the latest installer to upgrade or reinstall.
chinesesimplified.NewerVersionInstalled=此文件夹已安装较新版本的 YoloHelper。请使用最新版安装包升级或重新安装。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PayloadDir}\YoloHelper\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\ultralytics-*.zip"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\YoloHelper"; Filename: "{app}\YoloHelper.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\YoloHelper"; Filename: "{app}\YoloHelper.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\YoloHelper.exe"; Description: "{cm:LaunchProgram,YoloHelper}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  InstalledVersion, SetupVersion: Int64;
begin
  Result := '';
  if GetPackedVersion(ExpandConstant('{app}\YoloHelper.exe'), InstalledVersion) and
     StrToVersion('{#AppVersion}', SetupVersion) and
     (ComparePackedVersion(InstalledVersion, SetupVersion) > 0) then
    Result := CustomMessage('NewerVersionInstalled');
end;
