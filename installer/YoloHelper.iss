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
english.UninstallOptionsTitle=Uninstall YoloHelper
chinesesimplified.UninstallOptionsTitle=卸载 YoloHelper
english.UninstallProjectChoice=Also delete my projects
chinesesimplified.UninstallProjectChoice=同时删除我创建的项目
english.UninstallProjectWarning=Leave the box clear to keep your projects. Selecting it permanently deletes project images, annotations, imported datasets, training dataset copies, and trained models.
chinesesimplified.UninstallProjectWarning=默认保留项目。勾选后将永久删除项目图片、标注、导入的数据集、训练数据集副本和训练好的模型。
english.ContinueUninstall=Continue uninstall
chinesesimplified.ContinueUninstall=继续卸载
english.UninstallProjectLaunchError=Could not open the project removal tool. Uninstall was stopped. Error code: %1
chinesesimplified.UninstallProjectLaunchError=无法打开项目删除工具，卸载已停止。错误代码：%1

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PayloadDir}\YoloHelper\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\ultralytics-*.zip"; DestDir: "{app}"; Flags: ignoreversion
Source: "InnoSetup-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "InnoSetup-Chinese-LICENSE.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\YoloHelper"; Filename: "{app}\YoloHelper.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\YoloHelper"; Filename: "{app}\YoloHelper.exe"; WorkingDir: "{app}"; Tasks: desktopicon
Name: "{app}\Uninstall YoloHelper"; Filename: "{uninstallexe}"; WorkingDir: "{app}"

[Run]
Filename: "{app}\YoloHelper.exe"; Description: "{cm:LaunchProgram,YoloHelper}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
var
  RemoveProjects: Boolean;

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

procedure ChooseUninstallOptions;
var
  Form: TSetupForm;
  Warning: TNewStaticText;
  Projects: TNewCheckBox;
  ContinueButton, CancelButton: TNewButton;
  Margin, Gap, ButtonWidth: Integer;
begin
  Form := CreateCustomForm(ScaleX(426), ScaleY(140), False, False);
  try
    Form.Caption := CustomMessage('UninstallOptionsTitle');
    Margin := ScaleX(16);
    Gap := ScaleX(8);

    Projects := TNewCheckBox.Create(Form);
    Projects.Parent := Form;
    Projects.Left := Margin;
    Projects.Top := ScaleY(14);
    Projects.Width := Form.ClientWidth - 2 * Margin;
    Projects.Height := ScaleY(20);
    Projects.Caption := CustomMessage('UninstallProjectChoice');
    Projects.Checked := False;

    Warning := TNewStaticText.Create(Form);
    Warning.Parent := Form;
    Warning.Left := Margin;
    Warning.Top := Projects.Top + Projects.Height + ScaleY(8);
    Warning.Width := Form.ClientWidth - 2 * Margin;
    Warning.Height := ScaleY(48);
    Warning.AutoSize := False;
    Warning.WordWrap := True;
    Warning.Caption := CustomMessage('UninstallProjectWarning');

    ContinueButton := TNewButton.Create(Form);
    ContinueButton.Parent := Form;
    ContinueButton.Caption := CustomMessage('ContinueUninstall');
    ContinueButton.ModalResult := mrOk;
    ContinueButton.Default := True;

    CancelButton := TNewButton.Create(Form);
    CancelButton.Parent := Form;
    CancelButton.Caption := SetupMessage(msgButtonCancel);
    CancelButton.ModalResult := mrCancel;
    CancelButton.Cancel := True;

    ButtonWidth := Form.CalculateButtonWidth([ContinueButton.Caption, CancelButton.Caption]);
    CancelButton.SetBounds(Form.ClientWidth - Margin - ButtonWidth,
      Form.ClientHeight - ScaleY(37), ButtonWidth, ScaleY(23));
    ContinueButton.SetBounds(CancelButton.Left - ButtonWidth - Gap,
      CancelButton.Top, ButtonWidth, CancelButton.Height);

    Form.ActiveControl := ContinueButton;
    Form.FlipAndCenterIfNeeded(True, nil, False);
    if Form.ShowModal() <> mrOk then
      Abort;
    RemoveProjects := Projects.Checked;
  finally
    Form.Free();
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if UninstallSilent then
    Exit;

  case CurUninstallStep of
    usAppMutexCheck: ChooseUninstallOptions;
    usUninstall:
      if RemoveProjects then
      begin
        if not Exec(ExpandConstant('{app}\YoloHelper.exe'), '--uninstall-projects',
          ExpandConstant('{app}'), SW_SHOWNORMAL, ewWaitUntilTerminated, ResultCode) then
        begin
          MsgBox(FmtMessage(CustomMessage('UninstallProjectLaunchError'), [IntToStr(ResultCode)]), mbError, MB_OK);
          Abort;
        end;
        if ResultCode <> 0 then
          Abort;
      end;
  end;
end;
