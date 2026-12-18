# KuraTako for Windows — 規格與移植決策

本文件只記錄 **Windows 版與 macOS 版不同的地方**。產品定位、支援引擎與版本、實例隔離、UI 結構等共通設計，以 [macOS 版 SPEC.md](https://github.com/Nero03026/KuraTako/blob/main/SPEC.md) 為準。

狀態標記：✅ 已實作　🔲 尚未實作　❓ 待決定

---

## 1. 核心原則在 Windows 上的對應

| 原則 | Windows 作法 |
| :--- | :--- |
| 零 Docker | 直接以 `Process` 啟動原生 `.exe`，不使用 WSL、Hyper-V 或容器 |
| 免管理員權限 | `app.manifest` 固定 `asInvoker` ✅；資料只寫入 `%LOCALAPPDATA%` ✅；**不註冊 Windows 服務**（`sc create`、`mysqld --install`）、不寫 `HKLM`、不修改 `hosts` |
| 僅限本機 | 所有設定檔綁定 `127.0.0.1`。這也能避免 Windows 防火牆在第一次啟動資料庫時跳出「允許存取」對話框 |
| 多版本共存 | 與 macOS 相同的 `instances\<GUID>\` 隔離結構 ✅ |

## 2. 執行檔來源

1. **Scoop**（取代 Homebrew）🔲：安裝在 `%USERPROFILE%\scoop`（或 `SCOOP` 環境變數），不需管理員權限，與零權限原則一致。掃描 `apps\<app>\<version>\` 與 `apps\<app>\current\`。
   - 不採用 winget / Chocolatey：多數資料庫套件是 MSI 安裝程式，需要管理員權限並會註冊系統服務。
   - ❓ 各引擎對應的 Scoop bucket 與套件名稱需實際查證後建立目錄（對應 macOS 版的 `HomebrewFormulaCatalog`）。
2. **遠端 manifest** 🔲：沿用 macOS 版 JSON 結構 ✅（`RemoteManifest` 可直接解析），Windows 使用獨立的 manifest URL，`arch` 為 `x64` / `arm64`，封裝格式為 `.zip`。`requiresRosetta` 欄位接受但忽略。
3. **路徑安全** ✅：manifest 的 `version` 以 Windows 規則驗證為單一安全目錄名稱（拒絕 `..`、`\`、`/`、`:`（磁碟代號與 NTFS 替代資料流）、萬用字元、結尾的 `.` 或空白、`CON` / `NUL` / `COM1` 等保留裝置名稱）。

## 3. 引擎差異

| 引擎 | Windows 原生支援 | 備註 |
| :--- | :--- | :--- |
| MySQL | ✅ 官方 ZIP | 無 Unix Socket：只用 TCP，設定 `skip-name-resolve`；預設設定檔改名為 `my.ini` |
| MariaDB | ✅ 官方 ZIP | 初始化工具為 `mariadb-install-db.exe`（Windows 版參數與 Unix 不同，需另外處理） |
| PostgreSQL | ✅ EDB 官方 ZIP | `initdb` / `pg_ctl` 用法與 macOS 相同 |
| MongoDB | ✅ 官方 ZIP | `mongosh` 為獨立下載 |
| Redis | ❌ 無官方版 | ❓ 候選：Microsoft **Garnet**（原生 .NET、相容 RESP）、Memurai（商業授權）、社群移植版（停在 5.x） |
| Valkey | ❌ 無官方版 | ❓ 同上 |
| Memcached | ❌ 無官方版 | ❓ 社群編譯版本，或先不支援 |

## 4. 行程管理 🔲

- **啟動**：`ProcessStartInfo.ArgumentList` 傳遞參數（不自行組命令列字串）、`CreateNoWindow = true`，stdout/stderr 同 macOS 版寫入 `logs\service.log` 與記憶體環形緩衝區。
- **優雅關閉**：Windows 沒有 `SIGTERM`。優先使用引擎自己的關閉指令：`mysqladmin shutdown`、`pg_ctl stop -m fast`、`redis-cli shutdown`、`mongosh` 執行 `db.adminCommand({shutdown: 1})`；逾時（10 秒）才 `Process.Kill()`。
- **孤兒行程**：❓ 「結束 App 時停止所有資料庫」可用 Job Object（`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`）保證 App 當掉時也不留下行程；但「保持在背景執行」與 App 重開後接管需要行程脫離 Job。需決定兩種模式如何切換。
- **接管驗證**：依 `run.pid` 找到行程後，以 `Process.MainModule.FileName` 比對實例的伺服器執行檔路徑（不分大小寫），避免 PID 被重複使用時誤接管。
- **Port 偵測**：`IPGlobalProperties.GetActiveTcpListeners()`；佔用程式以 `GetExtendedTcpTable`（iphlpapi）查 PID，取代 macOS 的 `lsof`。
- **資源監控**：`Process.WorkingSet64`。

## 5. 介面 🔲

- 主視窗：`NavigationView`（對應 macOS 的 `NavigationSplitView`），Mica 背景 ✅（目前僅有引擎列表骨架）。
- 系統匣圖示（對應 MenuBarExtra）：候選 `H.NotifyIcon.WinUI`。
- 外部工具：終端機為 Windows Terminal（`wt.exe`）、PowerShell、cmd；資料庫用戶端為 TablePlus、DBeaver、DataGrip、HeidiSQL、MongoDB Compass 等，改以安裝路徑或 `App Paths` 登錄機碼偵測。開啟 CLI 時以 `SafeFormat.PowerShellQuote` 處理參數 ✅。

## 6. 發佈 🔲

- unpackaged、self-contained（隨附 .NET 與 Windows App SDK），先以 ZIP 發佈；之後評估 Inno Setup 或 MSIX。
- 程式碼簽章：未簽章的執行檔會觸發 SmartScreen 警告，正式發佈前需評估 Azure Trusted Signing 或程式碼簽章憑證。
