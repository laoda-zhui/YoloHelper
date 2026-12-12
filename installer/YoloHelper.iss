#ifndef AppVersion
  #error AppVersion must be defined
#endif
#ifndef PayloadDir
  #error PayloadDir must be defined
#endif
#ifndef OutputDir
  #error OutputDir must be defined
#endif
#define YoloHelperAppId "{{E5770C82-3D28-46A9-95DA-F46972D4288A}"

[Setup]
AppId={#YoloHelperAppId}
AppName=YoloHelper
AppVersion={#AppVersion}
AppPublisher=YoloHelper
AppPublisherURL=https://github.com/laoda-zhui/YoloHelper
DefaultDirName={localappdata}\Programs\YoloHelper
UsePreviousAppDir=yes
DisableDirPage=no
AlwaysShowDirOnReadyPage=yes
UninstallFilesDir={app}\uninstall
UninstallDisplayName=YoloHelper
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
english.UpgradeTitle=Upgrade YoloHelper
chinesesimplified.UpgradeTitle=升级 YoloHelper
english.UpgradeDescription=Upgrade the existing copy in this folder.
chinesesimplified.UpgradeDescription=在原目录升级已安装的 YoloHelper。
english.UpgradeButton=&Upgrade
chinesesimplified.UpgradeButton=升级(&U)
english.RepairTitle=Repair YoloHelper
chinesesimplified.RepairTitle=修复 YoloHelper
english.RepairDescription=Restore app files and shortcuts for the installed version.
chinesesimplified.RepairDescription=修复当前版本的程序文件、卸载入口和快捷方式。
english.RepairButton=&Repair
chinesesimplified.RepairButton=修复(&R)
english.KeepProjects=Your projects, datasets, models, and settings will be kept.
chinesesimplified.KeepProjects=已有项目、数据集、模型和设置会保留。
english.InstalledVersionLabel=Installed version: v%1
chinesesimplified.InstalledVersionLabel=当前版本：v%1
english.PackageVersionLabel=Installer version: v%1
chinesesimplified.PackageVersionLabel=安装包版本：v%1
english.InstallBlockedTitle=Installation blocked
chinesesimplified.InstallBlockedTitle=无法继续安装
english.NewerVersionInstalled=This folder contains a newer version of YoloHelper. Use an up-to-date installer.
chinesesimplified.NewerVersionInstalled=此文件夹中的 YoloHelper 版本更高，请使用更新的安装包。
english.UnreadableInstalledVersion=Setup could not read the version of YoloHelper.exe in this folder. Check that the file is readable or select another folder.
chinesesimplified.UnreadableInstalledVersion=无法读取此文件夹中 YoloHelper.exe 的版本。请检查文件能否读取，或选择其他文件夹。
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
type
  TInstallAction = (iaInstall, iaUpgrade, iaRepair, iaDowngrade, iaUnreadable);

var
  RemoveProjects: Boolean;
  MaintainRegisteredCopy: Boolean;
  ReadyAction: TInstallAction;

procedure InitializeWizard;
var
  RegisteredDir, UninstallKey: String;
begin
  UninstallKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' +
    ExpandConstant('{#YoloHelperAppId}') + '_is1';
  MaintainRegisteredCopy :=
    RegQueryStringValue(HKCU, UninstallKey, 'Inno Setup: App Path', RegisteredDir) and
    (CompareText(AddBackslash(RegisteredDir), AddBackslash(WizardDirValue())) = 0) and
    FileExists(AddBackslash(WizardDirValue()) + 'YoloHelper.exe');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := MaintainRegisteredCopy and
    ((PageID = wpWelcome) or (PageID = wpSelectDir) or (PageID = wpSelectTasks));
end;

function GetInstallAction(var InstalledVersionText: String): TInstallAction;
var
  ExePath: String;
  InstalledVersion, SetupVersion: Int64;
  Comparison: Integer;
begin
  InstalledVersionText := '';
  ExePath := AddBackslash(WizardDirValue()) + 'YoloHelper.exe';
  if not GetPackedVersion(ExePath, InstalledVersion) then
  begin
    if FileExists(ExePath) then
      Result := iaUnreadable
    else
      Result := iaInstall;
    Exit;
  end;

  InstalledVersionText := VersionToStr(InstalledVersion);
  if Copy(InstalledVersionText, Length(InstalledVersionText) - 1, 2) = '.0' then
    SetLength(InstalledVersionText, Length(InstalledVersionText) - 2);
  StrToVersion('{#AppVersion}', SetupVersion);
  Comparison := ComparePackedVersion(SetupVersion, InstalledVersion);
  if Comparison > 0 then
    Result := iaUpgrade
  else if Comparison = 0 then
    Result := iaRepair
  else
    Result := iaDowngrade;
end;

function InstallBlockMessage(Action: TInstallAction): String;
begin
  Result := '';
  case Action of
    iaDowngrade: Result := CustomMessage('NewerVersionInstalled');
    iaUnreadable: Result := CustomMessage('UnreadableInstalledVersion');
  end;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  InstalledVersion, BlockMessage: String;
begin
  ReadyAction := GetInstallAction(InstalledVersion);
  Result := FmtMessage(CustomMessage('PackageVersionLabel'), ['{#AppVersion}']);
  if InstalledVersion <> '' then
    Result := FmtMessage(CustomMessage('InstalledVersionLabel'), [InstalledVersion]) + NewLine + Result;

  BlockMessage := InstallBlockMessage(ReadyAction);
  if BlockMessage <> '' then
    Result := Result + NewLine + NewLine + BlockMessage;
  Result := Result + NewLine + NewLine + MemoDirInfo;
  if MemoTasksInfo <> '' then
    Result := Result + NewLine + NewLine + MemoTasksInfo;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID <> wpReady then
    Exit;

  case ReadyAction of
    iaUpgrade:
      begin
        WizardForm.Caption := CustomMessage('UpgradeTitle');
        WizardForm.PageNameLabel.Caption := CustomMessage('UpgradeTitle');
        WizardForm.PageDescriptionLabel.Caption := CustomMessage('UpgradeDescription');
        WizardForm.ReadyLabel.Caption := CustomMessage('KeepProjects');
        WizardForm.NextButton.Caption := CustomMessage('UpgradeButton');
      end;
    iaRepair:
      begin
        WizardForm.Caption := CustomMessage('RepairTitle');
        WizardForm.PageNameLabel.Caption := CustomMessage('RepairTitle');
        WizardForm.PageDescriptionLabel.Caption := CustomMessage('RepairDescription');
        WizardForm.ReadyLabel.Caption := CustomMessage('KeepProjects');
        WizardForm.NextButton.Caption := CustomMessage('RepairButton');
      end;
    iaDowngrade, iaUnreadable:
      begin
        WizardForm.PageNameLabel.Caption := CustomMessage('InstallBlockedTitle');
        WizardForm.PageDescriptionLabel.Caption := '';
        WizardForm.ReadyLabel.Caption := '';
        WizardForm.NextButton.Enabled := False;
      end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  InstalledVersion: String;
begin
  Result := InstallBlockMessage(GetInstallAction(InstalledVersion));
  if InstalledVersion <> '' then
    Log('YoloHelper executable v' + InstalledVersion + '; installer v{#AppVersion}.');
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
