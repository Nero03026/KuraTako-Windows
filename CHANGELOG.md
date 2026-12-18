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
- WinUI 3 主視窗骨架（引擎列表、Mica 背景）與 GitHub Actions Windows CI
