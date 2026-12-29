# 變更紀錄（Changelog）

本檔案記錄 **KuraTako for Windows** 的所有重要變更。
格式參考 [Keep a Changelog](https://keepachangelog.com/zh-TW/1.1.0/)，版本編號遵循 [語意化版本](https://semver.org/lang/zh-TW/)。

---

## [Unreleased]

## [1.3.0] - 2026-12-30

### 新增
- 依專案自動切換 PHP 版本：設定預設的 PHP 後，執行 `php` 會依專案的 `.php-version` 或 `composer.json` 的 `require.php` 使用符合的版本，並載入該版本自己的擴充；沒有指定時使用預設版本。Composer 也適用。更新前已設定預設版本的使用者會自動啟用，已開啟的終端機與編輯器要重新開啟一次

## [1.2.0] - 2026-12-30

### 變更
- 依專案自動切換 Node.js 版本改為一律啟用，移除版本中心的開關：設定預設的 Node.js 後就會依專案切換。更新前已設定預設版本的使用者會自動啟用，已開啟的終端機與編輯器要重新開啟一次

### 修正
- `package.json` 的 `engines.node` 含有無效字元，或 KuraTako 的版本清單損壞時，`node`、`npm` 會直接當掉；現在前者略過，後者顯示訊息並說明如何處理

## [1.1.0] - 2026-12-30

### 新增
- 依專案自動切換 Node.js 版本：在版本中心開啟後，執行 `node`、`npm`、`npx` 會依專案的 `.nvmrc`、`.node-version` 或 `package.json` 的 `engines.node` 使用符合的版本，沒有指定時使用預設版本。終端機、編輯器與腳本都適用，不需要設定 shell。預設關閉

## [1.0.0] - 2026-12-20

### 新增
- 通知區域（工作列右下角）圖示：按一下開啟視窗；右鍵選單可看執行中數量、啟動／停止／重新啟動各實例、複製連線網址、全部啟動／全部停止，並可開啟版本中心與設定。選單跟隨系統深淺色
- 關閉視窗時縮到通知區域，資料庫繼續執行（可在設定關閉）；第一次會以通知說明。視窗隱藏時，資料庫異常結束、錯誤與 Scoop 作業完成都會以通知告知
- 「關店」：左側與圖示選單都有，一律先停止所有資料庫再結束 KuraTako
- 版本中心可移除已安裝的版本：Scoop 套件以 `scoop uninstall` 移除，KuraTako 下載的版本刪除資料夾，自訂資料夾只從清單移除；仍有實例使用時會列出這些實例，不能移除；還有程式從那個版本執行時，確認對話框會列出這些程式，結束後再移除。「以 Scoop 安裝」清單中標示「已安裝」的套件也有移除按鈕
- Scoop 上次沒有裝完的套件，在版本中心標示「上次安裝未完成」，可以「重新安裝」，或直接移除留下的檔案
- 再次開啟 KuraTako 時改為顯示已在執行的視窗，不會開出第二個
- 版本中心新增「PHP 與 Node.js」分頁：列出 Scoop、自訂資料夾中的 PHP 與 Node.js 版本（PHP 標示 TS／NTS），可用 Scoop 一鍵安裝常用版本或移除。安裝前會先說明 Scoop 對使用者環境變數的變更
- 「開啟終端機」：開啟使用指定 PHP 或 Node.js 版本的 PowerShell，也可選擇起始資料夾。只影響那個終端機，不變更 PATH 等環境變數；PHP 會讀那個版本自己的設定檔
- 「新增資料夾」也可加入 PHP 與 Node.js 的版本資料夾（例如 Laragon 的 `bin\php\php-8.3.30-Win32-vs16-x64`）
- 找不到 Visual C++ 可轉散發套件時，PHP 卡片會提示並提供 Microsoft 下載頁面的連結
- 「設為預設」：選擇新開的終端機使用的 PHP 與 Node.js 版本，取代 Laragon 的版本切換。第一次設定時把 KuraTako 的資料夾加到使用者 PATH，之後切換不再變更環境變數，已開啟的終端機也立即生效；不需要系統管理員權限，Laragon 等自訂資料夾的版本也可以。通知區域選單也能切換
- 版本中心顯示新開的終端機實際會用到哪個版本；系統 PATH 中的版本（例如 Node.js 官方安裝程式、Laragon 的「加入 PATH」）優先時，列出要自行移除的項目
- KuraTako 以外的 Scoop 作業改動 PATH 或 `PHP_INI_SCAN_DIR` 時，版本中心會提示並可一鍵「恢復」；由 KuraTako 執行的 Scoop 作業完成後自動恢復
- PHP 擴充：在版本中心勾選要啟用的 PHP 附帶擴充（`pdo_mysql`、`pgsql`、`mbstring` 等），寫在 KuraTako 自己的設定檔，不修改 php.ini。已在 php.ini 啟用的會略過，避免重複載入的警告
- 從官方網站下載 PHP 與 Node.js：版本中心的「從官方網站下載…」列出 windows.php.net 與 nodejs.org 的版本（PHP 可選 TS／NTS；Node.js 標示 LTS，可輸入版本篩選），確認與官方公布的 SHA-256 相符後放在 KuraTako 的資料夾。不需要 Scoop，也不變更環境變數；PHP 會一併啟用連線資料庫與 Composer 需要的擴充，並以 `php.ini-development` 建立 `php.ini`
- 以 HeidiSQL 或 DBeaver 開啟資料庫：MySQL、MariaDB、PostgreSQL 實例頁面的「以 HeidiSQL 開啟」會帶入主機、Port、帳號與密碼直接連線，選單可改用 DBeaver；自動找出已安裝的工具（含 Scoop 與 Laragon 內附的 HeidiSQL），找不到時可指定位置。按鈕預設上次使用的工具
- 版本中心的預設 PHP 與 Node.js 版本前面加上小皇冠 👑
- 版本中心提示缺少 Composer 與 Laravel 所需擴充（`openssl`、`mbstring`、`curl`、`fileinfo`、PDO 驅動）的 PHP 版本，可一鍵「啟用建議的擴充」；以 KuraTako 經 Scoop 安裝的 PHP 也會自動啟用
- 在版本中心移除 Scoop：「已安裝 Scoop」提示列的「移除 Scoop…」會移除 Scoop 與它安裝的所有套件（可勾選一併刪除 persist 資料），先結束從 Scoop 執行的程式、取消指向 Scoop 的預設版本，完成後清掉 Scoop 留在 PATH 的項目
- 在版本中心結束執行中的 PHP 與 Node.js：PHP 與 Node.js 卡片列出執行中的程式（例如 `php artisan serve`、`npm run dev`）與它們的 PID、Port，可個別或全部結束，不必開啟工作管理員
- 解除安裝時可勾選一併刪除 KuraTako 的資料目錄（資料庫實例、設定、日誌與下載的版本）、KuraTako 設定的環境變數，以及 Scoop（可再勾選刪除 persist 資料）。全部預設不勾。仍有程式從這些資料夾執行時（包括經由 KuraTako 預設版本執行的 `node.exe`／`php.exe`，例如 `php artisan serve`、`npm run dev`），會列出它們的 PID 與佔用的 Port，確認後自動結束再刪除；移除 Scoop 時先解除 Scoop 設為唯讀的連結，persist 資料照常保留，完成後清掉 Scoop 留在 PATH 的項目

### 變更
- 「開啟 CLI」與「開啟終端機」改由 Windows 的預設終端機應用程式開啟 Windows PowerShell，設定頁不再選擇終端機
- 下載的作業卡片顯示解壓縮進度與經過時間，看得出防毒軟體掃描新檔案時仍在進行

### 修正
- Redis 被外部結束或當掉時，KuraTako 要一分多鐘才顯示「異常結束」：現在幾秒內就會發現
- Scoop 安裝中途失敗（例如建立 shim 時找不到剛解壓縮的檔案）後，版本中心不再把該套件顯示為已安裝，也不會掃描到這個未完成的版本：現在以 Scoop 安裝完成時寫入的 `scoop-manifest.json`（舊版為 `manifest.json`）判斷，「安裝」按鈕會重新出現，再按一次 Scoop 就會先清除失敗的安裝再重新安裝
- 版本中心的安裝過程不再在最後出現一大段 `#< CLIXML` XML：Scoop 的進度訊息與錯誤會逐行即時顯示為一般文字
- 第一次以 Scoop 安裝 MariaDB 等套件時，常因防毒軟體還在掃描剛解壓縮的檔案而失敗（`Can't shim …`）：現在會自動等 10 秒重試，最多 2 次，Scoop 會先清除失敗的安裝；仍失敗時，摘要會顯示這一行並說明原因
- 在 Scoop 外完成或修復的安裝（以及 `scoop update` 換版），重新掃描時都會反映出來，不再沿用舊的掃描結果
- Scoop 作業完成時若正好在重新掃描，剛安裝的版本不會出現在版本中心：現在掃描結束後會再掃描一次
- 「開啟 CLI」與「開啟終端機」在 Windows Terminal 的預設設定檔設為「以系統管理員身分執行」時什麼都沒開啟
- 下載或安裝完成後，防毒軟體還在掃描新檔案時版本清單沒有更新，要重新啟動 KuraTako 才看得到：現在會自動再掃描幾次

## [0.1.0] - 2026-12-18

### 新增
- 建立 .NET 10 + WinUI 3 專案架構（`KuraTako.Core`、`KuraTako.App`、`KuraTako.Core.Tests`）
- 從 macOS 版移植核心模型：引擎中繼資料、語意化版本、實例與偏好設定、遠端 manifest（JSON 格式與 macOS 版相容）
- `%LOCALAPPDATA%\KuraTako` 資料目錄結構，manifest 版本識別碼依 Windows 路徑規則驗證（防止路徑穿越與保留裝置名稱）
- `SafeFormat`：設定檔、連線網址與 PowerShell 指令的跳脫處理
- 引擎驅動：七種引擎的 Windows 設定檔產生（一律綁定 `127.0.0.1`）、資料目錄初始化、啟動與優雅關閉（MySQL 具名事件／`mysqladmin`、`pg_ctl`、內建 RESP 與 MongoDB OP_MSG 用戶端）；MySQL、MariaDB、PostgreSQL、MongoDB、Redis、Memcached 已以實際執行檔驗證；MongoDB 單節點 Replica Set 等到成為 PRIMARY 才視為就緒
- 行程管理：Port 衝突偵測（顯示佔用的程式）、啟動健康檢查、日誌擷取（逐行辨識 UTF-8 與系統字碼頁，避免中文錯誤訊息變亂碼）與輪替、App 重開後接管仍在執行的資料庫
- 執行檔來源：掃描 Scoop（使用者與全域安裝，`current` 解析為實際版本目錄）與自訂資料夾；版本中心列出各引擎的 Scoop 安裝指令
- 介面：實例列表、實例詳細頁（連線資訊、測試連線、開啟 CLI、即時日誌）、新增實例對話框、版本中心、設定頁；結束 App 時先停止所有資料庫
- MongoDB 的 `mongosh` 會在 Scoop 與 `PATH` 中尋找；找不到時實例頁面顯示安裝方式
- 初始化或啟動失敗時顯示真正的錯誤行（例如 PostgreSQL 的 `FATAL:` 與 `HINT:`）
- 開發用環境變數 `KURATAKO_HOME`（隔離資料目錄）與 `crash.log`
- App 圖示：視窗標題列、工作列與 `KuraTako.exe` 本身都使用 KuraTako 圖示
- 在 App 內安裝 Scoop 與資料庫：啟動時若尚未安裝 Scoop 會詢問是否安裝（可在設定頁關閉）；版本中心可一鍵安裝 Scoop 與各引擎版本，顯示即時進度、可取消，失敗時自動展開安裝過程；需要的 bucket 與 Git 會自動補上，全程不需要系統管理員權限
- MongoDB 實例找不到 `mongosh` 時，可直接在實例頁面以 Scoop 安裝
- 歡迎頁依目前狀態引導下一步（安裝 Scoop → 安裝資料庫 → 建立實例）
- 自訂標題列，與 Mica 背景融為一體
- 發版腳本 `installer/Publish-Release.ps1`：在本機執行測試，建置 x64 與 ARM64 的安裝程式並附上 SHA-256 雜湊值，以本檔對應版本的段落建立 GitHub Release
- Windows 安裝程式（Inno Setup）：x64 與 ARM64 各一個，不需要系統管理員權限，安裝到 `%LOCALAPPDATA%\Programs\KuraTako`；精靈為繁體中文並跟隨系統深淺色。升級時會自動關閉執行中的 KuraTako（依設定停止資料庫）；解除安裝時若 App 仍在執行，會先請使用者結束，資料目錄一律保留
- 屬性測試（Property-Based Testing）：將歷史修復與隱含不變量轉換為 26 組自動縮減屬性測試（涵蓋路徑安全、設定檔與 PowerShell 跳脫、BSON／OP_MSG 與 RESP 模糊測試、UTF-8／ANSI 串流分塊、錯誤摘要與 UI／安裝程式靜態不變量）

### 變更
- 核心效能最佳化：`ScoopCli.SummarizeFailure` 改為逆向 Span 掃描（10k 行快約 570 倍）、`ProcessRunner.SummarizeErrorOutput` 改以 SIMD 終止字元掃描、`RespClient` 消除 `O(N²)` 掃描並改單遍編碼、`InstanceProcessManager` 改以核心事件等待行程結束與批次刷寫日誌並最佳化 `ReadTail`、`PortScanner.NextAvailablePort` 改為單次快照系統 TCP 監聽表、`BinaryScanner` 改用 `Utf8JsonReader` 串流解析 `manifest.json` 並並行掃描自訂資料夾、`PathSafety`／`SemanticVersion`／`SafeFormat` 消除多餘配置
- 介面與程式碼精簡：集中共用 XAML 樣式與介面建構輔助函式、清除未使用程式碼並將 50 個細碎檔案整併為 30 個高內聚領域檔案；以批次集合更新（`BatchObservableCollection`）與背景快取 Scoop 安裝狀態，消除版本中心與啟動時的重複重繪與 UI 執行緒磁碟掃描

### 修正
- `dotnet publish` 的輸出缺少 `KuraTako.pri` 與編譯後的 XAML，發佈版一啟動就崩潰（改為啟用 `EnableMsixTooling`，App 仍是免封裝）
- 開啟設定頁或實例頁時，控制項初始化觸發的事件不再寫入設定或重新掃描
- 介面：連線網址與 CLI 指令改為自動換行，Port 與使用者不再被截斷；狀態標籤改用深色文字（原本白字在綠底上對比不足）；關閉的提示列不再留下雙倍間距；新增實例表單與按鈕右緣對齊；中文說明文字改在句讀處換行
- 左側窗格收合時，底部的「全部啟動／全部停止」改為直排的圖示按鈕，不再把說明文字擠成直排或截斷按鈕；收合時實例圖示加上執行狀態點
- 連線網址與 CLI 指令在窗格展開、收合或視窗縮放後會重新換行（原本沿用舊的寬度而被截斷）
- 圖示按鈕（重新啟動、更多動作、複製、開啟資料夾、移除）與旁邊的文字按鈕、輸入框等高，同一列不再高低不齊
- 以輔助工具（螢幕閱讀器、UI 自動化）讀取日誌分頁時 App 卡死的問題：日誌行改為各自獨立的物件，不再以字串比對；版本中心的 Scoop 安裝日誌一併改為 `LogLine` 物件，並修正實例日誌關鍵字篩選清單未隨上限移除舊行的問題
- 協定與資料安全邊界：修正 BSON 解析整數溢位、巢狀越界讀取、日期超出範圍、字串缺少 NUL 結尾與無上限遞迴堆疊溢位，以及 OP_MSG 檔頭長度校驗；修正 RESP Bulk 字串長度溢位與結尾 CRLF 檢查
- 行程與檔案安全邊界：修正 `StartAsync` 取消時洩漏子行程與併發啟動競態、修正 `InstanceRepository.LoadInstances` 因非標準 GUID 資料夾別名重複載入實例、修正 `AnsiText.Strip` 依 ECMA-48 處理非英文字母終止碼、修正 `ScoopCli.SummarizeFailure` 受 PowerShell CLIXML 干擾、修正 MySQL／MariaDB 設定檔路徑雙引號跳脫與 Unicode 換行／控制字元過濾、修正 `BinaryScanner.ScanAsync` 路徑未正規化導致重複項目

[Unreleased]: https://github.com/Nero03026/KuraTako-Windows/compare/v1.3.0...HEAD
[1.3.0]: https://github.com/Nero03026/KuraTako-Windows/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/Nero03026/KuraTako-Windows/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/Nero03026/KuraTako-Windows/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/Nero03026/KuraTako-Windows/compare/v0.1.0...v1.0.0
[0.1.0]: https://github.com/Nero03026/KuraTako-Windows/releases/tag/v0.1.0
