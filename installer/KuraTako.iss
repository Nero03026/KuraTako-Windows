; KuraTako for Windows installer (Inno Setup 7).
; Build through the MSBuild project, which publishes the app and passes AppVersion, Arch and SourceDir:
;   dotnet build installer -c Release -p:Platform=x64      (or -p:Platform=ARM64)

#ifndef AppVersion
  #error AppVersion is not defined: build through installer\KuraTako.Installer.proj
#endif
#ifndef Arch
  #error Arch is not defined (x64 or arm64): build through installer\KuraTako.Installer.proj
#endif
#ifndef SourceDir
  #error SourceDir is not defined: build through installer\KuraTako.Installer.proj
#endif

#define AppName "KuraTako"
#define AppExe "KuraTako.exe"
#define AppUrl "https://github.com/Nero03026/KuraTako-Windows"
; Navy of the app icon's line art: the finish page's side panel, in light and dark mode alike.
#define BrandNavy "#2C5282"

[Setup]
; Never change AppId: upgrades and the uninstaller find earlier installs through it.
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

; Zero-admin, like the app: install for the current user only, into %LOCALAPPDATA%\Programs\KuraTako,
; with no UAC prompt and no all-users (administrator) option.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
MinVersion=10.0.19041
#if Arch == "x64"
SetupArchitecture=x64
#elif Arch == "arm64"
; An x86 setup runs on every ARM64 Windows (Windows 10 on ARM cannot emulate x64).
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

; Follow the Windows light / dark setting, as the app does.
WizardStyle=modern dynamic windows11
WizardImageFile=Assets\WizardImage-128.png,Assets\WizardImage-160.png,Assets\WizardImage-192.png,Assets\WizardImage-256.png,Assets\WizardImage-320.png
WizardSmallImageFile=Assets\WizardSmallImage-58.png,Assets\WizardSmallImage-72.png,Assets\WizardSmallImage-87.png,Assets\WizardSmallImage-116.png,Assets\WizardSmallImage-145.png
; Dynamic dark mode swaps in its own built-in images unless the DynamicDark ones are set as well.
WizardImageFileDynamicDark=Assets\WizardImage-128.png,Assets\WizardImage-160.png,Assets\WizardImage-192.png,Assets\WizardImage-256.png,Assets\WizardImage-320.png
WizardSmallImageFileDynamicDark=Assets\WizardSmallImage-58.png,Assets\WizardSmallImage-72.png,Assets\WizardSmallImage-87.png,Assets\WizardSmallImage-116.png,Assets\WizardSmallImage-145.png
WizardImageStretch=no
WizardImageBackColor={#BrandNavy}
WizardImageBackColorDynamicDark={#BrandNavy}
ShowLanguageDialog=no
; Only two choices (folder, desktop shortcut): the tasks page installs directly, without a summary page.
DisableReadyPage=yes

; Close a running KuraTako before replacing its files. It is not restarted automatically: the finish page
; offers to launch it, and restarting as well would open a second window.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "zhtw"; MessagesFile: "compiler:Languages\ChineseTraditional.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

; Rewording of the bundled translation: no half-width spaces around 「」, Taiwan wording, and line breaks at
; punctuation (CJK labels otherwise wrap mid-word). What the uninstall deletes besides the program is chosen on
; a form after this confirmation (UninstallOptions.iss), so neither message promises it.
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

; After the confirmation, a form offers to delete the data folder, KuraTako's environment variables and Scoop
; as well (all unticked). Outside [Code], where ";" does not start a comment.
#include "ScoopRemoval.iss"
#include "UninstallOptions.iss"

[Code]
// The uninstaller has no Restart Manager support (only Setup does, via CloseApplications), so it checks the
// mutex the app holds while running (App.RunningMutexName in src/KuraTako.App/App.xaml.cs) and waits for the
// user to close it: closing through the app stops the databases the way the user chose, a kill would not.
// Silent uninstalls cannot ask, so they stop instead of leaving files behind.
function InitializeUninstall(): Boolean;
begin
  Result := True;
  while CheckForMutexes('KuraTako.Running') do
    if SuppressibleMsgBox(CustomMessage('CloseAppBeforeUninstall'), mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
end;
