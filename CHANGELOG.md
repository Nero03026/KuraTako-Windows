# 變更紀錄（Changelog）

本檔案記錄 **KuraTako for Windows** 的所有重要變更。
格式參考 [Keep a Changelog](https://keepachangelog.com/zh-TW/1.1.0/)，版本編號遵循 [語意化版本](https://semver.org/lang/zh-TW/)。

---

## [Unreleased]

### 新增
- 建立 .NET 10 + WinUI 3 專案架構（`KuraTako.Core`、`KuraTako.App`、`KuraTako.Core.Tests`）
- 從 macOS 版移植核心模型：引擎中繼資料、語意化版本、實例與偏好設定、遠端 manifest（JSON 格式與 macOS 版相容）
- `%LOCALAPPDATA%\KuraTako` 資料目錄結構，manifest 版本識別碼依 Windows 路徑規則驗證（防止路徑穿越與保留裝置名稱）
- `SafeFormat`：設定檔、連線網址與 PowerShell 指令的跳脫處理
- GitHub Actions Windows CI（測試與 x64、ARM64 建置）
- 引擎驅動：七種引擎的 Windows 設定檔產生（一律綁定 `127.0.0.1`）、資料目錄初始化、啟動與優雅關閉（MySQL 具名事件／`mysqladmin`、`pg_ctl`、內建 RESP 與 MongoDB OP_MSG 用戶端）；MySQL、MariaDB、PostgreSQL、MongoDB、Redis、Memcached 已以實際執行檔驗證；MongoDB 單節點 Replica Set 等到成為 PRIMARY 才視為就緒
- 行程管理：Port 衝突偵測（顯示佔用的程式）、啟動健康檢查、日誌擷取（逐行辨識 UTF-8 與系統字碼頁，避免中文錯誤訊息變亂碼）與輪替、App 重開後接管仍在執行的資料庫
- 執行檔來源：掃描 Scoop（使用者與全域安裝，`current` 解析為實際版本目錄）與自訂資料夾；版本中心列出各引擎的 Scoop 安裝指令
- 介面：實例列表、實例詳細頁（連線資訊、測試連線、開啟 CLI、即時日誌）、新增實例對話框、版本中心、設定頁；結束 App 時先停止所有資料庫
- MongoDB 的 `mongosh` 會在 Scoop 與 `PATH` 中尋找；找不到時實例頁面顯示安裝方式
- 初始化或啟動失敗時顯示真正的錯誤行（例如 PostgreSQL 的 `FATAL:` 與 `HINT:`）
- 開發用環境變數 `KURATAKO_HOME`（隔離資料目錄）與 `crash.log`
