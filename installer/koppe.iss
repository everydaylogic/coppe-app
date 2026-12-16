; koppe のインストーラー。Inno Setup 6 で作る: ISCC /DVersion=1.2.3 installer\koppe.iss
; 管理者の許可がいらないよう、使っている人の分だけに入れる。

#ifndef Version
  #define Version "0.0.0"
#endif
#define Id "{8F0B4B52-6C1E-4C0B-9C55-6B6F70706501}"

[Setup]
AppId={{#Id}
AppName=koppe
AppVersion={#Version}
AppVerName=koppe {#Version}
AppPublisher=koppe
AppPublisherURL=https://github.com/everydaylogic/koppe-app
VersionInfoVersion={#Version}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\koppe
MinVersion=10.0
; 聞くことは「起動時に始めるか」と「高精度の読み取りを入れるか」だけにする
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
; 動いている koppe は、下の PrepareToInstall で終わらせる
CloseApplications=no
SetupIconFile=..\src\Koppe\koppe.ico
UninstallDisplayIcon={app}\koppe.exe
UninstallDisplayName=koppe
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
OutputDir=..\out
OutputBaseFilename=koppe-setup

[Languages]
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"

[Messages]
ja.WizardSelectTasks=koppe を入れます
ja.SelectTasksDesc=コピーしたものを覚えておき、選んで貼り付けるツールです。
ja.SelectTasksLabel2=よければ「入れる」を押してください。管理者の許可はいりません。
ja.FinishedHeadingLabel=koppe が入りました
ja.FinishedLabel=Altを押したまま V を押すと、いつでも開けます。%n%nkoppe は、画面右下の常駐アイコンで動き続けます。
ja.ClickFinish=「完了」を押してください。
ja.ConfirmUninstall=%1 を消しますか？
ja.UninstalledAll=%1 を消しました。

[Tasks]
Name: "startup"; Description: "パソコンの起動時に koppe も始める（おすすめ）"; Check: IsFirstTime
Name: "fine"; Description: "画面の文字の読み取りを、高精度にする（約20MB）"; Flags: unchecked

[InstallDelete]
Type: files; Name: "{app}\koppe-read.onnx"; Tasks: not fine

[Files]
Source: "..\publish\koppe.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\read\koppe-read.onnx"; DestDir: "{app}"; Flags: ignoreversion; Tasks: fine

[Icons]
Name: "{autoprograms}\koppe"; Filename: "{app}\koppe.exe"

[Registry]
; koppe の設定の「パソコンの起動時に koppe も始める」と同じ場所
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "koppe"; ValueData: """{app}\koppe.exe"""; Tasks: startup

[UninstallDelete]
; koppe の設定から追加した分
Type: files; Name: "{localappdata}\koppe\koppe-read.onnx"

[Run]
Filename: "{app}\koppe.exe"; Description: "koppe を始める"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

// 入れ直しや更新のときは、起動時に始めるかどうかを聞かず、koppe の設定のままにする
function IsFirstTime: Boolean;
begin
  Result := not RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#Id}_is1');
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID <> wpSelectTasks then Exit;
  WizardForm.NextButton.Caption := '入れる';
  // 更新のときは、今入っているかどうかに合わせておく（koppe の設定から外していることもある）
  if not IsFirstTime and not WizardSilent then
    WizardForm.TasksList.Checked[WizardForm.TasksList.Items.Count - 1] := FileExists(ExpandConstant('{app}\koppe-read.onnx'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  ExtractTemporaryFile('koppe.exe');
  Exec(ExpandConstant('{tmp}\koppe.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  Command, Data: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    Exec(ExpandConstant('{app}\koppe.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
    // 別の場所に置いた koppe.exe の分なら、触らない
    if RegQueryStringValue(HKCU, RunKey, 'koppe', Command) and (CompareText(Command, '"' + ExpandConstant('{app}\koppe.exe') + '"') = 0) then
      RegDeleteValue(HKCU, RunKey, 'koppe');
  end;
  Data := ExpandConstant('{localappdata}\koppe');
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) and DirExists(Data) then
    if MsgBox('コピーの履歴と、登録したものも消しますか？' + #13#10#13#10 + '「いいえ」なら残ります。もう一度 koppe を入れたときに、続きから使えます。',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(Data, True, True, True);
end;
