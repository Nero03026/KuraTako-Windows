[CustomMessages]
; Included by KuraTako.iss, after ScoopRemoval.iss. Once the user has confirmed the uninstall, a form lists what
; KuraTako leaves behind and lets the user tick what to delete as well; every option starts unticked, and silent
; uninstalls delete nothing.
zhtw.UninstallOptionsTitle=移除 KuraTako
zhtw.UninstallOptionsIntro=KuraTako 的程式檔案即將移除。下列項目預設保留；要一併移除的請勾選，然後按「繼續」。
zhtw.UninstallOptionsContinue=繼續
zhtw.RemoveDataOption=刪除 KuraTako 的資料目錄
zhtw.RemoveDataDetail=%1%n包括所有資料庫實例與其中的資料、設定、日誌，以及從官方網站下載的 PHP 與 Node.js。刪除後無法復原；保留的話，之後重新安裝 KuraTako 會繼續使用。
zhtw.RemoveEnvironmentOption=移除 KuraTako 設定的環境變數
zhtw.RemoveEnvironmentDetail=從使用者的 PATH 移除預設 PHP 與 Node.js 的資料夾，並移除 KuraTako 設定的 PHP_INI_SCAN_DIR。之後新開的終端機會改用 PATH 中的其他版本（如果有）。
zhtw.RemoveScoopOption=移除 Scoop 與以 Scoop 安裝的所有程式
zhtw.RemoveScoopDetail=位置：%1%n%2%n包括 KuraTako 以外的軟體。如果還有其他用途需要 Scoop，請不要勾選。
zhtw.PurgeScoopOption=一併刪除各程式的保留資料（persist 資料夾）
zhtw.PurgeScoopDetail=例如 PHP 的 php.ini 與 Scoop 版資料庫的預設資料。KuraTako 的資料庫實例不在這裡。
zhtw.DataBusy=下列程式仍在使用 KuraTako 的資料目錄（例如仍在執行的資料庫，或以預設 PHP、Node.js 執行的開發伺服器）：%n%n%1%n要結束這些程式並刪除資料目錄嗎？選「否」則保留資料目錄。
zhtw.DataBusyManual=下列程式無法自動結束（例如以系統管理員身分執行）：%n%n%1%n請在工作管理員結束這些程式後按「重試」；按「取消」則保留資料目錄。
zhtw.DataRemovalFailed=KuraTako 的資料目錄沒有完全刪除，通常是有檔案仍在使用中。%n%n請重新開機後手動刪除這個資料夾：%n%1

#ifndef EnvironmentKey
  #define EnvironmentKey "Environment"
#endif

[Code]
// What the user chose on the form; all False for a silent uninstall.
var
  RemoveDataChosen, RemoveEnvironmentChosen, RemoveScoopChosen, PurgeScoopChosen: Boolean;
  RemoveDataCheck, RemoveEnvironmentCheck, RemoveScoopCheck, PurgeScoopCheck: TNewCheckBox;

const
  // Tests compile these scripts with another key (/DEnvironmentKey=...), so the real PATH stays untouched.
  EnvironmentKey = '{#EnvironmentKey}';
  BroadcastWindow = $FFFF;
  SettingChangeMessage = $001A;
  AbortIfHung = $0002;

function SendMessageTimeout(Wnd: HWND; Msg: UINT; AWParam: WPARAM; ALParam: String; Flags, Timeout: UINT; var Answer: DWORD_PTR): LRESULT;
  external 'SendMessageTimeoutW@user32.dll stdcall';

// What the System Properties dialog sends: Explorer rereads the variables, so the terminals it starts get them.
procedure BroadcastEnvironmentChange();
var
  Answer: DWORD_PTR;
begin
  SendMessageTimeout(BroadcastWindow, SettingChangeMessage, 0, 'Environment', AbortIfHung, 5000, Answer);
end;

// The data folder: StoragePaths in src/KuraTako.Core/Storage/Storage.cs. KURATAKO_HOME is for development only and
// is not followed here.
function KuraTakoDataDir(): String;
begin
  Result := ExpandConstant('{localappdata}\KuraTako');
end;

// The junction new terminals reach PHP or Node.js through: RuntimeDefaults.LinkDirectory in
// src/KuraTako.Core/Runtimes/RuntimeDefaults.cs.
function RuntimeLink(const Runtime: String): String;
begin
  Result := KuraTakoDataDir() + '\runtimes\' + Runtime + '\current';
end;

// RuntimeDefaults.PathEntries: Node.js also puts its bin folder on PATH.
function KuraTakoPathEntries(): TArrayOfString;
begin
  SetArrayLength(Result, 3);
  Result[0] := RuntimeLink('php');
  Result[1] := RuntimeLink('node');
  Result[2] := RuntimeLink('node') + '\bin';
end;

// RuntimeDefaults.IniScanDirectory.
function KuraTakoIniScanDirectory(): String;
begin
  Result := RuntimeLink('php') + '\cli;' + RuntimeLink('php') + '\cli\conf.d';
end;

function NoPathEntries(): TArrayOfString;
begin
  SetArrayLength(Result, 0);
end;

function NormalizePathEntry(const Entry: String): String;
begin
  Result := RemoveBackslashUnlessRoot(Trim(RemoveQuotes(Trim(Entry))));
end;

function StartsWithFolder(const Path, Folder: String): Boolean;
var
  Prefix: String;
begin
  Prefix := AddBackslash(Folder);
  Result := (CompareText(Path, Folder) = 0) or (CompareText(Copy(Path, 1, Length(Prefix)), Prefix) = 0);
end;

function UserPathHas(const Exact, Folders: TArrayOfString): Boolean;
var
  Path, Entry: String;
  Entries: TArrayOfString;
  I, J: Integer;
begin
  Result := False;
  if not RegQueryStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'Path', Path) then Exit;
  Entries := StringSplit(Path, [';'], stAll);
  for I := 0 to GetArrayLength(Entries) - 1 do
  begin
    Entry := NormalizePathEntry(Entries[I]);
    if Entry = '' then Continue;
    for J := 0 to GetArrayLength(Exact) - 1 do
      if CompareText(Entry, Exact[J]) = 0 then Result := True;
    for J := 0 to GetArrayLength(Folders) - 1 do
      if StartsWithFolder(Entry, Folders[J]) then Result := True;
  end;
end;

// Takes the entries equal to one of Exact, or inside one of Folders, off the user PATH; every other entry stays as
// written. Written back as REG_EXPAND_SZ, as Windows keeps PATH, so entries like %USERPROFILE%\bin still expand.
// Returns whether PATH changed.
function RemoveUserPathEntries(const Exact, Folders: TArrayOfString): Boolean;
var
  Path, Entry: String;
  Entries, Kept: TArrayOfString;
  I, J: Integer;
  Drop: Boolean;
begin
  Result := False;
  if not RegQueryStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'Path', Path) then Exit;
  Entries := StringSplit(Path, [';'], stAll);
  for I := 0 to GetArrayLength(Entries) - 1 do
  begin
    Entry := NormalizePathEntry(Entries[I]);
    Drop := False;
    if Entry <> '' then
    begin
      for J := 0 to GetArrayLength(Exact) - 1 do
        if CompareText(Entry, Exact[J]) = 0 then Drop := True;
      for J := 0 to GetArrayLength(Folders) - 1 do
        if StartsWithFolder(Entry, Folders[J]) then Drop := True;
    end;
    if Drop then
      Result := True
    else
      AddLine(Kept, Entries[I]);
  end;
  if Result then Result := RegWriteExpandStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'Path', StringJoin(';', Kept));
end;

function IsKuraTakoIniScanDirectory(): Boolean;
var
  Value: String;
begin
  Result := RegQueryStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'PHP_INI_SCAN_DIR', Value) and
    (CompareText(Trim(Value), KuraTakoIniScanDirectory()) = 0);
end;

function HasKuraTakoEnvironment(): Boolean;
begin
  Result := UserPathHas(KuraTakoPathEntries(), NoPathEntries()) or IsKuraTakoIniScanDirectory();
end;

// The PHP_INI_SCAN_DIR Scoop sets for the PHP its php shim runs, as RuntimeDefaults.Clear restores it: that PHP's
// cli folders. Empty without such a shim. A .shim file reads: path = "C:\...\apps\php85\current\php.exe"
function ScoopIniScanDirectory(): String;
var
  Lines: TArrayOfString;
  I, Equals: Integer;
  Target, Cli: String;
begin
  Result := '';
  if not LoadStringsFromFile(AddBackslash(UserScoopRoot()) + 'shims\php.shim', Lines) then Exit;
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    Equals := Pos('=', Lines[I]);
    if (Equals > 0) and (CompareText(Trim(Copy(Lines[I], 1, Equals - 1)), 'path') = 0) then
    begin
      Target := RemoveQuotes(Trim(Copy(Lines[I], Equals + 1, MaxInt)));
      Cli := AddBackslash(ExtractFileDir(Target)) + 'cli';
      if DirExists(Cli) then Result := Cli + ';' + Cli + '\conf.d';
      Exit;
    end;
  end;
end;

// Undoes what "設為預設" did: KuraTako's folders leave the user PATH, and PHP_INI_SCAN_DIR, when it is still
// KuraTako's, goes back to what Scoop sets for its PHP (if one is left), as RuntimeDefaults.Clear does.
function RemoveKuraTakoEnvironment(): Boolean;
var
  Scoop: String;
begin
  Result := RemoveUserPathEntries(KuraTakoPathEntries(), NoPathEntries());
  if IsKuraTakoIniScanDirectory() then
  begin
    Scoop := ScoopIniScanDirectory();
    if Scoop <> '' then
      RegWriteStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'PHP_INI_SCAN_DIR', Scoop)
    else
      RegDeleteValue(HKEY_CURRENT_USER, EnvironmentKey, 'PHP_INI_SCAN_DIR');
    Result := True;
  end;
end;

// " Port 8000, 5173" for the TCP ports the process listens on, empty for none or when Windows can't be asked.
function ListeningPorts(Service: Variant; const Id: Integer): String;
var
  Connections, Connection: Variant;
  Number: Integer;
  I: Integer;
  Port: String;
begin
  Result := '';
  try
    Connections := Service.ExecQuery('SELECT LocalPort FROM MSFT_NetTCPConnection WHERE State = 2 AND OwningProcess = ' + IntToStr(Id));
    for I := 0 to Connections.Count - 1 do
    begin
      Connection := Connections.ItemIndex(I);
      Number := Connection.LocalPort;
      Port := IntToStr(Number);
      if Pos(' ' + Port + ',', ' ' + Result + ',') = 0 then
      begin
        if Result <> '' then Result := Result + ', ';
        Result := Result + Port;
      end;
    end;
  except
    Result := '';
  end;
  if Result <> '' then Result := ' Port ' + Result;
end;

// "php.exe（PID 11552）Port 8000" for every process started from Folder or naming it on its command line (a
// database server from Scoop whose data lives in an instance folder, a PHP or Node.js dev server started through
// the runtimes junctions), one per line; empty when there is none or Windows can't be asked. Ids gets
// " /PID 11552 /PID 22320" for taskkill.
function ProcessesUsing(const Folder: String; var Ids: String): String;
var
  Locator, Service, Network, Processes, Process: Variant;
  Prefix, Path, CommandLine, Name: String;
  Id: Integer;
  I: Integer;
begin
  Result := '';
  Ids := '';
  Prefix := Lowercase(AddBackslash(Folder));
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    Processes := Service.ExecQuery('SELECT Name, ProcessId, ExecutablePath, CommandLine FROM Win32_Process');
    for I := 0 to Processes.Count - 1 do
    begin
      Process := Processes.ItemIndex(I);
      Path := '';
      CommandLine := '';
      if not VarIsNull(Process.ExecutablePath) then Path := Process.ExecutablePath;
      if not VarIsNull(Process.CommandLine) then CommandLine := Process.CommandLine;
      Path := Lowercase(Path);
      CommandLine := Lowercase(CommandLine);
      if (Copy(Path, 1, Length(Prefix)) = Prefix) or (Pos(Prefix, CommandLine) > 0) then
      begin
        Name := Process.Name;
        Id := Process.ProcessId;
        if VarIsEmpty(Network) then Network := Locator.ConnectServer('.', 'root\StandardCimv2');
        Result := Result + '  ' + Name + '（PID ' + IntToStr(Id) + '）' + ListeningPorts(Network, Id) + #13#10;
        Ids := Ids + ' /PID ' + IntToStr(Id);
      end;
    end;
  except
    Result := '';
    Ids := '';
  end;
end;

// Waits up to Seconds for nothing to use Folder any more; returns what still does.
function WaitUntilUnused(const Folder: String; const Seconds: Integer; var Ids: String): String;
var
  I: Integer;
begin
  Result := ProcessesUsing(Folder, Ids);
  for I := 1 to Seconds * 2 do
  begin
    if Result = '' then Exit;
    Sleep(500);
    Result := ProcessesUsing(Folder, Ids);
  end;
end;

// Deletes the data folder once nothing uses it. What still runs from it (database servers, PHP or Node.js dev
// servers holding a port) is ended when the user agrees; what can't be ended is left to Task Manager. Cancelling
// keeps the folder. DelTree removes the runtimes junctions without looking inside them, so the PHP or Node.js
// they point to stays.
procedure RemoveDataFolder();
var
  Folder, Busy, Ids: String;
  ResultCode: Integer;
begin
  Folder := KuraTakoDataDir();
  if not DirExists(Folder) then Exit;
  Busy := ProcessesUsing(Folder, Ids);
  if Busy <> '' then
  begin
    if SuppressibleMsgBox(FmtMessage(CustomMessage('DataBusy'), [Busy]), mbConfirmation, MB_YESNO, IDNO) <> IDYES then Exit;
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F' + Ids, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    // An ended process can hold its files a little longer.
    Busy := WaitUntilUnused(Folder, 15, Ids);
  end;
  while Busy <> '' do
  begin
    if SuppressibleMsgBox(FmtMessage(CustomMessage('DataBusyManual'), [Busy]), mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then Exit;
    Busy := WaitUntilUnused(Folder, 5, Ids);
  end;
  if not DelTree(Folder, True, True, True) then
    SuppressibleMsgBox(FmtMessage(CustomMessage('DataRemovalFailed'), [Folder]), mbError, MB_OK, IDOK);
end;

// A word-wrapped explanation under an option; returns where the next control goes.
function AddDetail(Form: TSetupForm; const Caption: String; const Left, Top, Width: Integer): Integer;
var
  Text: TNewStaticText;
begin
  Text := TNewStaticText.Create(Form);
  Text.Parent := Form;
  Text.AutoSize := False;
  Text.WordWrap := True;
  Text.ShowAccelChar := False;
  Text.SetBounds(Left, Top, Width, ScaleY(16));
  Text.Caption := Caption;
  Text.AdjustHeight();
  Result := Top + Text.Height;
end;

function AddOption(Form: TSetupForm; const Caption: String; const Left, Top, Width: Integer): TNewCheckBox;
begin
  Result := TNewCheckBox.Create(Form);
  Result.Parent := Form;
  Result.Caption := Caption;
  Result.SetBounds(Left, Top, Width, ScaleY(20));
end;

// The variables point into the data folder: deleting it ticks them too, which the user can still untick.
procedure RemoveDataClicked(Sender: TObject);
begin
  if (RemoveEnvironmentCheck <> nil) and RemoveDataCheck.Checked then RemoveEnvironmentCheck.Checked := True;
end;

procedure RemoveScoopClicked(Sender: TObject);
begin
  PurgeScoopCheck.Enabled := RemoveScoopCheck.Checked;
  if not RemoveScoopCheck.Checked then PurgeScoopCheck.Checked := False;
end;

// Offers only what is there. The uninstall goes on whatever is ticked, so the form has no Cancel; closing it
// any other way removes nothing more.
procedure ChooseUninstallOptions();
var
  Form: TSetupForm;
  Button: TNewButton;
  Margin, Indent, Width, Top, ButtonWidth: Integer;
  HasData, HasEnvironment, HasScoop: Boolean;
begin
  HasData := DirExists(KuraTakoDataDir());
  HasEnvironment := HasKuraTakoEnvironment();
  HasScoop := HasUserScoop();
  if not (HasData or HasEnvironment or HasScoop) then Exit;

  Form := CreateCustomForm(500, 400, False, False);
  try
    Form.Caption := CustomMessage('UninstallOptionsTitle');
    Form.BorderIcons := [];
    Margin := ScaleX(16);
    Indent := ScaleX(20);
    Width := Form.ClientWidth - 2 * Margin;
    Top := AddDetail(Form, CustomMessage('UninstallOptionsIntro'), Margin, ScaleY(16), Width) + ScaleY(14);

    if HasData then
    begin
      RemoveDataCheck := AddOption(Form, CustomMessage('RemoveDataOption'), Margin, Top, Width);
      Top := AddDetail(Form, FmtMessage(CustomMessage('RemoveDataDetail'), [KuraTakoDataDir()]),
        Margin + Indent, Top + RemoveDataCheck.Height + ScaleY(2), Width - Indent) + ScaleY(12);
    end;
    if HasEnvironment then
    begin
      RemoveEnvironmentCheck := AddOption(Form, CustomMessage('RemoveEnvironmentOption'), Margin, Top, Width);
      Top := AddDetail(Form, CustomMessage('RemoveEnvironmentDetail'),
        Margin + Indent, Top + RemoveEnvironmentCheck.Height + ScaleY(2), Width - Indent) + ScaleY(12);
    end;
    if HasData then RemoveDataCheck.OnClick := @RemoveDataClicked;
    if HasScoop then
    begin
      RemoveScoopCheck := AddOption(Form, CustomMessage('RemoveScoopOption'), Margin, Top, Width);
      RemoveScoopCheck.OnClick := @RemoveScoopClicked;
      Top := AddDetail(Form, FmtMessage(CustomMessage('RemoveScoopDetail'), [UserScoopRoot(), DescribeScoopApps(UserScoopRoot())]),
        Margin + Indent, Top + RemoveScoopCheck.Height + ScaleY(2), Width - Indent) + ScaleY(8);
      PurgeScoopCheck := AddOption(Form, CustomMessage('PurgeScoopOption'), Margin + Indent, Top, Width - Indent);
      PurgeScoopCheck.Enabled := False;
      Top := AddDetail(Form, CustomMessage('PurgeScoopDetail'),
        Margin + 2 * Indent, Top + PurgeScoopCheck.Height + ScaleY(2), Width - 2 * Indent) + ScaleY(12);
    end;

    Button := TNewButton.Create(Form);
    Button.Parent := Form;
    Button.Caption := CustomMessage('UninstallOptionsContinue');
    Button.ModalResult := mrOk;
    Button.Default := True;
    ButtonWidth := Form.CalculateButtonWidth([Button.Caption]);
    Button.SetBounds(Form.ClientWidth - Margin - ButtonWidth, Top + ScaleY(4), ButtonWidth, ScaleY(23));
    Form.ClientHeight := Button.Top + Button.Height + ScaleY(16);
    Form.ActiveControl := Button;

    if Form.ShowModal() = mrOk then
    begin
      RemoveDataChosen := HasData and RemoveDataCheck.Checked;
      RemoveEnvironmentChosen := HasEnvironment and RemoveEnvironmentCheck.Checked;
      RemoveScoopChosen := HasScoop and RemoveScoopCheck.Checked;
      PurgeScoopChosen := RemoveScoopChosen and PurgeScoopCheck.Checked;
    end;
  finally
    RemoveDataCheck := nil;
    RemoveEnvironmentCheck := nil;
    RemoveScoopCheck := nil;
    PurgeScoopCheck := nil;
    Form.Free();
  end;
end;

// After KuraTako's own files are gone, so nothing of KuraTako still holds a file open. Scoop goes first: its
// removal waits for the programs running from it, database servers among them, which may use the data folder.
procedure ApplyUninstallOptions();
var
  ScoopRoot: String;
  EnvironmentChanged: Boolean;
begin
  EnvironmentChanged := False;
  if RemoveScoopChosen then
  begin
    ScoopRoot := UserScoopRoot();
    // "scoop uninstall scoop" leaves the PATH entries apps added (it looks for them in the wrong folder) and,
    // when it stops early, its shims folder: neither points anywhere now.
    if RemoveScoop(PurgeScoopChosen) and
      RemoveUserPathEntries([AddBackslash(ScoopRoot) + 'shims'], [AddBackslash(ScoopRoot) + 'apps']) then
      EnvironmentChanged := True;
  end;
  if RemoveEnvironmentChosen and RemoveKuraTakoEnvironment() then EnvironmentChanged := True;
  if EnvironmentChanged then BroadcastEnvironmentChange();
  if RemoveDataChosen then RemoveDataFolder();
end;

<event('CurUninstallStepChanged')>
procedure UninstallOptionsStepChanged(CurUninstallStep: TUninstallStep);
begin
  if UninstallSilent() then Exit;
  case CurUninstallStep of
    usUninstall: ChooseUninstallOptions();
    usPostUninstall: ApplyUninstallOptions();
  end;
end;
