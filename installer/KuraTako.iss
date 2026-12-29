; KuraTako for Windows installer (Inno Setup 7). Build via: dotnet build installer -c Release -p:Platform=x64|ARM64
#ifndef AppVersion
  #error AppVersion is not defined: build through installer\KuraTako.Installer.proj
#endif
#ifndef Arch
  #error Arch is not defined (x64 or arm64): build through installer\KuraTako.Installer.proj
#endif
#ifndef SourceDir
  #error SourceDir is not defined: build through installer\KuraTako.Installer.proj
#endif
#ifndef EnvironmentKey
  #define EnvironmentKey "Environment"
#endif

#define AppName "KuraTako"
#define AppExe "KuraTako.exe"
#define AppUrl "https://github.com/Nero03026/KuraTako-Windows"
#define BrandNavy "#2C5282"
#define WizardBig "Assets\WizardImage-128.png,Assets\WizardImage-160.png,Assets\WizardImage-192.png,Assets\WizardImage-256.png,Assets\WizardImage-320.png"
#define WizardSmall "Assets\WizardSmallImage-58.png,Assets\WizardSmallImage-72.png,Assets\WizardSmallImage-87.png,Assets\WizardSmallImage-116.png,Assets\WizardSmallImage-145.png"

[Setup]
AppId={{69F059CD-F23B-4FFD-ABFC-5717C3A80310}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=KuraTako
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} 安裝程式
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
MinVersion=10.0.19041
#if Arch == "x64"
SetupArchitecture=x64
#elif Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
  #error Unsupported Arch: {#Arch}
#endif
OutputBaseFilename={#AppName}-{#AppVersion}-win-{#Arch}-setup
SetupIconFile=..\src\KuraTako.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dynamic windows11
WizardImageFile={#WizardBig}
WizardSmallImageFile={#WizardSmall}
WizardImageFileDynamicDark={#WizardBig}
WizardSmallImageFileDynamicDark={#WizardSmall}
WizardImageStretch=no
WizardImageBackColor={#BrandNavy}
WizardImageBackColorDynamicDark={#BrandNavy}
ShowLanguageDialog=no
DisableReadyPage=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "zhtw"; MessagesFile: "compiler:Languages\ChineseTraditional.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Renamed to KuraTako.RuntimeShim.exe in 1.3.0.
Type: files; Name: "{app}\KuraTako.NodeShim.exe"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Messages]
zhtw.SelectDirDesc=要將 [name] 安裝在哪裡？
zhtw.SelectDirLabel3=安裝程式會將 [name] 安裝到下列資料夾。
zhtw.SelectDirBrowseLabel=按「下一步」繼續；如果要改用其他資料夾，請按「瀏覽」。
zhtw.WizardSelectTasks=選擇其他工作
zhtw.SelectTasksDesc=要一併執行哪些工作？
zhtw.SelectTasksLabel2=選擇安裝 [name] 時要一併執行的工作，然後按「安裝」。
zhtw.FinishedHeadingLabel=[name] 安裝完成
zhtw.FinishedLabel=[name] 已安裝到您的電腦。%n之後可以從「開始」功能表開啟。
zhtw.ClickFinish=按「完成」結束安裝程式。
zhtw.ConfirmUninstall=確定要移除 %1 嗎？%n%n接下來可以選擇是否一併刪除資料庫實例、設定等資料；預設都會保留。
zhtw.UninstalledAll=%1 已從您的電腦移除。

[CustomMessages]
zhtw.AdditionalIcons=其他捷徑：
zhtw.CloseAppBeforeUninstall=KuraTako 正在執行。%n%n請先結束 KuraTako，再按「重試」繼續解除安裝。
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
zhtw.RemoveScoopApps=以 Scoop 安裝的程式（%1 個）：%2
zhtw.RemoveScoopAppsSome=以 Scoop 安裝的程式共 %1 個，包括：%2
zhtw.RemoveScoopNoApps=目前沒有以 Scoop 安裝的程式。
zhtw.ScoopRemoved=Scoop 已移除。%n%n這個資料夾只留下各程式的保留資料，如果不再需要，可以手動刪除：%n%1
zhtw.ScoopKept=沒有移除 Scoop。%n%n之後如果要移除，請在 PowerShell 執行：%nscoop uninstall scoop
zhtw.ScoopRemovalFailed=Scoop 沒有完全移除，通常是有檔案仍在使用中。%n%n請重新開機後在 PowerShell 執行 scoop uninstall scoop；如果已經找不到 scoop 命令，可以直接刪除這個資料夾：%n%1
zhtw.ScoopScriptTitle=移除 Scoop
zhtw.ScoopScriptBusy=下列程式從 Scoop 的資料夾執行（包括經由 KuraTako 預設版本執行的 PHP 與 Node.js），要先結束才能移除 Scoop：
zhtw.ScoopScriptEnd=按 Enter 結束這些程式並繼續移除（例如 php artisan serve、npm run dev 等開發伺服器會停止）；輸入 n 再按 Enter 則不移除 Scoop。
zhtw.ScoopScriptTaskManager=上列程式無法自動結束（例如以系統管理員身分執行）。已開啟工作管理員：請在「詳細資料」頁籤依 PID 找到這些程式，選取後按「結束工作」。
zhtw.ScoopScriptWaiting=正在等待這些程式完全結束（最多 3 分鐘）…
zhtw.ScoopScriptRetry=結束這些程式後按 Enter 重新檢查；輸入 n 再按 Enter 則不移除 Scoop。
zhtw.ScoopScriptRemoving=正在移除 Scoop 與以 Scoop 安裝的程式…
zhtw.ScoopScriptFailed=Scoop 沒有完全移除，原因請見上方訊息。按 Enter 關閉這個視窗。

[Code]
var
  RemoveDataChosen, RemoveEnvironmentChosen, RemoveScoopChosen, PurgeScoopChosen: Boolean;
  RemoveDataCheck, RemoveEnvironmentCheck, RemoveScoopCheck, PurgeScoopCheck: TNewCheckBox;

const
  EnvironmentKey = '{#EnvironmentKey}';
  ScoopAppListLimit = 12;
  ScoopScriptSkipped = 2;

function SendMessageTimeout(Wnd: HWND; Msg: UINT; AWParam: WPARAM; ALParam: String; Flags, Timeout: UINT; var Answer: DWORD_PTR): LRESULT;
  external 'SendMessageTimeoutW@user32.dll stdcall';

procedure BroadcastEnvironmentChange(); var A: DWORD_PTR; begin SendMessageTimeout($FFFF, $001A, 0, 'Environment', $0002, 5000, A); end;
procedure AddLine(var L: TArrayOfString; const S: String); var N: Integer; begin N := GetArrayLength(L); SetArrayLength(L, N + 1); L[N] := S; end;
function PsLit(const S: String): String; begin Result := S; StringChangeEx(Result, '''', '''''', True); Result := '''' + Result + ''''; end;
function UserScoopRoot(): String; begin Result := Trim(GetEnv('SCOOP')); if Result = '' then Result := AddBackslash(GetEnv('USERPROFILE')) + 'scoop'; Result := RemoveBackslashUnlessRoot(Result); end;
function ScoopScriptPath(const Root: String): String; begin Result := AddBackslash(Root) + 'apps\scoop\current\bin\scoop.ps1'; end;
function KuraTakoDataDir(): String; begin Result := ExpandConstant('{localappdata}\KuraTako'); end;
function RuntimeLink(const Rt: String): String; begin Result := KuraTakoDataDir() + '\runtimes\' + Rt + '\current'; end;
function KuraTakoPathEntries(): TArrayOfString; begin Result := [KuraTakoDataDir() + '\runtimes\php\shims', RuntimeLink('php'), KuraTakoDataDir() + '\runtimes\node\shims', RuntimeLink('node'), RuntimeLink('node') + '\bin']; end;
function KuraTakoIniScanDir(): String; begin Result := RuntimeLink('php') + '\cli;' + RuntimeLink('php') + '\cli\conf.d'; end;
function NormPath(const E: String): String; begin Result := Trim(RemoveQuotes(Trim(E))); StringChangeEx(Result, '/', '\', True); Result := RemoveBackslashUnlessRoot(Result); end;
function StartsFolder(const P, F: String): Boolean; var Pre: String; begin Pre := AddBackslash(F); Result := (CompareText(P, F) = 0) or (CompareText(Copy(P, 1, Length(Pre)), Pre) = 0); end;
function IsKuraTakoIni(): Boolean; var V: String; begin Result := RegQueryStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'PHP_INI_SCAN_DIR', V) and (CompareText(Trim(V), KuraTakoIniScanDir()) = 0); end;

function ScanUserPath(const Exact, Folders: TArrayOfString; const Remove: Boolean): Boolean;
var Path, E: String; Entries, Kept: TArrayOfString; I, J: Integer; Hit: Boolean;
begin
  Result := False; if not RegQueryStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'Path', Path) then Exit;
  Entries := StringSplit(Path, [';'], stAll);
  for I := 0 to GetArrayLength(Entries) - 1 do begin
    E := NormPath(Entries[I]); Hit := False;
    if E <> '' then begin
      for J := 0 to GetArrayLength(Exact) - 1 do if CompareText(E, Exact[J]) = 0 then Hit := True;
      for J := 0 to GetArrayLength(Folders) - 1 do if StartsFolder(E, Folders[J]) then Hit := True;
    end;
    if Hit then Result := True else if Remove then AddLine(Kept, Entries[I]);
  end;
  if Remove and Result then Result := RegWriteExpandStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'Path', StringJoin(';', Kept));
end;

function ScoopIniScanDir(): String;
var Lines: TArrayOfString; I, Eq: Integer; Cli: String;
begin
  Result := ''; if not LoadStringsFromFile(AddBackslash(UserScoopRoot()) + 'shims\php.shim', Lines) then Exit;
  for I := 0 to GetArrayLength(Lines) - 1 do begin
    Eq := Pos('=', Lines[I]);
    if (Eq > 0) and (CompareText(Trim(Copy(Lines[I], 1, Eq - 1)), 'path') = 0) then begin
      Cli := AddBackslash(ExtractFileDir(RemoveQuotes(Trim(Copy(Lines[I], Eq + 1, MaxInt))))) + 'cli';
      if DirExists(Cli) then Result := Cli + ';' + Cli + '\conf.d'; Exit;
    end;
  end;
end;

function RemoveKuraTakoEnv(): Boolean;
var Scoop: String;
begin
  Result := ScanUserPath(KuraTakoPathEntries(), [], True);
  if IsKuraTakoIni() then begin
    Scoop := ScoopIniScanDir();
    if Scoop <> '' then RegWriteStringValue(HKEY_CURRENT_USER, EnvironmentKey, 'PHP_INI_SCAN_DIR', Scoop) else RegDeleteValue(HKEY_CURRENT_USER, EnvironmentKey, 'PHP_INI_SCAN_DIR');
    Result := True;
  end;
end;

function DescribeScoopApps(const Root: String): String;
var F: TFindRec; Count: Integer; Names: String;
begin
  Count := 0; Names := '';
  if FindFirst(AddBackslash(Root) + 'apps\*', F) then try
    repeat
      if ((F.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and (F.Name <> '.') and (F.Name <> '..') and (CompareText(F.Name, 'scoop') <> 0) then begin
        Count := Count + 1;
        if Count <= ScoopAppListLimit then begin if Names <> '' then Names := Names + #$3001; Names := Names + F.Name; end;
      end;
    until not FindNext(F);
  finally FindClose(F); end;
  if Count = 0 then Result := CustomMessage('RemoveScoopNoApps')
  else if Count > ScoopAppListLimit then Result := FmtMessage(CustomMessage('RemoveScoopAppsSome'), [IntToStr(Count), Names])
  else Result := FmtMessage(CustomMessage('RemoveScoopApps'), [IntToStr(Count), Names]);
end;

function WriteScoopScript(const Root, Path: String; const Purge: Boolean): Boolean;
var L: TArrayOfString; Un: String;
begin
  AddLine(L, '$ErrorActionPreference = ''Continue''; $Host.UI.RawUI.WindowTitle = ' + PsLit(CustomMessage('ScoopScriptTitle')));
  AddLine(L, '$root = ' + PsLit(Root) + '; $scoop = Join-Path $root ''apps\scoop\current\bin\scoop.ps1''; $native = $true');
  AddLine(L, 'try { Add-Type -ErrorAction Stop -TypeDefinition @''');
  AddLine(L, 'using System; using System.Runtime.InteropServices; using System.Text; using Microsoft.Win32.SafeHandles;');
  AddLine(L, 'public static class KuraTakoNative {');
  AddLine(L, '  [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint a, bool i, int id);');
  AddLine(L, '  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageNameW(IntPtr p, uint f, StringBuilder n, ref uint s);');
  AddLine(L, '  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);');
  AddLine(L, '  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string n, uint a, uint sh, IntPtr sec, uint d, uint f, IntPtr t);');
  AddLine(L, '  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetFinalPathNameByHandleW(SafeFileHandle f, StringBuilder p, uint s, uint fl);');
  AddLine(L, '  public static string ImagePath(int id) { var p = OpenProcess(0x1000, false, id); if (p == IntPtr.Zero) return null; try { var n = new StringBuilder(32768); uint s = (uint)n.Capacity; return QueryFullProcessImageNameW(p, 0, n, ref s) ? n.ToString() : null; } finally { CloseHandle(p); } }');
  AddLine(L, '  public static string RealPath(string path) { using (var f = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero)) { if (f.IsInvalid) return path; var r = new StringBuilder(32768); var n = GetFinalPathNameByHandleW(f, r, (uint)r.Capacity, 0); if (n == 0 || n >= r.Capacity) return path; var s = r.ToString(); return s.StartsWith(@"\\?\UNC\") ? @"\\" + s.Substring(8) : s.StartsWith(@"\\?\") ? s.Substring(4) : s; } }');
  AddLine(L, '} ''@ } catch { $native = $false }');
  AddLine(L, 'function Get-ImagePath($p) { if ($native) { $x = [KuraTakoNative]::ImagePath($p.Id); if ($x) { return $x } }; $p.Path }');
  AddLine(L, '$apps = Join-Path $root ''apps''; if ($native) { $apps = [KuraTakoNative]::RealPath($apps) }; $apps = $apps.TrimEnd(''\'') + ''\''; $tm = $false; $listed = @(); $ended = @()');
  AddLine(L, 'while ($true) { $dl = (Get-Date).AddMinutes(3); if ($listed.Count -gt 0 -and (Get-Process -Id $listed -ErrorAction SilentlyContinue)) { Write-Host ' + PsLit(CustomMessage('ScoopScriptWaiting')) + ' }; while ($listed.Count -gt 0 -and (Get-Process -Id $listed -ErrorAction SilentlyContinue) -and (Get-Date) -lt $dl) { Start-Sleep -Milliseconds 500 }');
  AddLine(L, '  $busy = @(Get-Process | Where-Object { $x = Get-ImagePath $_; $x -and $x.StartsWith($apps, [StringComparison]::OrdinalIgnoreCase) }); if ($busy.Count -eq 0) { break }');
  AddLine(L, '  $ports = @{}; try { foreach ($c in @(Get-NetTCPConnection -State Listen -ErrorAction Stop)) { $ports[[int]$c.OwningProcess] += @([int]$c.LocalPort) } } catch {}; Write-Host ''''; Write-Host ' + PsLit(CustomMessage('ScoopScriptBusy')) + ' -ForegroundColor Yellow');
  AddLine(L, '  foreach ($p in $busy) { $ln = ''  '' + $p.ProcessName + ''.exe (PID '' + $p.Id + '')''; if ($ports[$p.Id]) { $ln += '' Port '' + ((@($ports[$p.Id]) | Sort-Object -Unique) -join '', '') }; Write-Host ($ln + ''  '' + (Get-ImagePath $p)) }');
  AddLine(L, '  $listed = @($busy | ForEach-Object { $_.Id }); $toEnd = @($listed | Where-Object { $ended -notcontains $_ }); Write-Host ''''');
  AddLine(L, '  if ($toEnd.Count -gt 0) { Write-Host ' + PsLit(CustomMessage('ScoopScriptEnd')) + '; if ([Console]::ReadLine() -match ''^\s*n'') { exit ' + IntToStr(ScoopScriptSkipped) + ' }; $ended += $toEnd; foreach ($id in $toEnd) { try { Stop-Process -Id $id -Force -ErrorAction Stop } catch { if (Get-Process -Id $id -ErrorAction SilentlyContinue) { Write-Host (''  PID '' + $id + '': '' + $_.Exception.Message) -ForegroundColor Yellow } } }; continue }');
  AddLine(L, '  if (-not $tm) { $tm = $true; try { Start-Process taskmgr.exe; Write-Host ' + PsLit(CustomMessage('ScoopScriptTaskManager')) + '; Write-Host '''' } catch {} }');
  AddLine(L, '  Write-Host ' + PsLit(CustomMessage('ScoopScriptRetry')) + '; if ([Console]::ReadLine() -match ''^\s*n'') { exit ' + IntToStr(ScoopScriptSkipped) + ' } }');
  AddLine(L, 'Write-Host ' + PsLit(CustomMessage('ScoopScriptRemoving')) + '; $attrib = Join-Path $env:SystemRoot ''System32\attrib.exe''');
  AddLine(L, 'function Remove-ScoopLink($item) { if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { & $attrib -R /L $item.FullName | Out-Null; try { if ($item.PSIsContainer) { [IO.Directory]::Delete($item.FullName) } else { [IO.File]::Delete($item.FullName) } } catch { Write-Host $_.Exception.Message -ForegroundColor Yellow } } elseif ($item.PSIsContainer) { foreach ($c in @(Get-ChildItem -LiteralPath $item.FullName -Force -ErrorAction SilentlyContinue)) { Remove-ScoopLink $c } } }');
  AddLine(L, 'foreach ($a in @(Get-ChildItem -LiteralPath (Join-Path $root ''apps'') -Force -ErrorAction SilentlyContinue)) { if ($a.Name -ne ''scoop'') { Remove-ScoopLink $a } }');
  Un := '& $scoop uninstall scoop'; if Purge then Un := Un + ' -p';
  AddLine(L, 'function global:Read-Host { ''y'' }; ' + Un);
  AddLine(L, 'if (Test-Path -LiteralPath (Join-Path $root ''apps'')) { Write-Host ''''; Write-Host ' + PsLit(CustomMessage('ScoopScriptFailed')) + ' -ForegroundColor Yellow; [void][Console]::ReadLine(); exit 1 }; exit 0');
  Result := SaveStringsToUTF8File(Path, L, False);
end;

function RemoveScoop(const Purge: Boolean): Boolean;
var Root, Script: String; Code: Integer;
begin
  Result := False; Root := UserScoopRoot(); if not FileExists(ScoopScriptPath(Root)) then Exit;
  Script := ExpandConstant('{tmp}\remove-scoop.ps1');
  if not WriteScoopScript(Root, Script, Purge) then begin SuppressibleMsgBox(FmtMessage(CustomMessage('ScoopRemovalFailed'), [Root]), mbError, MB_OK, IDOK); Exit; end;
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -ExecutionPolicy Bypass -File "' + Script + '"', '', SW_SHOW, ewWaitUntilTerminated, Code) then Code := 1;
  DeleteFile(Script);
  Result := (Code = 0) and not DirExists(AddBackslash(Root) + 'apps');
  if Result then begin if not Purge then SuppressibleMsgBox(FmtMessage(CustomMessage('ScoopRemoved'), [Root]), mbInformation, MB_OK, IDOK); end
  else if Code = ScoopScriptSkipped then SuppressibleMsgBox(CustomMessage('ScoopKept'), mbInformation, MB_OK, IDOK)
  else SuppressibleMsgBox(FmtMessage(CustomMessage('ScoopRemovalFailed'), [Root]), mbError, MB_OK, IDOK);
end;

function ListeningPorts(Svc: Variant; const Id: Integer): String;
var Conns: Variant; I: Integer; P: String;
begin
  Result := '';
  try
    Conns := Svc.ExecQuery('SELECT LocalPort FROM MSFT_NetTCPConnection WHERE State = 2 AND OwningProcess = ' + IntToStr(Id));
    for I := 0 to Conns.Count - 1 do begin P := IntToStr(Integer(Conns.ItemIndex(I).LocalPort)); if Pos(' ' + P + ',', ' ' + Result + ',') = 0 then begin if Result <> '' then Result := Result + ', '; Result := Result + P; end; end;
  except Result := ''; end;
  if Result <> '' then Result := ' Port ' + Result;
end;

function ProcessesUsing(const Folder: String; var Ids: String): String;
var Loc, Svc, Net, Procs, P: Variant; Pre, Exe, Cmd: String; I, Id: Integer;
begin
  Result := ''; Ids := ''; Pre := Lowercase(AddBackslash(Folder));
  try
    Loc := CreateOleObject('WbemScripting.SWbemLocator'); Svc := Loc.ConnectServer('.', 'root\CIMV2');
    Procs := Svc.ExecQuery('SELECT Name, ProcessId, ExecutablePath, CommandLine FROM Win32_Process');
    for I := 0 to Procs.Count - 1 do begin
      P := Procs.ItemIndex(I); Exe := ''; Cmd := '';
      if not VarIsNull(P.ExecutablePath) then Exe := Lowercase(P.ExecutablePath);
      if not VarIsNull(P.CommandLine) then Cmd := Lowercase(P.CommandLine);
      if (Copy(Exe, 1, Length(Pre)) = Pre) or (Pos(Pre, Cmd) > 0) then begin
        Id := P.ProcessId; if VarIsEmpty(Net) then Net := Loc.ConnectServer('.', 'root\StandardCimv2');
        Result := Result + '  ' + String(P.Name) + '（PID ' + IntToStr(Id) + '）' + ListeningPorts(Net, Id) + #13#10; Ids := Ids + ' /PID ' + IntToStr(Id);
      end;
    end;
  except Result := ''; Ids := ''; end;
end;

function WaitUnused(const Folder: String; const Secs: Integer; var Ids: String): String;
var I: Integer;
begin Result := ProcessesUsing(Folder, Ids); for I := 1 to Secs * 2 do begin if Result = '' then Exit; Sleep(500); Result := ProcessesUsing(Folder, Ids); end; end;

procedure RemoveDataFolder();
var Folder, Busy, Ids: String; Code: Integer;
begin
  Folder := KuraTakoDataDir(); if not DirExists(Folder) then Exit;
  Busy := ProcessesUsing(Folder, Ids);
  if Busy <> '' then begin
    if SuppressibleMsgBox(FmtMessage(CustomMessage('DataBusy'), [Busy]), mbConfirmation, MB_YESNO, IDNO) <> IDYES then Exit;
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F' + Ids, '', SW_HIDE, ewWaitUntilTerminated, Code); Busy := WaitUnused(Folder, 15, Ids);
  end;
  while Busy <> '' do begin if SuppressibleMsgBox(FmtMessage(CustomMessage('DataBusyManual'), [Busy]), mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then Exit; Busy := WaitUnused(Folder, 5, Ids); end;
  if not DelTree(Folder, True, True, True) then SuppressibleMsgBox(FmtMessage(CustomMessage('DataRemovalFailed'), [Folder]), mbError, MB_OK, IDOK);
end;

function AddDetail(F: TSetupForm; const Cap: String; const L, T, W: Integer): Integer;
var Tx: TNewStaticText;
begin Tx := TNewStaticText.Create(F); Tx.Parent := F; Tx.AutoSize := False; Tx.WordWrap := True; Tx.ShowAccelChar := False; Tx.SetBounds(L, T, W, ScaleY(16)); Tx.Caption := Cap; Tx.AdjustHeight(); Result := T + Tx.Height; end;

function AddOpt(F: TSetupForm; const Cap: String; const L, T, W: Integer): TNewCheckBox;
begin Result := TNewCheckBox.Create(F); Result.Parent := F; Result.Caption := Cap; Result.SetBounds(L, T, W, ScaleY(20)); end;

procedure OnDataClick(Sender: TObject); begin if (RemoveEnvironmentCheck <> nil) and RemoveDataCheck.Checked then RemoveEnvironmentCheck.Checked := True; end;
procedure OnScoopClick(Sender: TObject); begin PurgeScoopCheck.Enabled := RemoveScoopCheck.Checked; if not RemoveScoopCheck.Checked then PurgeScoopCheck.Checked := False; end;

procedure ChooseUninstallOptions();
var F: TSetupForm; Btn: TNewButton; M, Ind, W, Top, BtnW: Integer; HasData, HasEnv, HasScoop: Boolean;
begin
  HasData := DirExists(KuraTakoDataDir()); HasEnv := ScanUserPath(KuraTakoPathEntries(), [], False) or IsKuraTakoIni(); HasScoop := FileExists(ScoopScriptPath(UserScoopRoot()));
  if not (HasData or HasEnv or HasScoop) then Exit;
  F := CreateCustomForm(500, 400, False, False);
  try
    F.Caption := CustomMessage('UninstallOptionsTitle'); F.BorderIcons := []; M := ScaleX(16); Ind := ScaleX(20); W := F.ClientWidth - 2 * M;
    Top := AddDetail(F, CustomMessage('UninstallOptionsIntro'), M, ScaleY(16), W) + ScaleY(14);
    if HasData then begin RemoveDataCheck := AddOpt(F, CustomMessage('RemoveDataOption'), M, Top, W); Top := AddDetail(F, FmtMessage(CustomMessage('RemoveDataDetail'), [KuraTakoDataDir()]), M + Ind, Top + RemoveDataCheck.Height + ScaleY(2), W - Ind) + ScaleY(12); end;
    if HasEnv then begin RemoveEnvironmentCheck := AddOpt(F, CustomMessage('RemoveEnvironmentOption'), M, Top, W); Top := AddDetail(F, CustomMessage('RemoveEnvironmentDetail'), M + Ind, Top + RemoveEnvironmentCheck.Height + ScaleY(2), W - Ind) + ScaleY(12); end;
    if HasData then RemoveDataCheck.OnClick := @OnDataClick;
    if HasScoop then begin
      RemoveScoopCheck := AddOpt(F, CustomMessage('RemoveScoopOption'), M, Top, W); RemoveScoopCheck.OnClick := @OnScoopClick;
      Top := AddDetail(F, FmtMessage(CustomMessage('RemoveScoopDetail'), [UserScoopRoot(), DescribeScoopApps(UserScoopRoot())]), M + Ind, Top + RemoveScoopCheck.Height + ScaleY(2), W - Ind) + ScaleY(8);
      PurgeScoopCheck := AddOpt(F, CustomMessage('PurgeScoopOption'), M + Ind, Top, W - Ind); PurgeScoopCheck.Enabled := False;
      Top := AddDetail(F, CustomMessage('PurgeScoopDetail'), M + 2 * Ind, Top + PurgeScoopCheck.Height + ScaleY(2), W - 2 * Ind) + ScaleY(12);
    end;
    Btn := TNewButton.Create(F); Btn.Parent := F; Btn.Caption := CustomMessage('UninstallOptionsContinue'); Btn.ModalResult := mrOk; Btn.Default := True;
    BtnW := F.CalculateButtonWidth([Btn.Caption]); Btn.SetBounds(F.ClientWidth - M - BtnW, Top + ScaleY(4), BtnW, ScaleY(23));
    F.ClientHeight := Btn.Top + Btn.Height + ScaleY(16); F.ActiveControl := Btn;
    if F.ShowModal() = mrOk then begin RemoveDataChosen := HasData and RemoveDataCheck.Checked; RemoveEnvironmentChosen := HasEnv and RemoveEnvironmentCheck.Checked; RemoveScoopChosen := HasScoop and RemoveScoopCheck.Checked; PurgeScoopChosen := RemoveScoopChosen and PurgeScoopCheck.Checked; end;
  finally RemoveDataCheck := nil; RemoveEnvironmentCheck := nil; RemoveScoopCheck := nil; PurgeScoopCheck := nil; F.Free(); end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  while CheckForMutexes('KuraTako.Running') do if SuppressibleMsgBox(CustomMessage('CloseAppBeforeUninstall'), mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then begin Result := False; Exit; end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var Root: String; EnvChanged: Boolean;
begin
  if UninstallSilent() then Exit;
  if CurUninstallStep = usUninstall then ChooseUninstallOptions()
  else if CurUninstallStep = usPostUninstall then begin
    EnvChanged := False;
    if RemoveScoopChosen then begin Root := UserScoopRoot(); if RemoveScoop(PurgeScoopChosen) and ScanUserPath([AddBackslash(Root) + 'shims'], [AddBackslash(Root) + 'apps'], True) then EnvChanged := True; end;
    if RemoveEnvironmentChosen and RemoveKuraTakoEnv() then EnvChanged := True;
    if EnvChanged then BroadcastEnvironmentChange();
    if RemoveDataChosen then RemoveDataFolder();
  end;
end;
