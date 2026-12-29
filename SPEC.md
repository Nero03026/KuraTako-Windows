# KuraTako for Windows — 規格與移植決策

本文件只記錄 **Windows 版與 macOS 版不同的地方**。支援引擎與版本、實例隔離、UI 結構等共通設計，以 [macOS 版 SPEC.md](https://github.com/Nero03026/KuraTako/blob/main/SPEC.md) 為準。

**定位的差異**：macOS 版是本機資料庫管理工具。Windows 版另外管理 **PHP 與 Node.js 的版本**，目標是取代 Laragon 的版本管理：PHP、Node.js 與資料庫的安裝、移除、多版本並存、切換預設版本，以及從 Laragon 搬遷（第 4 節）。Laragon 的其他功能不在範圍內，包括網址與虛擬主機、網頁伺服器（Apache／Nginx）、HTTPS 憑證、Mailpit、分享、排程與建立專案。❓ macOS 版是否同步。

狀態標記：✅ 已實作　🔲 尚未實作　❓ 待決定

---

## 1. 核心原則在 Windows 上的對應

| 原則 | Windows 作法 |
| :--- | :--- |
| 零 Docker | 直接以 `Process` 啟動原生 `.exe`，不使用 WSL、Hyper-V 或容器 ✅ |
| 免管理員權限 | `app.manifest` 固定 `asInvoker` ✅；資料只寫入 `%LOCALAPPDATA%` ✅；**不註冊 Windows 服務**（`sc create`、`mysqld --install`）、不寫 `HKLM`、不修改 `hosts` ✅ |
| 僅限本機 | 所有設定檔綁定 `127.0.0.1` ✅。這也能避免 Windows 防火牆在第一次啟動資料庫時跳出「允許存取」對話框 |
| 多版本共存 | 與 macOS 相同的 `instances\<GUID>\` 隔離結構 ✅ |

## 2. 執行檔來源

1. **Scoop**（取代 Homebrew）✅：掃描使用者安裝（`SCOOP` 環境變數，預設 `%USERPROFILE%\scoop`）與全域安裝（`SCOOP_GLOBAL`，預設 `%ProgramData%\scoop`）的 `apps\<app>\current`。
   - 只算 Scoop 已安裝完成的套件，判斷方式與 Scoop 本身相同：`current` 裡有 `scoop-manifest.json`（舊版 Scoop 為 `manifest.json`），這是安裝的最後一步。安裝中途失敗（例如建立 shim 時失敗）會留下檔案與 `current`，但沒有這個檔案；Scoop 視為失敗的安裝，下次 `scoop install` 會先移除再重裝。版本中心的「已安裝」、執行檔掃描與 `mongosh` 搜尋都採用這個判斷。
   - 不採用 winget / Chocolatey：多數資料庫套件是 MSI 安裝程式，需要管理員權限並會註冊系統服務。
   - `current` 是指向版本目錄的 junction。掃描時解析成實際的版本目錄（例如 `apps\postgresql\17.2`），實例記錄的是這個路徑：之後 `scoop update` 不會讓既有實例默默換成新的主要版本（PostgreSQL、MySQL 的資料檔跨主要版本不相容）。版本號取自該目錄的 `scoop-manifest.json`（或 `manifest.json`）。掃描結果依「哪些套件已安裝完成、`current` 指向哪個版本」快取：安裝、修復與 `scoop update` 都只改動 `apps\<app>` 內部，`apps` 資料夾本身的修改時間不會變。
   - 套件名稱比對：引擎基本名稱，或加上數字 / `-lts` / `-rc` 後綴（`mysql57`、`postgresql16`、`mysql-lts`）；`mysql-workbench`、`mongodb-compass` 等工具不會被誤認。
   - 版本中心為每個引擎列出 Scoop 安裝指令（`ScoopCatalog`，對應 macOS 版的 `HomebrewFormulaCatalog`）。套件名稱已於 2026-12-18 查證：

     | 引擎 | Main bucket | Versions bucket |
     | :--- | :--- | :--- |
     | MySQL | `mysql-lts`（推薦）、`mysql`（Innovation） | `mysql57`、`mysql56` |
     | MariaDB | `mariadb` | `mariadb103` 等 |
     | PostgreSQL | `postgresql` | `postgresql10` ～ `postgresql17` |
     | MongoDB | `mongodb` | `mongodb34`、`mongodb36`、`mongodb-rc`；`mongosh` 在 Extras bucket |
     | Redis | `redis`（redis-windows 社群原生編譯） | — |
     | Memcached | `memcached`（社群原生編譯） | — |
     | Valkey | 無 | — |

   - **在 App 內安裝 Scoop 與套件** ✅（`ScoopCli`）：版本中心可一鍵安裝 Scoop 本身與各引擎版本；啟動時若沒有 Scoop（且開著 Scoop 掃描）會詢問是否安裝，可勾選「不再詢問」或在設定頁關閉（`promptInstallScoop`）。
     - 以 `powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand` 執行，所有值經 `SafeFormat.PowerShellQuote` 處理；輸出逐行顯示在版本中心的進度卡片，失敗時自動展開，摘要取最後一行錯誤（去掉 Scoop 的 `ERROR` 標記）。
       - 沒有主控台時，Windows PowerShell 會把 `Write-Host`（Scoop 的進度訊息都用它）與錯誤記錄以 CLIXML 寫到 stderr，而且整段要等行程結束才送出。所以 Scoop 與官方安裝程式的呼叫都以 `*>&1` 合併到輸出，再由腳本內的 `Write-PlainLine` 轉成一般文字（`-NoNewline` 的片段併成一行）；腳本本身的終止錯誤由 `trap` 以 `ERROR …` 輸出。執行官方安裝程式時改用 `$ErrorActionPreference = 'Continue'`，與在主控台執行相同，避免原生程式寫到 stderr 就中斷。
       - `Can't shim …`（Scoop 建立 shim 時找不到檔案）多半是防毒軟體正在掃描剛解壓縮的執行檔，檔案其實已完整（使用者的電腦裝的是 ESET；兩次都發生在剛下載完的套件，檔案寫入幾秒後 Scoop 仍判斷不存在）。所以安裝作業遇到這個失敗會自動重試（`ScoopCli.RetryDelay`：等 10 秒、30 秒各一次），Scoop 會先清除失敗的安裝，再從快取重新安裝；從快取安裝在實測中都一次成功。重試後仍失敗才結束作業，摘要附上說明。
     - Scoop 本身：下載官方 `get.scoop.sh` 到暫存檔後以 `-ScoopDir` 執行，安裝到 `%SCOOP%`（預設 `%USERPROFILE%\scoop`）。安裝程式只改目前使用者的 `PATH`（HKCU）；它拒絕以系統管理員身分執行，與 App 的 `asInvoker` 一致。
     - 執行原則：本行程已用 `Bypass`，但之後使用者在終端機執行 `scoop` 需要 `RemoteSigned`。只有在 CurrentUser 為 `Restricted`，或為 `Undefined` 且 LocalMachine 也不允許時，才依 Scoop 官方步驟設為 `RemoteSigned -Scope CurrentUser`。確認對話框會列出這項與 `PATH` 的變更。
     - 缺少 Git 時以 Scoop 一併安裝（`scoop update` 與新增 bucket 都需要）；`versions`、`extras` 等 bucket 在安裝前自動加入。
     - 一次只執行一項安裝，逾時 30 分鐘；取消或關閉 App 會結束整個行程樹，Scoop 下次安裝時會自行清除未完成的部分。完成後重新掃描執行檔並更新各實例的 CLI 指令。
     - 測試：指令產生與失敗摘要有單元測試，另有四個僅在 Windows 執行的測試讓腳本實際跑在假的 `scoop.ps1` 上（含中文輸出、`Write-Host`／錯誤記錄轉成文字、終止錯誤）。真正的官方安裝程式不在測試中執行，因為它會修改使用者的 `PATH`。
   - **移除版本** ✅（`BinaryRemoval`）：版本中心每個版本旁有移除按鈕，依來源決定做法；仍被實例使用時（實例的執行檔路徑在受影響的資料夾內）只列出這些實例，不能移除。
     - 使用者 Scoop 的套件：`scoop uninstall <套件>`，與安裝共用同一個作業卡片（逐行輸出、取消、逾時）。Scoop 一次移除套件的所有版本，確認對話框會列出版本；`persist` 資料保留。套件名稱只接受 `[A-Za-z0-9._-]`（第一個字元為英數字），避免被當成 Scoop 的參數或 PowerShell 程式碼。全域 Scoop 需要系統管理員權限，不提供移除。
     - KuraTako 下載的版本：刪除 `bin` 內該版本的資料夾（必須在 `bin` 之內）。
     - 自訂資料夾：只從清單移除，不刪除檔案。
     - Scoop 未完成的安裝（`ScoopCli.IsUnfinished`：`apps\<套件>` 存在但沒有安裝完成時寫入的 manifest）：不會掃描成版本，所以安裝清單的該套件標示「上次安裝未完成」，提供「重新安裝」（Scoop 會先清除失敗的安裝）與移除（同樣是 `scoop uninstall`），並自動展開。只檢查使用者的 Scoop。
     - 安裝清單中標示「已安裝」的套件（在使用者的 Scoop）也有移除按鈕，與版本列的移除相同（`BinaryRemoval.ForScoopPackage`）。
     - 執行中的程式：Scoop 移除或刪除資料夾前，先找出從那個資料夾執行的程式（`AppState.ProgramsUsingAsync`，見第 4 節「執行中的程式」），連同 PID、Port 與命令列列在確認對話框，按鈕改為「結束程式並移除」，先結束再移除。執行中的程式與它載入的 DLL 無法刪除，Scoop 原本會以「Couldn't remove …; it may be in use」中止，留下移除一半的套件（使用者回報）。
   - **移除 Scoop** ✅（`ScoopCli.UninstallScoop`，App 內）：使用者的 Scoop 已安裝時，版本中心的「已安裝 Scoop」提示列有「移除 Scoop…」，與解除安裝程式的移除 Scoop 做法相同（第 7 節），但在作業卡片執行（逐行輸出、取消、逾時），不另開視窗。
     - 確認對話框列出會一併移除的套件（`ScoopCli.Apps`）、位置、指向 Scoop 的預設 PHP／Node.js（會一併取消預設，`RuntimeDefaults.LinkedInto`；包括 PATH 已被其他程式拿掉而留下的 junction），以及從 Scoop 執行、會先結束的程式；可勾選一併刪除 `persist`（`-p`），預設不勾。仍有實例使用 Scoop 的資料庫時只列出這些實例，不能移除。
     - 腳本先解除 Scoop 設為唯讀的連結，再執行 `scoop uninstall scoop` 並以 `Read-Host` 函式代替使用者回答確認（作業卡片的 PowerShell 以 `-NonInteractive` 執行，讀不到輸入）；以 `apps` 是否還在判斷成功。
     - 成功後從使用者 PATH 刪除 Scoop 資料夾內的項目，`PHP_INI_SCAN_DIR` 只指向 Scoop 的資料夾時一併刪除（`RuntimeDefaults.RemoveVariablesInside`），並關閉「啟動時若尚未安裝 Scoop，詢問是否安裝」，使用者剛移除 Scoop，不再每次啟動都詢問。
     - 保留 `persist` 時 Scoop 資料夾仍在，所以掃描的 Scoop 位置要有 `apps` 才算（`BinaryScanner.DefaultScoopRoots`），否則版本中心仍顯示「已安裝 Scoop」。
     - 測試：以 `SCOOP` 指向假的 Scoop、`KURATAKO_HOME` 與 `KURATAKO_ENVIRONMENT_KEY` 指向暫存位置執行 App，經 junction 啟動一個監聽 Port 的 `node.exe`，以 UI Automation 走完整個流程：卡片列出該程式、對話框列出要結束的程式，確認後程式結束、`apps` 移除、`persist` 保留。
   - 🔲 `scoop cleanup` 會刪除舊版本目錄，使用該版本的實例會顯示「找不到資料庫執行檔」。需要提供「實例改用其他版本」（含主要版本升級的提醒）。
   - 🔲 以既有資料目錄建立實例：接手其他工具（例如 Laragon）留下的 MySQL／MariaDB 資料，需檢查版本相容，以及原本的程式是否仍在使用該資料夾。
2. **自訂資料夾** ✅：版本中心「新增資料夾」可加入解壓縮的官方 ZIP（選根目錄或 `bin` 皆可），路徑存於 `settings.json` 的 `customBinaryDirectories`。移除只會從清單拿掉，不刪除檔案；仍被實例使用的版本不能移除。
   - 版本偵測順序：`--version` 輸出 → 執行檔 PE 版本資訊（`8.4.3.0` → `8.4.3`）→ 資料夾名稱。Redis / Valkey 不執行 `--version`：社群移植版的 `redis-server --version` 不會結束、`redis-cli --version` 輸出到管線時是空的。
   - MySQL 與 MariaDB 都有 `mysqld.exe`：有可用的 `--version` 輸出時以是否含 `MariaDB` 判斷，否則看是否有 `mariadbd.exe` / `mariadb.exe` 或資料夾名稱。
3. **遠端 manifest** 🔲：沿用 macOS 版 JSON 結構 ✅（`RemoteManifest` 可直接解析），Windows 使用獨立的 manifest URL，`arch` 為 `x64` / `arm64`，封裝格式為 `.zip`。`requiresRosetta` 欄位接受但忽略。已能掃描 `bin\<engine>\<version>\` ✅，下載與解壓縮尚未實作。
4. **路徑安全** ✅：manifest 的 `version` 以 Windows 規則驗證為單一安全目錄名稱（拒絕 `..`、`\`、`/`、`:`（磁碟代號與 NTFS 替代資料流）、萬用字元、結尾的 `.` 或空白、`CON` / `NUL` / `COM1` 等保留裝置名稱）。

## 3. 引擎差異

所有設定檔中的路徑一律寫成正斜線（`C:/Users/...`）：`my.ini`、`postgresql.conf`、`redis.conf` 與 YAML 的雙引號字串都會把 `\` 當成跳脫字元，而這些引擎在 Windows 上都接受正斜線。

| 引擎 | 狀態 | Windows 作法 |
| :--- | :--- | :--- |
| MySQL | ✅ 已實機驗證（8.4） | 官方 ZIP 或 Scoop。`mysqld --initialize-insecure` 初始化；只用 TCP；設定檔為 `my.ini`；MySQL 8 以上設定 `mysqlx = 0`，避免多個實例搶 33060；驗證外掛依版本設定（5.7 與 8.0–8.3 `default-authentication-plugin`、8.4 `mysql_native_password = ON`、9.x 不設定，否則無法啟動）。**不使用 `skip-name-resolve`**：它會讓 `root@localhost` 無法從 `127.0.0.1` 以 TCP 登入 |
| MariaDB | ✅ 已實機驗證（11.4） | 初始化工具為 `mariadb-install-db.exe --datadir --port`：Windows 版不接受 `--no-defaults` / `--basedir`，而且要求資料目錄不存在 |
| PostgreSQL | ✅ 已實機驗證（17.12） | `initdb --encoding=UTF8 --no-locale --auth=trust`（Windows 沒有 `en_US.UTF-8` 這個 locale 名稱）。KuraTako 產生的 `postgresql.conf` 先 `include_if_exists` initdb 的設定（保留時區等值）再覆寫 `listen_addresses`、`port`，並設 `unix_socket_directories = ''`；`pg_hba.conf` 只允許 loopback。EDB ZIP 必須完整解壓 `share`（含 `timezonesets`），否則 initdb 會失敗 |
| MongoDB | ✅ 已實機驗證（9.0.9） | 官方 ZIP 自 6.0 起不含 `mongosh`：依序在伺服器旁、Scoop `apps\mongosh\current\bin`、`PATH`（MSI 安裝會加入）尋找，找不到時實例頁面顯示安裝方式。單節點 Replica Set（`rs0`）於啟動後以 `replSetInitiate` 建立，並等到節點成為 PRIMARY（最多 15 秒）才視為就緒，避免剛就緒時寫入出現 `NotWritablePrimary` |
| Redis | ✅ 已實機驗證（5.0.14.1） | 無官方 Windows 版，支援社群原生編譯（Scoop `redis` 為 redis-windows；tporadowski 5.x 亦可）。❓ Microsoft Garnet（相容 RESP）尚未支援 |
| Valkey | 🔲 | 沒有可取得的 Windows 版本；自訂資料夾可加入自行編譯的版本 |
| Memcached | ✅ 已實機驗證（1.6.8） | 社群原生編譯（Scoop `memcached`），以命令列參數啟動 |

## 4. PHP 與 Node.js

目標與範圍見 [#12](https://github.com/Nero03026/KuraTako-Windows/issues/12)，實作計畫見 [#9](https://github.com/Nero03026/KuraTako-Windows/issues/9)。

- **模型** ✅：執行環境不是實例（沒有 Port、資料目錄與啟停），所以不加入 `DatabaseEngineType`：加入的話會出現在新增實例對話框，`EngineDriver` 每個 switch 都要處理，而且這個列舉的 JSON 名稱與 macOS 的 manifest 共用。改為另立 `RuntimeType`（`php`、`node`）、`RuntimeMetadata` 與 `InstalledRuntime`，共用 `BinaryScanner` 的 Scoop 掃描、`ScoopCli` 的安裝與移除、`BinaryRemoval`。`ScoopCatalog` 的套件以 `Product`（資料庫引擎或執行環境之一）標示安裝的是什麼。「使用中」指的是目前的預設版本，而不是被實例引用。
- **Scoop 套件** ✅（2026-12-19 查證）：

  | | Main bucket | Versions bucket |
  | :--- | :--- | :--- |
  | Node.js | `nodejs`、`nodejs-lts` | `nodejs18`、`nodejs20`、`nodejs22`、`nodejs24`、`nodejs26` 等 |
  | PHP | `php`（Thread Safe）、`php-nts` | `php54` ～ `php86`、`php86-nts` |

  - 套件名稱比對要接受 `-nts` 後綴，並排除 `phpXX-xdebug`、`php-xdebug`（擴充套件）、`phpstorm` 與 `nodejs-nightly`。
  - Node.js 套件不用 shim，而是以 `env_add_path` 把 `current`、`current\bin` 放到使用者 PATH 最前面；npm 的全域 prefix 在 `persist\<套件>\bin`，所以全域套件是每個 Scoop 套件各一份。
  - PHP 套件以 `env_set` 設定使用者環境變數 `PHP_INI_SCAN_DIR=<套件>\current\cli;…\cli\conf.d`，而這個變數全域只有一份：執行另一個版本的 `php.exe` 會讀到這個套件的 `php.ini` 與擴充，載入 API 版本不符的 DLL。
  - PHP 推薦 Thread Safe 的 `php`：只在命令列使用時兩者都可以，NTS 略快，但 Versions bucket 的舊版只有 Thread Safe（只有 `php86-nts` 提供 NTS），推薦一致的建置比較好理解。版本中心以 `php8ts.dll`／`php8.dll` 判斷並標示 TS／NTS。
  - 版本從 Scoop 的 manifest 或 PE 檔的版本資訊讀取，自訂資料夾則退回資料夾名稱，一律不執行 `php.exe`／`node.exe`（見下方 VC++ 一節）。KuraTako 下載的版本放在 `bin\php\<版本>`（NTS 為 `<版本>-nts`）、`bin\node\<版本>`，版本同樣從 PE 版本資訊讀取。
  - 以 Scoop 安裝前先說明 Scoop 會變更的使用者環境：PHP 的 shim 與 `PHP_INI_SCAN_DIR`、Node.js 的使用者 PATH；系統 PATH 中的版本仍然優先。
  - 移除與資料庫相同：使用者自己的 Scoop 以 `scoop uninstall` 移除（`persist` 資料保留），自訂資料夾只從清單移除；全域 Scoop 需要系統管理員權限，不提供移除。
- **從官方網站下載** ✅（`RuntimeReleases`、`RuntimeInstaller`，2026-12-19 查證）：不經 Scoop，也不變更任何環境變數，下載的版本與 Laragon 的一樣只是一個資料夾。卡片右上角的「從官方網站下載…」開啟對話框，讀取官方的版本清單。
  - PHP：`downloads.php.net/~windows/releases/releases.json` 列出每個版本系列（7.4～8.6）的最新版，含 ZIP 的路徑與 SHA-256。可選 TS 或 NTS，預設 TS（與 Scoop 的推薦一致）。只提供 x64：32 位元 Windows 改用 x86，ARM64 沒有建置，以 x64 模擬執行。下一個版本發布後，舊版會移到 `releases/archives/`，所以清單較舊、下載得到 404 時改從那裡下載。
  - 官方 ZIP 沒有 `php.ini`，也沒有啟用任何擴充：下載時一併啟用 `PhpExtensions.Recommended`（連線資料庫與 Composer 需要的擴充），之後可在「PHP 擴充」變更。
  - 下載時以 `php.ini-development` 建立 `php.ini`（與 Laragon 相同，顯示錯誤）。沒有 `php.ini` 時 PHP 使用內建預設值 `variables_order = "EGPCS"`，`$_ENV` 會有所有環境變數；Laravel 的 `artisan serve` 啟動網站時，會拿掉 `$_ENV` 中不在允許清單的變數，`PHP_INI_SCAN_DIR` 也在內，網站因此讀不到 KuraTako 啟用的擴充。兩個範本都設為 `"GPCS"`。
  - Node.js：`nodejs.org/dist/index.json` 列出所有版本與 LTS 代號（排除預覽版）。預設列出每個主版本的最新版；輸入版本或 npm 範圍（`18.17`、`>=20`）可找其他版本，例如 `.nvmrc` 指定的。ARM64 有原生建置時用它，否則用 x64。SHA-256 從該版本的 `SHASUMS256.txt` 讀取。
  - 下載到 `cache\downloads`，邊下載邊計算 SHA-256，與官方公布的不符就刪除、不解壓縮；60 秒收不到資料視為中斷。解壓縮時拒絕路徑跑出資料夾的項目，確認有 `php.exe`／`node.exe` 後，才把整個資料夾搬到 `bin\php\<版本>` 或 `bin\node\<版本>`（Node.js 去掉 ZIP 內的最上層資料夾）。取消、失敗或 KuraTako 中途結束，都不會留下不完整的版本。
  - 進度顯示在版本中心的作業卡片，與 Scoop 作業共用，同時只能進行一項。移除時刪除資料夾。HTTP 的 User-Agent 只有 `KuraTako/<版本>`。
  - 解壓縮與之後防毒軟體掃描新檔案可能要好幾分鐘，進度卻不動，使用者以為卡住而重新啟動 KuraTako 確認。所以解壓縮逐檔進行並回報已解壓縮的大小與百分比，之後的「設定並移到版本資料夾」另成一個階段；作業卡片顯示經過時間（結束後顯示總時間）。
  - 作業（下載或 Scoop 安裝）成功後，若重新掃描仍找不到新版本（防毒軟體還鎖著新檔案），隔 2、5、10 秒再掃描，過程寫在作業記錄；仍找不到時提示按「重新掃描」，不需要重新啟動 KuraTako。
- **執行中的程式** ✅（`RunningPrograms`、`Platform/RunningPrograms.cs`）：PHP 與 Node.js 卡片列出執行中的 `php.exe`／`node.exe`（開發伺服器等），顯示命令列（`php artisan serve`；參數中的完整路徑只顯示檔名，完整命令列在提示）、PID、監聽的 Port 與執行檔位置，可個別「結束」或「全部結束」（確認後），不必開工作管理員。
  - 以行程映像實際所在的路徑判斷（`QueryFullProcessImageName`），不用 `Process.MainModule`／`Get-Process` 的 `Path`：經由 KuraTako 預設版本的 junction 啟動的程式，Windows 以 junction 的路徑回報，看不出是哪個版本、哪個 Scoop。命令列以 `NtQueryInformationProcess`（`ProcessCommandLineInformation`）讀取，Port 以 `GetExtendedTcpTable` 讀取，都只需要 `PROCESS_QUERY_LIMITED_INFORMATION`。
  - 只列出從 KuraTako 列出的版本、Scoop（包括移除一半、不再列為版本的套件）或 KuraTako 資料夾執行的程式：其他軟體也附帶 `node.exe`（例如 Adobe Creative Cloud），從這裡結束它是誤操作。
  - 結束時連同它啟動的程式（`Process.Kill(entireProcessTree: true)`）：結束 `npm run dev` 也結束它執行的 vite，如同關閉它的終端機。結束前確認 PID 仍是同一個執行檔；結束不了的（以系統管理員身分執行）以通知列出，請使用者在工作管理員結束。
  - 頁面顯示 PHP 與 Node.js 分頁時每 5 秒重新列出，只在清單改變時更新這一區，不重建頁面。
- **以指定版本開啟終端機** ✅（`RuntimeTerminal`）：只影響那個終端機，不變更任何環境變數。沿用 `Shell.OpenPowerShell`，可選擇起始資料夾。
  - PATH 最前面加上該版本的目錄；Node.js 另加 npm 的全域 prefix（讀 `node_modules\npm\npmrc` 的 `prefix=`，Scoop 的套件指向 `persist`）。路徑含 `;` 的資料夾無法放進 PATH（加引號後 PowerShell 找不到其中的指令），直接告知使用者。
  - PHP：有 `cli` 資料夾（Scoop 的套件，或 KuraTako 為其他建置啟用了擴充）時把 `PHP_INI_SCAN_DIR` 設為該版本的 `cli;cli\conf.d`，否則清除它，讓官方 ZIP 與 Laragon 的 PHP 讀自己目錄的 `php.ini`；一律清除 `PHPRC`。
- **專案終端機**：不做。曾實作依專案檔（`.nvmrc`、`package.json` 的 `engines.node`、`composer.json` 的 `require.php` 等）選版本的終端機，使用者回饋用不到，發布前移除（2026-12-19）。要在專案資料夾使用特定版本，用「開啟終端機」的「在資料夾中開啟…」。`VersionRange`（npm 範圍）保留給下載對話框的版本篩選。
- **依專案自動切換 PHP 與 Node.js** ✅（`RuntimeProjects`、`RuntimeShims`、`src/KuraTako.RuntimeShim`）：與上面移除的專案終端機不同，在任何終端機、編輯器或腳本執行 `php`、`node`、`npm`、`npx` 都有效，不必從 KuraTako 開啟。設定預設版本後一律啟用，沒有開關（1.1.0 有開關且預設關閉，依使用者意見移除，2026-12-30）；取消預設時一併移除。舊版設定的預設版本，在更新後第一次掃描時把 shims 加到 PATH 中 `current` 的前面，並以通知說明。PHP 於 1.3.0 加入，與 Node.js 共用同一套程式。
  - PHP：依序看 `.php-version`、`composer.json` 的 `require.php`。`.php-version` 的 `8.2` 指任何 8.2 版；`composer.json` 依 Composer 的語法，`8.2` 只指 8.2.0。`vendor` 裡的套件不算，但它也是一般的資料夾名稱，旁邊有 `composer.json` 時才視為套件資料夾。`config.platform.php` 只影響 Composer 解析套件，不採用。
  - PHP 使用專案指定的版本時，`PHP_INI_SCAN_DIR` 改為該版本的 `cli;cli\conf.d`（沒有 `cli` 資料夾時清除），否則會載入預設版本的擴充。只取代未設定的值，以及 KuraTako 或 Scoop 為其他版本設定的值；其他值是刻意設定的，例如 Composer 重新啟動 PHP 時設為空字串。`PHPRC` 不變。
  - PHP 只有 `php` 有 shim：`php-cgi` 等使用預設版本，網站伺服器使用自己設定的版本。
  - 做法：`runtimes\<php|node>\shims` 放 shim（同一個程式的複本，以指令命名），排在使用者 PATH 的 `current` 前面。沒有採用 shell hook（fnm 的做法）：它要修改 PowerShell 的 profile，對 cmd、IDE 與腳本無效，也可能被執行原則擋下。
  - 從目前的資料夾往上找，最近的優先；同一個資料夾依序看 `.nvmrc`、`.node-version`、`package.json` 的 `engines.node`。`node_modules` 裡的不算（套件的安裝腳本在那裡執行）。無法解讀的 `engines.node` 略過，無法解讀的版本檔則顯示錯誤。
  - 版本檔使用符合的最新版；`engines.node` 只是相容範圍，預設版本符合時就用預設版本。沒有安裝符合的版本時顯示錯誤，不改用其他版本，也不自動下載。
  - 已安裝的版本由 App 每次掃描後寫入 `runtimes\<php|node>\versions.json`，shim 不自己掃描。清單一律包含 Scoop 的版本，關閉 Scoop 掃描時也一樣，因為預設版本可能就是其中之一。在 KuraTako 以外安裝的版本，重新掃描後才會用到；`scoop update` 更新的套件例外，shim 會讀它的 `current` 連結找到新版本。沒有這個檔案時一律使用預設版本，取消預設後仍在執行的 shim 也因此沒有影響。
  - shim 把選定版本的資料夾放到子行程 PATH 中 shims 的位置（排在專案的 `node_modules\.bin` 之後；shims 不在 PATH 中或前面有其他 Node.js 時放最前面），所以 npm 腳本與它啟動的程式使用同一個版本。專案指定版本時使用該版本附帶的 npm：`npm install -g npm` 更新的 npm 可能由各版本共用，不一定支援舊的 Node.js。
  - shim 原樣轉送命令列與啟動資訊（包括 Node.js 的 IPC 使用的 `lpReserved2`），所以直接呼叫 `CreateProcessW`。Job Object 讓 shim 被結束時也結束 Node.js，但不包含它再啟動的程式；關閉終端機視窗或登出時例外，讓 Node.js 有時間完成收尾。啟動後 shim 會關閉自己繼承的 handle，否則另一端不會發現 Node.js 關閉了輸出或 IPC。沒有主控台時（背景行程）以 `DETACHED_PROCESS` 啟動，避免跳出視窗。
  - 以 Native AOT 建置，不需要 .NET runtime。一律是 x64，ARM64 的 Windows 11 以模擬執行 shim，真正的 Node.js 仍是原生的。
  - 限制：系統 PATH 中的 PHP 與 Node.js 仍然優先；以 corepack 啟用的 `yarn`、`pnpm` 本身用預設版本執行。
- **切換預設版本** ✅（新開的終端機使用的版本，`RuntimeDefaults`）：取代 Laragon 的核心功能。
  - 做法：KuraTako 管理的 junction。`<資料根目錄>\runtimes\<php|node>\current` 指向選定的版本，第一次設定時（先以對話框說明）加到使用者 PATH 最前面，並在它前面加上 `shims`（依專案切換）；Node.js 另加 `current\bin`，Scoop 版 Node.js 的 npm 全域套件指令在那裡。切換只改 junction，不需要系統管理員權限，已開啟的終端機也立即生效，而且支援所有來源，包括從 Laragon 匯入的資料夾。沒有採用 `scoop reset <套件>`：它只支援 Scoop 套件，切換後也要重開終端機。
  - Scoop 套件的 junction 指向它的 `current`，而不是版本資料夾，`scoop update` 後仍然有效。junction 以 `FSCTL_SET_REPARSE_POINT` 建立（`Platform/UserEnvironment.cs`）：symbolic link 需要系統管理員權限或開發人員模式，junction 不用；只能指向本機資料夾。
  - PHP：使用者的 `PHP_INI_SCAN_DIR` 固定設為 `current\cli;current\cli\conf.d`，切換版本時不用改。Scoop 的 PHP 把 `php.ini` 放在 `cli`；其他建置沒有這個資料夾（KuraTako 為它啟用擴充後才有），PHP 會略過，改讀自己資料夾中的 `php.ini`。`PHPRC` 有設定時提示。
  - PHP 與 Node.js 都設了預設時，兩者的資料夾一起排在使用者 PATH 最前面，彼此的順序不重要，不會互相推擠。
  - 目前預設的版本不能移除（Scoop 移除或從清單移除都一樣），要先改設其他版本或取消預設。
  - 取消預設：從使用者 PATH 移除 KuraTako 的資料夾並刪除 junction；`PHP_INI_SCAN_DIR` 改回新開的終端機會用到的 Scoop PHP（shim 指向的套件）的 `cli`，沒有的話刪除。
  - 通知區域選單列出 PHP／Node.js 目前的預設版本，可直接切換；還沒設定預設時，改為開啟版本中心（第一次設定要先說明）。
  - **系統 PATH 優先**：Windows 的有效 PATH 是「系統 PATH + 使用者 PATH」，KuraTako 只能改使用者 PATH。官方 MSI 安裝的 Node.js，以及 Laragon 的「加入 PATH」，都寫在系統 PATH（開發機實測），會蓋過 KuraTako 的選擇。所以 KuraTako 從登錄組出新終端機的有效 PATH（HKLM 唯讀 + HKCU），依 `PATHEXT` 逐一資料夾找出會用到的 `php`／`node`（Scoop 的 shim 另讀 `.shim` 檔找出實際的程式）；被蓋過時，列出要使用者自行清除的系統 PATH 項目。KuraTako 不修改系統 PATH。
  - 「目前預設」從實際的 PATH 推導，不另外存一份設定。Scoop 安裝或更新 PHP／Node.js 時，會把自己的 PATH 項目放回最前面並重設 `PHP_INI_SCAN_DIR`。由 KuraTako 執行的 Scoop 作業，完成後自動恢復（失敗或取消時也會，Scoop 可能已經改了）；在 KuraTako 以外執行的，版本中心偵測到後提示，按「恢復」放回。
  - 寫入 HKCU 的 PATH 時，不可用 `Environment.SetEnvironmentVariable(..., EnvironmentVariableTarget.User)`：它以 `REG_SZ` 寫入，會讓 `REG_EXPAND_SZ` 的 PATH 裡的 `%USERPROFILE%` 等變數失效。改用 Registry API 保留值的型別（讀取時用 `DoNotExpandEnvironmentNames`），再廣播 `WM_SETTINGCHANGE`。這屬於 Win32，放在 App 專案（`RegistryUserEnvironment`、`WindowsJunctions`），Core 只定義介面（`IUserEnvironment`、`IJunctions`）。
- **PHP 擴充** ✅（`PhpExtensions`）：版本中心的每個 PHP 版本可勾選啟用 PHP 附帶的擴充：連線資料庫的 `pdo_mysql`、`mysqli`、`pdo_pgsql`、`pgsql`、SQLite，以及 `openssl`、`mbstring`、`curl`、`zip` 等常用的。Scoop 的 `php.ini` 來自 `php.ini-production`，擴充預設都沒有啟用，連不上 KuraTako 的資料庫。
  - 寫在該版本的 `cli\conf.d\kuratako.ini`，不修改 `php.ini`。KuraTako 開啟的終端機與預設版本都把 `cli`、`cli\conf.d` 放進 `PHP_INI_SCAN_DIR`，Scoop 的 PHP 本來就讀那裡。官方 ZIP 與 Laragon 的資料夾沒有 `cli`，由 KuraTako 建立，全部取消時再移除（Scoop 的 `cli` 是 persist 的 junction，不動）。
  - 其他 ini 檔（`php.exe` 旁的 `php-cli.ini` 或 `php.ini`、`cli`、`cli\conf.d`）已啟用的擴充不再寫入：同一個擴充載入兩次，PHP 每次執行都會警告「Module already loaded」。之後才在 `php.ini` 啟用而重複的，對話框會提示，儲存時移除。
  - 擴充以 DLL 名稱寫入（`extension=php_pdo_mysql.dll`）：PHP 7.2 起才接受只寫名稱。`gd` 在 PHP 8 以前是 `php_gd2.dll`。沒有其他 ini 設定 `extension_dir` 時（官方 ZIP 沒有 `php.ini`），另寫 `extension_dir = "ext"`：PHP 內建的預設是 `C:\php\ext`，相對路徑則從 `php.exe` 的資料夾找起（開發機實測）。
  - 由 KuraTako 以 Scoop 安裝的 PHP，安裝完成後啟用 `PhpExtensions.Recommended`，與從官方網站下載的相同；`cli\conf.d\kuratako.ini` 已經存在（Scoop 的 `cli` 是 persist，重新安裝會保留）就不動，維持使用者先前的選擇。
  - 版本中心在缺少 Composer 與 Laravel 所需擴充的 PHP 版本下方提示（`PhpExtensions.MissingEssentials`：`openssl`、`mbstring`、`curl`、`fileinfo`，以及至少一個 PDO 驅動；只算該版本有附帶的），並提供「啟用建議的擴充」，保留已勾選的其他擴充。`ctype`、`tokenizer`、`xml` 等在 Windows 版 PHP 是內建的，不需要啟用。
  - Redis、MongoDB、Memcached 的擴充是 PECL 套件，要對應 PHP 版本、TS／NTS 與編譯器版本，暫不處理。
- **Composer** ✅：不需要另外處理。Scoop 的 `composer`（`composer.ps1`）、官方安裝程式 Composer-Setup 與 Laragon 的 `composer.bat` 都只是以 PATH 上的 `php` 執行 `composer.phar`，所以和 `php` 指令用同一個版本：預設版本與「開啟終端機」選的版本都適用，切換預設版本後也跟著換（開發機實測）。
  - 系統 PATH 中的 PHP 優先時，Composer 也會用它，版本中心已有提示。
  - Composer 需要 `openssl` 擴充：Scoop 與官方 ZIP 的 PHP 預設沒有啟用，`composer install` 會失敗。KuraTako 安裝或下載的 PHP 會自動啟用；其他的由版本中心提示（見「PHP 擴充」）。
  - Scoop 安裝 `composer` 時把 `persist\composer\home\vendor\bin` 加到使用者 PATH 最前面。裡面沒有 `php`，不影響預設版本，也不會觸發「恢復」提示（只看排在前面的 `php`）。
- **VC++ 可轉散發套件** ✅：PHP 需要 VC++ runtime。它的安裝程式是 MSI（Scoop 的 `extras/vcredist2022`），需要系統管理員權限，所以 KuraTako 不代裝，只偵測並提供指引。執行 `php -v` 偵測版本時，若缺少 DLL，Windows 會跳出系統錯誤對話框（`0xC0000135`）：所以 KuraTako 只讀 PE 版本資訊。`System32\vcruntime140.dll` 不存在時，PHP 卡片顯示警告與 Microsoft 下載頁面的連結。❓ 版本太舊時的處理方式。
- **ARM64** ✅：Node.js 有原生 arm64 建置；PHP 只有 x64／x86，在 ARM64 的 Windows 11 上以 x64 模擬執行。版本中心從 PE 標頭讀出架構，與 Windows 不同時標示出來。
- **從 Laragon 搬遷** 🔲：「新增資料夾」已可加入 Laragon 的 PHP、Node.js 版本資料夾。
  - 偵測 Laragon 的位置，把 `bin` 底下的資料庫、PHP、Node.js 資料夾加為自訂資料夾。
  - 資料庫的資料以「既有資料目錄建立實例」接手。❓ 複製一份，或直接使用原資料夾。
  - Laragon 開機自動啟動時會佔用 3306 等 Port。

## 5. 行程管理 ✅

- **啟動**：`ProcessStartInfo.ArgumentList` 傳遞參數（不自行組命令列字串）、`CreateNoWindow = true`，執行檔所在目錄加到 `PATH` 最前面。流程：Port 檢查 → 首次初始化 → 產生設定檔（實例「鎖定自訂設定檔」時略過）→ 啟動 → 寫入 `run.pid` → 間隔逐步拉長的 TCP 健康檢查（30 秒逾時）→ 引擎的啟動後步驟（MongoDB Replica Set）。初始化或啟動失敗時，從輸出中找出真正的錯誤行（`FATAL:`、`[ERROR]`、`error:` 等，略過時間戳記前綴並附上 `HINT:`）作為錯誤訊息。
- **輸出**：stdout / stderr 寫入 `logs\service.log`（超過 10 MB 時輪替）與記憶體環形緩衝區。逐行判斷編碼：合法 UTF-8 就以 UTF-8 解碼，否則用系統 ANSI 字碼頁（繁體中文 Windows 為 CP950）——MySQL 等程式印出的 Windows 系統錯誤訊息是 ANSI 編碼。
- **優雅關閉**：Windows 沒有 `SIGTERM`，各引擎改用自己的關閉方式，送出後等待 10 秒，逾時才 `Process.Kill(entireProcessTree: true)`：

  | 引擎 | 關閉方式 |
  | :--- | :--- |
  | MySQL / MariaDB | 設定具名事件 `MySQLShutdown<PID>`（伺服器在 Windows 上會等待這個事件，不需要帳密）；MySQL 8.4 不建立此事件，改用 `mysqladmin --no-defaults ... shutdown`（密碼經 `MYSQL_PWD` 環境變數傳入） |
  | PostgreSQL | `pg_ctl stop -D <data> -m fast -W` |
  | Redis / Valkey | 內建最小 RESP 用戶端直接送出 `AUTH` 與 `SHUTDOWN`，不依賴 `redis-cli` |
  | MongoDB | 內建最小 BSON / OP_MSG 用戶端送出 `{shutdown: 1, force: true}`，不依賴 `mongosh` |
  | Memcached | 不寫入磁碟，直接結束行程 |

- **孤兒行程** ❓：目前 App 當掉時資料庫會繼續執行，下次開啟時自動接管（已驗證）。若改用 Job Object（`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`）保證不留下行程，「保持在背景執行」模式需要行程脫離 Job，兩種模式如何切換仍待決定。
- **接管驗證** ✅：依 `run.pid` 找到行程後，以 `Process.MainModule.FileName` 完整比對實例的伺服器執行檔路徑（不分大小寫），避免 PID 被重複使用時誤接管。接管的行程無法再擷取輸出，日誌會註明。
- **Port 偵測** ✅：`IPGlobalProperties.GetActiveTcpListeners()` 加上獨佔繫結測試；衝突時以 `GetExtendedTcpTable`（iphlpapi，App 專案）查出佔用的程式名稱與 PID，取代 macOS 的 `lsof`。
- **資源監控** ✅：每 3 秒讀取 `Process.WorkingSet64`。
- **偵測異常結束** ✅：`Process.Exited` 要等行程完全消失才觸發，而被結束的 Redis for Windows 會先設定結束代碼、再花一分鐘以上才真正消失（檔案也一直被鎖住）。資源監控每 3 秒呼叫 `InstanceProcessManager.PollExits()` 讀取 `HasExited`（看的是結束代碼），讓「異常結束」在幾秒內顯示。Port 在結束代碼設定時就已釋放。

## 6. 介面

- 主視窗 ✅：`NavigationView`（對應 macOS 的 `NavigationSplitView`）、Mica 背景，標題列延伸到內容區（`ExtendsContentIntoTitleBar`）並顯示 App 圖示。左側為實例列表（狀態燈號）、執行中數量與「全部啟動 / 全部停止」；頁尾為「新增實例」、「版本中心」、設定。左側收合為圖示列時，狀態燈號改為圖示上的徽章，「全部啟動 / 全部停止」改為直排圖示按鈕。
- 實例詳細頁 ✅：狀態、PID、記憶體、運行時間；連線網址與 CLI 指令（可複製）、測試連線、開啟 CLI；自動啟動與鎖定設定檔開關；即時日誌（關鍵字篩選、自動捲動、清空）；開啟資料夾、編輯設定檔、刪除實例。
- 新增實例對話框 ✅：依引擎顯示對應選項（PostgreSQL 使用者、Redis 密碼與 AOF、MongoDB Replica Set、Memcached 記憶體上限），自動建議未被使用的 Port。
- 版本中心 ✅：分「資料庫」與「PHP 與 Node.js」兩個分頁（記住上次的選擇）。依引擎列出偵測到的版本與來源、各實例使用狀況；Scoop 套件可一鍵安裝（或複製指令自行執行），安裝進度、取消與結果顯示在頁首的卡片；未安裝 Scoop 時提供「安裝 Scoop」。在其他頁面完成安裝時以橫幅通知，失敗時可直接查看安裝過程。
- 歡迎頁 ✅：依目前狀態引導下一步：安裝 Scoop → 安裝資料庫 → 建立實例。MongoDB 實例找不到 `mongosh` 時，實例頁面提供「以 Scoop 安裝」。
- 結束 App ✅：預設先優雅停止所有資料庫（顯示進度遮罩）再關閉；可改為「保持在背景執行」，下次開啟時接管。
- 通知區域圖示（對應 MenuBarExtra）✅（`Platform/TrayIcon.cs`）：直接以 Win32 `Shell_NotifyIconW`（`NOTIFYICON_VERSION_4`）實作，搭配隱藏的頂層視窗接收訊息，不使用 `H.NotifyIcon.WinUI`，少一個相依套件。
  - 按一下圖示開啟視窗；右鍵選單（`TrackPopupMenuEx`）列出執行中數量、各實例（啟動／停止、重新啟動、複製連線網址、在 KuraTako 中開啟）、PHP 與 Node.js 的預設版本（可切換）、全部啟動／全部停止、開啟 KuraTako、版本中心、設定，以及「關店」。「保持在背景執行」模式另有「結束 KuraTako（資料庫繼續執行）」。
  - 選單跟隨系統深淺色：以 uxtheme 未公開的序號函式（135 `SetPreferredAppMode`、133、104、136）啟用 Win32 深色選單，與檔案總管相同；找不到這些函式時維持淺色。系統切換深淺色（`WM_SETTINGCHANGE` `ImmersiveColorSet`）時重新套用。
  - Explorer 重新啟動時（`TaskbarCreated`）重新加入圖示。Windows 11 預設把新圖示放在「^」隱藏區，使用者可拖到工作列上或在設定中釘選。
  - 通知：視窗隱藏時，資料庫異常結束、錯誤與 Scoop 作業完成會以圖示的通知（`NIF_INFO`，Windows 10/11 顯示為通知中心的訊息）告知。不可加 `NIIF_LARGE_ICON`：圖示不是大圖示尺寸時 Windows 會以 `ERROR_INCORRECT_SIZE` 拒絕整則通知。
- 關閉視窗 ✅：預設縮到通知區域，資料庫繼續執行（設定「關閉視窗時縮到通知區域」，`closeToTray`）；第一次會以通知說明（`trayHintShown`）。關閉這個設定時，關閉視窗就依「結束 KuraTako 時」的設定結束。
- 關店 ✅：左側「全部啟動／全部停止」下方與圖示選單的「關店」一律先優雅停止所有資料庫（顯示進度遮罩），再結束 App，不受「結束 KuraTako 時」設定影響。
- 開機自動啟動 🔲：登入 Windows 時啟動 KuraTako（HKCU `Run` 機碼，不需要系統管理員權限），搭配實例的「自動啟動」，讓資料庫像在 Laragon 時一樣開機就可用。
- 單一執行個體 ✅：以資料目錄完整路徑的雜湊命名的 Mutex 與事件（`Platform/SingleInstance.cs`）；再次開啟 KuraTako 時通知已在執行的那一個顯示視窗，自己直接結束。不同的 `KURATAKO_HOME` 可同時執行。
- 登出／關機與 Restart Manager ✅：隱藏視窗處理 `WM_QUERYENDSESSION`／`WM_ENDSESSION`。Restart Manager（安裝程式升級）要求關閉時走一般的結束流程；登出或關機時在回傳前停止資料庫（最多 20 秒，並以 `ShutdownBlockReasonCreate` 顯示原因）。已以 `RmShutdown` 驗證：視窗縮到通知區域時，App 也會優雅停止資料庫並在 0.3 秒內結束。
- 外部工具：開啟 CLI ✅，指令以 `-EncodedCommand` 傳給 Windows PowerShell，參數經 `SafeFormat.PowerShellQuote` 處理；Redis 密碼經 `REDISCLI_AUTH` 環境變數傳入，不出現在行程列表。
  - 不呼叫 `wt.exe`：`wt.exe new-tab <指令>` 套用預設設定檔的設定，而預設設定檔勾了「以系統管理員身分執行」（`"elevate": true`）時，從非提升權限的 KuraTako 呼叫會什麼都不開，也不回報錯誤（開發機實測），`wt.exe` 沒有參數可以略過。改為以新主控台啟動 `powershell.exe`，由 Windows 的「預設終端機應用程式」接手（Windows 11 預設為 Windows Terminal），它不套用 `elevate`。設定頁不再提供終端機選項。
- 資料庫工具 ✅（`DatabaseClients`）：MySQL、MariaDB、PostgreSQL 實例可「以 HeidiSQL 開啟」或「以 DBeaver 開啟」，連線資料由命令列帶入；按鈕預設上次用的工具，選單可改用另一個。其他用戶端（TablePlus、DataGrip、MongoDB Compass 等）尚未支援。
  - 尋找：使用者指定的路徑、`Program Files`（兩種）、`%LOCALAPPDATA%\Programs`、`%LOCALAPPDATA%`、`C:\laragon\bin`、Scoop 的 `apps\<套件>\current`，最後是解除安裝項目（`DisplayName` 含名稱者的 `InstallLocation`、`DisplayIcon`）與 `App Paths` 登錄機碼（HKCU 與唯讀的 HKLM 64／32 位元）。每次顯示實例時重新找，裝好就能用；找不到時選單提供「指定位置…」。
  - HeidiSQL（12.x 原始碼 `apphelpers.pas` 查證）：以正規表示式讀取原始命令列，接受 `--host="值"` 這種加引號的長參數，因此這是唯一不用 `ArgumentList` 的地方，改組命令列。傳 `--nettype`（MySQL／MariaDB 為 0，PostgreSQL 為 8）、`--host`、`--port`、`--user`、`--password`，PostgreSQL 另傳 `--databases=postgres`；沒有 `-d` 時 HeidiSQL 建立用完即刪的暫時工作階段，不會留在它的工作階段清單。值含雙引號、空白、控制字元或以 `-` 開頭時無法安全傳遞，略過該參數（密碼略過時提示使用者在 HeidiSQL 輸入）；空值也略過，因為 `""` 會被當成兩個引號字元。
  - DBeaver：`-con "driver=…|host=…|port=…|user=…|password=…|savePassword=true|name=KuraTako · <名稱>|connect=true"`，未指定 `save` 時為暫時連線。驅動 ID 從 DBeaver 26.1 的 `plugin.xml` 查證：`mysql8`、`mariaDB`、`postgres-jdbc`（`postgresql` 是舊驅動）。值不能含 `|` 或 `=`，含有時略過；名稱中的這些字元改為空白。

## 7. 發佈

- unpackaged、self-contained（隨附 .NET 與 Windows App SDK）✅。只以安裝程式發佈，不提供免安裝版。
- 安裝程式 ✅：Inno Setup 7（`installer/KuraTako.iss`），編譯器來自 NuGet 套件 `Tools.InnoSetup`，建置機器不需要另外安裝。`dotnet build installer -c Release -p:Platform=x64`（或 `ARM64`）會先發佈 App，再產出 `artifacts\installer\KuraTako-<版本>-win-<x64|arm64>-setup.exe`。
  - 選擇 Inno Setup 而不是 MSI／MSIX：WiX 7 需要先接受 OSMF EULA 才能建置；MSIX 需要簽章憑證，而且 App 刻意設計為免封裝（沒有 package identity）。Inno Setup 可免費使用，原生支援每位使用者各自安裝、繁體中文精靈，以及跟隨系統深淺色。
  - 每位使用者各自安裝（`PrivilegesRequired=lowest`）：裝到 `%LOCALAPPDATA%\Programs\KuraTako`，建立開始功能表捷徑與 HKCU 的解除安裝項目；不需要系統管理員權限，不寫 HKLM。
  - x64 使用 64 位元安裝程式。Inno Setup 沒有原生 ARM64 安裝程式，ARM64 版改用 32 位元（x86）安裝程式，並限定只能在 ARM64 Windows 上安裝原生 ARM64 的 App。
  - 升級：安裝程式透過 Restart Manager 關閉執行中的 KuraTako。App 走一般的關閉流程，依設定優雅停止資料庫；完成頁可重新開啟 App。
  - 解除安裝：解除安裝程式不支援 Restart Manager，因此 App 執行期間持有具名 Mutex `KuraTako.Running`；偵測到它時會請使用者先結束 App（重試／取消）。靜默解除安裝無法詢問，會直接中止，不留下移除一半的檔案。
  - 解除安裝選項 ✅（`installer/UninstallOptions.iss`）：確認解除安裝後，以一個表單列出 KuraTako 留下的東西，勾選的才一併移除，全部預設不勾；只列出實際存在的項目，表單只有「繼續」（以其他方式關閉視為都不勾）。靜默解除安裝一律保留。KuraTako 的程式檔案移除後依序執行：
    - 移除 Scoop（下方），可再勾選刪除 `persist`（`scoop uninstall scoop -p`）。
    - 環境變數：從使用者 PATH 移除 `RuntimeDefaults.PathEntries` 的資料夾；`PHP_INI_SCAN_DIR` 仍是 KuraTako 的值時，與「取消預設」相同，改回 Scoop 的 `php` shim 指向的 PHP 的 `cli`，沒有的話刪除。PATH 以 `REG_EXPAND_SZ` 寫回，其他項目保留原樣，最後廣播 `WM_SETTINGCHANGE`。勾選刪除資料目錄時一併勾選這一項（可取消），因為這些資料夾都在資料目錄裡。
    - 資料目錄（`%LOCALAPPDATA%\KuraTako`，不理會開發用的 `KURATAKO_HOME`）：先以 WMI 找出從資料目錄執行、或命令列提到它的行程（例如資料放在實例資料夾的 Scoop 版 `mysqld`、經由 `runtimes` junction 執行的 `php artisan serve`），連同監聽的 Port（`MSFT_NetTCPConnection`）列出，詢問是否結束；同意時以 `taskkill /F` 結束，等最多 15 秒讓它們放開檔案，仍結束不了的（例如以系統管理員身分執行）請使用者在工作管理員結束（重試／取消）。選「否」或取消則保留資料目錄。`DelTree` 只刪除 `runtimes` 的 junction 本身，不進入指向的版本資料夾。
    - 測試：以另一個測試安裝程式引入同樣的檔案，以 `/DEnvironmentKey=` 改用暫時的 HKCU 機碼，驗證 PATH 與 `PHP_INI_SCAN_DIR` 的處理（不動到真正的環境變數）。
  - 移除 Scoop ✅（`installer/ScoopRemoval.iss`）：只在使用者的 Scoop（`%SCOOP%`，預設 `%USERPROFILE%\scoop`）存在時提供。選項列出 Scoop 位置與以 Scoop 安裝的程式，說明 KuraTako 以外的軟體也會被移除。
    - 開一個 PowerShell 視窗執行 `scoop uninstall scoop`，並代替使用者回答 Scoop 自己的「Are you sure? (yN)」。之前先檢查是否有程式從 `apps` 內執行：有的話列出程式、PID 與監聽的 Port（開發伺服器），按 Enter 即以 `Stop-Process -Force` 結束（輸入 `n` 則不移除）；結束不了的（例如以系統管理員身分執行）才開啟工作管理員，等使用者結束後按 Enter 重新檢查。已列出的行程會等到真正從行程列表消失（最多 3 分鐘），因為 Redis for Windows 結束後仍會鎖住檔案約一分鐘。
    - 判斷是否從 `apps` 執行時，用行程映像實際所在的路徑（`QueryFullProcessImageName`），而不是 `Get-Process` 的 `Path`：KuraTako 的預設 PHP／Node.js 經由 `runtimes\<php|node>\current` junction 指向 Scoop 的套件，Windows 以啟動時的路徑（`...\KuraTako\runtimes\node\current\node.exe`）回報這些行程，原本的檢查因此漏掉 `php artisan serve`、`npm run dev` 等，Scoop 移除到一半就在執行中的 `node.exe`、已載入的 `php_curl.dll` 遇到「拒絕存取」（使用者回報）。映像路徑在中間的連結被刪除後仍然正確；`apps` 本身以 `GetFinalPathNameByHandle` 取得實際路徑比對。
    - Scoop 把每個套件的 `current` 與指向 `persist` 的連結（junction）設為唯讀，而 `scoop uninstall scoop`（`bin\uninstall.ps1`）刪除套件前不解除這些連結，`Remove-Item` 遇到第一個就以「拒絕存取」中止，留下移除一半的 Scoop（使用者回報，在假的 Scoop 上重現）。所以先以 `attrib -R /L` 加 `Directory.Delete`（不遞迴）解除 `apps` 內所有連結，不進入連結內，`persist` 的資料因此保留；沒有 `current` 時 Scoop 從版本資料夾判斷版本。
    - Scoop 移除套件時在錯誤的資料夾找它加到 PATH 的項目（`unlink_current` 收到套件資料夾而非版本資料夾），Node.js 等套件的 `apps\<套件>\current` 會留在使用者 PATH。完整移除後，KuraTako 刪掉 PATH 中 Scoop 的 `apps` 與 `shims` 項目。
    - Scoop 移除時會先刪掉自己，遇到被鎖住的檔案才中止，所以以 `apps` 資料夾是否還在判斷成功與否；失敗時告知重新開機後再試，或直接刪除 Scoop 資料夾。
    - 測試：以不同 `AppId` 的測試安裝程式引入同一個檔案，在假的 Scoop 上驗證靜默保留、執行中程式的等待、唯讀連結與移除結果（不動到本機已安裝的 KuraTako）。
  - `AppId` 固定，不可更改，否則升級會變成另一個獨立的安裝。
- 不使用 GitHub Actions：私人 repo 的 Windows runner 以 2 倍計算分鐘數，因此測試、App 建置與發版都在本機執行。
- GitHub Release ✅：`installer/Publish-Release.ps1` 在本機執行測試、建置兩個安裝程式，連同 `SHA256SUMS.txt` 以 `gh release create` 發佈為最新的 Release，tag `v<Version>` 由 GitHub 建在目前的提交上。執行前要求在乾淨且與 `origin/main` 一致的 `main` 上、tag 尚未存在；`-DryRun` 只建置，不發佈。發佈說明由 `installer/release-notes-header.md`（下載說明）加上 CHANGELOG 對應版本的段落組成。
- 程式碼簽章 🔲：未簽章的安裝程式與執行檔會觸發 SmartScreen 警告，正式發佈前需評估 Azure Trusted Signing 或程式碼簽章憑證。

## 8. 開發與疑難排解 ✅

- 環境變數 `KURATAKO_HOME` 指定另一個資料根目錄（`settings.json` 與所有實例都在其中），開發與測試時不會動到 `%LOCALAPPDATA%\KuraTako`。
- 環境變數 `KURATAKO_ENVIRONMENT_KEY` 指定 HKCU 下的另一個機碼（例如 `Software\KuraTako-Dev\Environment`），取代 `Environment` 存放使用者環境變數，也不廣播 `WM_SETTINGCHANGE`：測試「設為預設」時不會改到真正的 PATH。
- 未處理的例外附加寫入資料根目錄的 `crash.log`。
