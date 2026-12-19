[CustomMessages]
; Included by KuraTako.iss. The uninstaller's options (UninstallOptions.iss) offer to remove the user's Scoop too
; ("scoop uninstall scoop"), which KuraTako may have installed for its databases. Scoop also serves software
; unrelated to KuraTako, so the option lists what it holds and starts unticked; silent uninstalls keep Scoop.
zhtw.RemoveScoopApps=以 Scoop 安裝的程式（%1 個）：%2
zhtw.RemoveScoopAppsSome=以 Scoop 安裝的程式共 %1 個，包括：%2
zhtw.RemoveScoopNoApps=目前沒有以 Scoop 安裝的程式。
zhtw.ScoopRemoved=Scoop 已移除。%n%n這個資料夾只留下各程式的保留資料，如果不再需要，可以手動刪除：%n%1
zhtw.ScoopKept=沒有移除 Scoop。%n%n之後如果要移除，請在 PowerShell 執行：%nscoop uninstall scoop
zhtw.ScoopRemovalFailed=Scoop 沒有完全移除，通常是有檔案仍在使用中。%n%n請重新開機後在 PowerShell 執行 scoop uninstall scoop；如果已經找不到 scoop 命令，可以直接刪除這個資料夾：%n%1
; Shown in the PowerShell window that runs the removal.
zhtw.ScoopScriptTitle=移除 Scoop
zhtw.ScoopScriptBusy=下列程式從 Scoop 的資料夾執行（包括經由 KuraTako 預設版本執行的 PHP 與 Node.js），要先結束才能移除 Scoop：
zhtw.ScoopScriptEnd=按 Enter 結束這些程式並繼續移除（例如 php artisan serve、npm run dev 等開發伺服器會停止）；輸入 n 再按 Enter 則不移除 Scoop。
zhtw.ScoopScriptTaskManager=上列程式無法自動結束（例如以系統管理員身分執行）。已開啟工作管理員：請在「詳細資料」頁籤依 PID 找到這些程式，選取後按「結束工作」。
zhtw.ScoopScriptWaiting=正在等待這些程式完全結束（最多 3 分鐘）…
zhtw.ScoopScriptRetry=結束這些程式後按 Enter 重新檢查；輸入 n 再按 Enter 則不移除 Scoop。
zhtw.ScoopScriptRemoving=正在移除 Scoop 與以 Scoop 安裝的程式…
zhtw.ScoopScriptFailed=Scoop 沒有完全移除，原因請見上方訊息。按 Enter 關閉這個視窗。

[Code]
const
  ScoopAppListLimit = 12;
  // Exit codes of the removal script.
  ScoopScriptSkipped = 2;

// The Scoop KuraTako uses: ScoopCli.UserRoot in src/KuraTako.Core/Binaries/ScoopCli.cs (%SCOOP%, otherwise
// %USERPROFILE%\scoop). A global Scoop needs administrator rights and is never offered.
function UserScoopRoot(): String;
begin
  Result := Trim(GetEnv('SCOOP'));
  if Result = '' then Result := AddBackslash(GetEnv('USERPROFILE')) + 'scoop';
  Result := RemoveBackslashUnlessRoot(Result);
end;

function ScoopScriptPath(const Root: String): String;
begin
  Result := AddBackslash(Root) + 'apps\scoop\current\bin\scoop.ps1';
end;

// "以 Scoop 安裝的程式（3 個）：git、mariadb、redis" (past 12: "共 14 個，包括：" the first 12): the folders
// under apps, except Scoop itself.
function DescribeScoopApps(const Root: String): String;
var
  FindRec: TFindRec;
  Count: Integer;
  Names: String;
begin
  Count := 0;
  Names := '';
  if FindFirst(AddBackslash(Root) + 'apps\*', FindRec) then
  try
    repeat
      if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and (FindRec.Name <> '.') and (FindRec.Name <> '..')
        and (CompareText(FindRec.Name, 'scoop') <> 0) then
      begin
        Count := Count + 1;
        if Count <= ScoopAppListLimit then
        begin
          if Names <> '' then Names := Names + #$3001;
          Names := Names + FindRec.Name;
        end;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
  if Count = 0 then
    Result := CustomMessage('RemoveScoopNoApps')
  else if Count > ScoopAppListLimit then
    Result := FmtMessage(CustomMessage('RemoveScoopAppsSome'), [IntToStr(Count), Names])
  else
    Result := FmtMessage(CustomMessage('RemoveScoopApps'), [IntToStr(Count), Names]);
end;

// A single-quoted PowerShell string: nothing in it is expanded, and a quote is written twice.
function PowerShellLiteral(const S: String): String;
begin
  Result := S;
  StringChangeEx(Result, '''', '''''', True);
  Result := '''' + Result + '''';
end;

procedure AddLine(var Lines: TArrayOfString; const Line: String);
var
  Count: Integer;
begin
  Count := GetArrayLength(Lines);
  SetArrayLength(Lines, Count + 1);
  Lines[Count] := Line;
end;

// The script first makes sure nothing runs from the Scoop folder: Scoop would otherwise delete some apps and then
// stop at a locked one. It lists those programs with their PIDs and listening ports (the dev servers PHP and
// Node.js usually are) and ends them once the user presses Enter, waiting until they are fully gone; only what it
// can't end (running as administrator) goes to Task Manager. Then it answers Scoop's own "Are you sure? (yN)" with
// yes, since the user already did. Exit codes: 0 removed, 1 not (fully) removed, 2 the user kept Scoop.
// Purge also deletes the persisted data ("scoop uninstall scoop -p").
function WriteScoopRemovalScript(const Root, Path: String; const Purge: Boolean): Boolean;
var
  Lines: TArrayOfString;
  Uninstall: String;
begin
  Uninstall := '& $scoop uninstall scoop';
  if Purge then Uninstall := Uninstall + ' -p';
  AddLine(Lines, '$ErrorActionPreference = ''Continue''');
  AddLine(Lines, '$Host.UI.RawUI.WindowTitle = ' + PowerShellLiteral(CustomMessage('ScoopScriptTitle')));
  AddLine(Lines, '$root = ' + PowerShellLiteral(Root));
  AddLine(Lines, '$scoop = Join-Path $root ''apps\scoop\current\bin\scoop.ps1''');
  // A program can run from Scoop through a link: KuraTako's default PHP and Node.js are the junctions
  // runtimes\<php|node>\current, which point to apps\<app>\current. Windows reports such a process by the path it
  // was started with (...\KuraTako\runtimes\node\current\node.exe, also Get-Process's Path), so ask for the file
  // its image was really loaded from (QueryFullProcessImageName), which stays right even once a link in between
  // is gone. Without it, Scoop stops at "access denied" on the running node.exe or a loaded php_curl.dll. The
  // apps folder itself is compared by its real path too (GetFinalPathNameByHandle), in case %SCOOP% is a link.
  // If the type can't be compiled, paths are compared as reported.
  AddLine(Lines, '$native = $true');
  AddLine(Lines, 'try {');
  AddLine(Lines, '  Add-Type -ErrorAction Stop -TypeDefinition @''');
  AddLine(Lines, 'using System; using System.Runtime.InteropServices; using System.Text; using Microsoft.Win32.SafeHandles;');
  AddLine(Lines, 'public static class KuraTakoNative {');
  AddLine(Lines, '  [DllImport("kernel32.dll", SetLastError = true)]');
  AddLine(Lines, '  static extern IntPtr OpenProcess(uint access, bool inherit, int id);');
  AddLine(Lines, '  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]');
  AddLine(Lines, '  static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);');
  AddLine(Lines, '  [DllImport("kernel32.dll")]');
  AddLine(Lines, '  static extern bool CloseHandle(IntPtr handle);');
  AddLine(Lines, '  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]');
  AddLine(Lines, '  static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);');
  AddLine(Lines, '  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]');
  AddLine(Lines, '  static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);');
  // PROCESS_QUERY_LIMITED_INFORMATION is granted for the user's own processes.
  AddLine(Lines, '  public static string ImagePath(int id) {');
  AddLine(Lines, '    var process = OpenProcess(0x1000, false, id);');
  AddLine(Lines, '    if (process == IntPtr.Zero) return null;');
  AddLine(Lines, '    try {');
  AddLine(Lines, '      var name = new StringBuilder(32768);');
  AddLine(Lines, '      uint size = (uint)name.Capacity;');
  AddLine(Lines, '      return QueryFullProcessImageNameW(process, 0, name, ref size) ? name.ToString() : null;');
  AddLine(Lines, '    } finally { CloseHandle(process); }');
  AddLine(Lines, '  }');
  // No access rights, every share mode, and backup semantics so a folder opens.
  AddLine(Lines, '  public static string RealPath(string path) {');
  AddLine(Lines, '    using (var file = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero)) {');
  AddLine(Lines, '      if (file.IsInvalid) return path;');
  AddLine(Lines, '      var real = new StringBuilder(32768);');
  AddLine(Lines, '      var length = GetFinalPathNameByHandleW(file, real, (uint)real.Capacity, 0);');
  AddLine(Lines, '      if (length == 0 || length >= real.Capacity) return path;');
  AddLine(Lines, '      var s = real.ToString();');
  AddLine(Lines, '      if (s.StartsWith(@"\\?\UNC\")) return @"\\" + s.Substring(8);');
  AddLine(Lines, '      return s.StartsWith(@"\\?\") ? s.Substring(4) : s;');
  AddLine(Lines, '    }');
  AddLine(Lines, '  }');
  AddLine(Lines, '}');
  AddLine(Lines, '''@');
  AddLine(Lines, '} catch { $native = $false }');
  AddLine(Lines, 'function Get-ImagePath($p) {');
  AddLine(Lines, '  if ($native) { $path = [KuraTakoNative]::ImagePath($p.Id); if ($path) { return $path } }');
  AddLine(Lines, '  $p.Path');
  AddLine(Lines, '}');
  AddLine(Lines, '$apps = (Join-Path $root ''apps'')');
  AddLine(Lines, 'if ($native) { $apps = [KuraTakoNative]::RealPath($apps) }');
  AddLine(Lines, '$apps = $apps.TrimEnd(''\'') + ''\''');
  AddLine(Lines, '$taskManagerOpened = $false');
  AddLine(Lines, '$listed = @()');
  AddLine(Lines, '$ended = @()');
  AddLine(Lines, 'while ($true) {');
  // An ended process can linger with its files still locked (Redis for Windows takes about a minute) and
  // without a readable path. Wait-Process returns as soon as its exit code is set, so wait for the ones
  // listed before to leave the process list.
  AddLine(Lines, '  $deadline = (Get-Date).AddMinutes(3)');
  AddLine(Lines, '  if ($listed.Count -gt 0 -and (Get-Process -Id $listed -ErrorAction SilentlyContinue)) { Write-Host ' + PowerShellLiteral(CustomMessage('ScoopScriptWaiting')) + ' }');
  AddLine(Lines, '  while ($listed.Count -gt 0 -and (Get-Process -Id $listed -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }');
  AddLine(Lines, '  $busy = @(Get-Process | Where-Object { $path = Get-ImagePath $_; $path -and $path.StartsWith($apps, [StringComparison]::OrdinalIgnoreCase) })');
  AddLine(Lines, '  if ($busy.Count -eq 0) { break }');
  // The ports they listen on, so a dev server is recognised ("php.exe (PID 11552) Port 8000").
  AddLine(Lines, '  $ports = @{}');
  AddLine(Lines, '  try { foreach ($c in @(Get-NetTCPConnection -State Listen -ErrorAction Stop)) { $ports[[int]$c.OwningProcess] += @([int]$c.LocalPort) } } catch { }');
  AddLine(Lines, '  Write-Host ''''');
  AddLine(Lines, '  Write-Host ' + PowerShellLiteral(CustomMessage('ScoopScriptBusy')) + ' -ForegroundColor Yellow');
  AddLine(Lines, '  foreach ($p in $busy) {');
  AddLine(Lines, '    $line = ''  '' + $p.ProcessName + ''.exe (PID '' + $p.Id + '')''');
  AddLine(Lines, '    if ($ports[$p.Id]) { $line += '' Port '' + ((@($ports[$p.Id]) | Sort-Object -Unique) -join '', '') }');
  AddLine(Lines, '    Write-Host ($line + ''  '' + (Get-ImagePath $p))');
  AddLine(Lines, '  }');
  AddLine(Lines, '  $listed = @($busy | ForEach-Object { $_.Id })');
  // Ending is offered once per process: one still there after that couldn't be ended (another user's, or
  // elevated), so Task Manager it is.
  AddLine(Lines, '  $toEnd = @($listed | Where-Object { $ended -notcontains $_ })');
  AddLine(Lines, '  Write-Host ''''');
  AddLine(Lines, '  if ($toEnd.Count -gt 0) {');
  AddLine(Lines, '    Write-Host ' + PowerShellLiteral(CustomMessage('ScoopScriptEnd')));
  AddLine(Lines, '    if ([Console]::ReadLine() -match ''^\s*n'') { exit ' + IntToStr(ScoopScriptSkipped) + ' }');
  AddLine(Lines, '    $ended += $toEnd');
  AddLine(Lines, '    foreach ($id in $toEnd) { try { Stop-Process -Id $id -Force -ErrorAction Stop } catch { if (Get-Process -Id $id -ErrorAction SilentlyContinue) { Write-Host (''  PID '' + $id + '': '' + $_.Exception.Message) -ForegroundColor Yellow } } }');
  AddLine(Lines, '    continue');
  AddLine(Lines, '  }');
  AddLine(Lines, '  if (-not $taskManagerOpened) {');
  AddLine(Lines, '    $taskManagerOpened = $true');
  AddLine(Lines, '    try { Start-Process taskmgr.exe; Write-Host ' + PowerShellLiteral(CustomMessage('ScoopScriptTaskManager')) + '; Write-Host '''' } catch { }');
  AddLine(Lines, '  }');
  AddLine(Lines, '  Write-Host ' + PowerShellLiteral(CustomMessage('ScoopScriptRetry')));
  AddLine(Lines, '  if ([Console]::ReadLine() -match ''^\s*n'') { exit ' + IntToStr(ScoopScriptSkipped) + ' }');
  AddLine(Lines, '}');
  AddLine(Lines, 'Write-Host ' + PowerShellLiteral(CustomMessage('ScoopScriptRemoving')));
  // Scoop marks its links read-only: each app's "current" and the persist links into ..\persist. "scoop uninstall
  // scoop" deletes every app without unlinking them first (bin\uninstall.ps1 calls neither unlink_persist_data nor
  // unlink_current on the right folder), so Remove-Item stops at the first one with "access denied" and leaves
  // Scoop half removed. Unlink them here, never looking inside a link, so the persisted data they point to stays
  // unless purged. Without "current", Scoop finds each app's version from its version folder.
  AddLine(Lines, '$attrib = Join-Path $env:SystemRoot ''System32\attrib.exe''');
  AddLine(Lines, 'function Remove-ScoopLink($item) {');
  AddLine(Lines, '  if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {');
  AddLine(Lines, '    & $attrib -R /L $item.FullName | Out-Null');
  AddLine(Lines, '    try { if ($item.PSIsContainer) { [IO.Directory]::Delete($item.FullName) } else { [IO.File]::Delete($item.FullName) } }');
  AddLine(Lines, '    catch { Write-Host $_.Exception.Message -ForegroundColor Yellow }');
  AddLine(Lines, '  } elseif ($item.PSIsContainer) {');
  AddLine(Lines, '    foreach ($child in @(Get-ChildItem -LiteralPath $item.FullName -Force -ErrorAction SilentlyContinue)) { Remove-ScoopLink $child }');
  AddLine(Lines, '  }');
  AddLine(Lines, '}');
  // Scoop itself runs from apps\scoop: left to "scoop uninstall scoop".
  AddLine(Lines, 'foreach ($app in @(Get-ChildItem -LiteralPath (Join-Path $root ''apps'') -Force -ErrorAction SilentlyContinue)) {');
  AddLine(Lines, '  if ($app.Name -ne ''scoop'') { Remove-ScoopLink $app }');
  AddLine(Lines, '}');
  AddLine(Lines, 'function global:Read-Host { ''y'' }');
  AddLine(Lines, Uninstall);
  AddLine(Lines, 'if (Test-Path -LiteralPath (Join-Path $root ''apps'')) {');
  AddLine(Lines, '  Write-Host ''''');
  AddLine(Lines, '  Write-Host ' + PowerShellLiteral(CustomMessage('ScoopScriptFailed')) + ' -ForegroundColor Yellow');
  AddLine(Lines, '  [void][Console]::ReadLine()');
  AddLine(Lines, '  exit 1');
  AddLine(Lines, '}');
  AddLine(Lines, 'exit 0');
  // With a BOM: Windows PowerShell 5.1 reads a script without one in the ANSI code page.
  Result := SaveStringsToUTF8File(Path, Lines, False);
end;

function HasUserScoop(): Boolean;
begin
  Result := FileExists(ScoopScriptPath(UserScoopRoot()));
end;

// Runs "scoop uninstall scoop" in a PowerShell window the user can follow; the user has chosen to. Returns
// whether Scoop is gone, its apps folder included.
function RemoveScoop(const Purge: Boolean): Boolean;
var
  Root, Script: String;
  ResultCode: Integer;
begin
  Result := False;
  Root := UserScoopRoot();
  if not FileExists(ScoopScriptPath(Root)) then Exit;

  Script := ExpandConstant('{tmp}\remove-scoop.ps1');
  if not WriteScoopRemovalScript(Root, Script, Purge) then
  begin
    SuppressibleMsgBox(FmtMessage(CustomMessage('ScoopRemovalFailed'), [Root]), mbError, MB_OK, IDOK);
    Exit;
  end;
  // A visible window: Scoop reports each app it removes, and any failure stays on screen until Enter.
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -ExecutionPolicy Bypass -File "' + Script + '"', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
    ResultCode := 1;
  DeleteFile(Script);

  // Scoop deletes itself along with the other apps before it gives up on a locked one; only a complete
  // removal takes the apps folder away.
  Result := (ResultCode = 0) and not DirExists(AddBackslash(Root) + 'apps');
  if Result then
  begin
    // Purged, nothing of Scoop is left to point at.
    if not Purge then SuppressibleMsgBox(FmtMessage(CustomMessage('ScoopRemoved'), [Root]), mbInformation, MB_OK, IDOK);
  end
  else if ResultCode = ScoopScriptSkipped then
    SuppressibleMsgBox(CustomMessage('ScoopKept'), mbInformation, MB_OK, IDOK)
  else
    SuppressibleMsgBox(FmtMessage(CustomMessage('ScoopRemovalFailed'), [Root]), mbError, MB_OK, IDOK);
end;
