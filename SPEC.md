# KuraTako for Windows — 規格與移植決策

本文件只記錄 **Windows 版與 macOS 版不同的地方**。產品定位、支援引擎與版本、實例隔離、UI 結構等共通設計，以 [macOS 版 SPEC.md](https://github.com/Nero03026/KuraTako/blob/main/SPEC.md) 為準。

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
       - `Can't shim …`（Scoop 建立 shim 時找不到檔案）多半是防毒軟體正在掃描剛解壓縮的執行檔，檔案其實已完整：摘要後會附上說明，請使用者再按一次「安裝」。
     - Scoop 本身：下載官方 `get.scoop.sh` 到暫存檔後以 `-ScoopDir` 執行，安裝到 `%SCOOP%`（預設 `%USERPROFILE%\scoop`）。安裝程式只改目前使用者的 `PATH`（HKCU）；它拒絕以系統管理員身分執行，與 App 的 `asInvoker` 一致。
     - 執行原則：本行程已用 `Bypass`，但之後使用者在終端機執行 `scoop` 需要 `RemoteSigned`。只有在 CurrentUser 為 `Restricted`，或為 `Undefined` 且 LocalMachine 也不允許時，才依 Scoop 官方步驟設為 `RemoteSigned -Scope CurrentUser`。確認對話框會列出這項與 `PATH` 的變更。
     - 缺少 Git 時以 Scoop 一併安裝（`scoop update` 與新增 bucket 都需要）；`versions`、`extras` 等 bucket 在安裝前自動加入。
     - 一次只執行一項安裝，逾時 30 分鐘；取消或關閉 App 會結束整個行程樹，Scoop 下次安裝時會自行清除未完成的部分。完成後重新掃描執行檔並更新各實例的 CLI 指令。
     - 測試：指令產生與失敗摘要有單元測試，另有四個僅在 Windows 執行的測試讓腳本實際跑在假的 `scoop.ps1` 上（含中文輸出、`Write-Host`／錯誤記錄轉成文字、終止錯誤）。真正的官方安裝程式不在測試中執行，因為它會修改使用者的 `PATH`。
   - 🔲 `scoop cleanup` 會刪除舊版本目錄，使用該版本的實例會顯示「找不到資料庫執行檔」。需要提供「實例改用其他版本」（含主要版本升級的提醒）。
2. **自訂資料夾** ✅：版本中心「新增資料夾」可加入解壓縮的官方 ZIP（選根目錄或 `bin` 皆可），路徑存於 `settings.json` 的 `customBinaryDirectories`。仍被實例使用的版本不能移除。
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

## 4. 行程管理 ✅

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

## 5. 介面

- 主視窗 ✅：`NavigationView`（對應 macOS 的 `NavigationSplitView`）、Mica 背景，標題列延伸到內容區（`ExtendsContentIntoTitleBar`）並顯示 App 圖示。左側為實例列表（狀態燈號）、執行中數量與「全部啟動 / 全部停止」；頁尾為「新增實例」、「版本中心」、設定。左側收合為圖示列時，狀態燈號改為圖示上的徽章，「全部啟動 / 全部停止」改為直排圖示按鈕。
- 實例詳細頁 ✅：狀態、PID、記憶體、運行時間；連線網址與 CLI 指令（可複製）、測試連線、開啟 CLI；自動啟動與鎖定設定檔開關；即時日誌（關鍵字篩選、自動捲動、清空）；開啟資料夾、編輯設定檔、刪除實例。
- 新增實例對話框 ✅：依引擎顯示對應選項（PostgreSQL 使用者、Redis 密碼與 AOF、MongoDB Replica Set、Memcached 記憶體上限），自動建議未被使用的 Port。
- 版本中心 ✅：依引擎列出偵測到的版本與來源、各實例使用狀況；Scoop 套件可一鍵安裝（或複製指令自行執行），安裝進度、取消與結果顯示在頁首的卡片；未安裝 Scoop 時提供「安裝 Scoop」。在其他頁面完成安裝時以橫幅通知，失敗時可直接查看安裝過程。
- 歡迎頁 ✅：依目前狀態引導下一步：安裝 Scoop → 安裝資料庫 → 建立實例。MongoDB 實例找不到 `mongosh` 時，實例頁面提供「以 Scoop 安裝」。
- 結束 App ✅：預設先優雅停止所有資料庫（顯示進度遮罩）再關閉；可改為「保持在背景執行」，下次開啟時接管。
- 系統匣圖示（對應 MenuBarExtra）🔲：候選 `H.NotifyIcon.WinUI`。
- 外部工具：開啟 CLI ✅，使用 Windows Terminal（`wt.exe new-tab`）或 PowerShell，指令以 `-EncodedCommand` 傳遞，參數經 `SafeFormat.PowerShellQuote` 處理；Redis 密碼經 `REDISCLI_AUTH` 環境變數傳入，不出現在行程列表。資料庫用戶端（TablePlus、DBeaver、DataGrip、HeidiSQL、MongoDB Compass 等）偵測 🔲，改以安裝路徑或 `App Paths` 登錄機碼（HKCU / 唯讀 HKLM）。

## 6. 發佈

- unpackaged、self-contained（隨附 .NET 與 Windows App SDK）✅。只以安裝程式發佈，不提供免安裝版。
- 安裝程式 ✅：Inno Setup 7（`installer/KuraTako.iss`），編譯器來自 NuGet 套件 `Tools.InnoSetup`，建置機器不需要另外安裝。`dotnet build installer -c Release -p:Platform=x64`（或 `ARM64`）會先發佈 App，再產出 `artifacts\installer\KuraTako-<版本>-win-<x64|arm64>-setup.exe`。
  - 選擇 Inno Setup 而不是 MSI／MSIX：WiX 7 需要先接受 OSMF EULA 才能建置；MSIX 需要簽章憑證，而且 App 刻意設計為免封裝（沒有 package identity）。Inno Setup 可免費使用，原生支援每位使用者各自安裝、繁體中文精靈，以及跟隨系統深淺色。
  - 每位使用者各自安裝（`PrivilegesRequired=lowest`）：裝到 `%LOCALAPPDATA%\Programs\KuraTako`，建立開始功能表捷徑與 HKCU 的解除安裝項目；不需要系統管理員權限，不寫 HKLM。
  - x64 使用 64 位元安裝程式。Inno Setup 沒有原生 ARM64 安裝程式，ARM64 版改用 32 位元（x86）安裝程式，並限定只能在 ARM64 Windows 上安裝原生 ARM64 的 App。
  - 升級：安裝程式透過 Restart Manager 關閉執行中的 KuraTako。App 走一般的關閉流程，依設定優雅停止資料庫；完成頁可重新開啟 App。
  - 解除安裝：解除安裝程式不支援 Restart Manager，因此 App 執行期間持有具名 Mutex `KuraTako.Running`；偵測到它時會請使用者先結束 App（重試／取消）。靜默解除安裝無法詢問，會直接中止，不留下移除一半的檔案。資料目錄一律保留，完成訊息會告知位置。
  - `AppId` 固定，不可更改，否則升級會變成另一個獨立的安裝。
- 不使用 GitHub Actions：私人 repo 的 Windows runner 以 2 倍計算分鐘數，因此測試、App 建置與發版都在本機執行。
- GitHub Release ✅：`installer/Publish-Release.ps1` 在本機執行測試、建置兩個安裝程式，連同 `SHA256SUMS.txt` 以 `gh release create` 發佈為最新的 Release，tag `v<Version>` 由 GitHub 建在目前的提交上。執行前要求在乾淨且與 `origin/main` 一致的 `main` 上、tag 尚未存在；`-DryRun` 只建置，不發佈。發佈說明由 `installer/release-notes-header.md`（下載說明）加上 CHANGELOG 對應版本的段落組成。
- 程式碼簽章 🔲：未簽章的安裝程式與執行檔會觸發 SmartScreen 警告，正式發佈前需評估 Azure Trusted Signing 或程式碼簽章憑證。

## 7. 開發與疑難排解 ✅

- 環境變數 `KURATAKO_HOME` 指定另一個資料根目錄（`settings.json` 與所有實例都在其中），開發與測試時不會動到 `%LOCALAPPDATA%\KuraTako`。
- 未處理的例外附加寫入資料根目錄的 `crash.log`。
