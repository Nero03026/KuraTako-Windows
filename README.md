<div align="center">
  <img src="src/KuraTako.App/Assets/AppIcon.png" alt="KuraTako App Icon" width="128" height="128" />
  <h1>KuraTako for Windows</h1>
  <p><strong>One dock, all DBs. · Eight arms, zero Docker.</strong></p>
  <p>Windows 原生、免 Docker、免系統管理員權限的多引擎本機資料庫管理工具</p>
</div>

---

> [!NOTE]
> 本專案為 [KuraTako（macOS 版）](https://github.com/Nero03026/KuraTako) 的 Windows 移植版本，目前處於**早期開發階段**：已能從 Scoop 或自訂資料夾的執行檔建立、啟動、停止資料庫實例，並可常駐在通知區域；KuraTako 自己下載資料庫版本的功能尚未完成。Windows 版的設計決策請參閱 [SPEC.md](SPEC.md)。

## 安裝

從 [Releases](https://github.com/Nero03026/KuraTako-Windows/releases/latest) 下載最新版本：

- `KuraTako-<版本>-win-x64-setup.exe`：一般 Intel／AMD 電腦
- `KuraTako-<版本>-win-arm64-setup.exe`：ARM 電腦（例如 Snapdragon）

安裝不需要系統管理員權限，程式會裝到 `%LOCALAPPDATA%\Programs\KuraTako` 並建立開始功能表捷徑，可在「設定 → 應用程式」解除安裝。解除安裝時可勾選是否一併刪除資料庫實例與設定（`%LOCALAPPDATA%\KuraTako`）、KuraTako 設定的環境變數與 Scoop，預設都保留。

關閉視窗時 KuraTako 會縮到工作列右下角的通知區域，資料庫繼續執行（Windows 11 可能放在「^」裡，可拖到工作列上）；要停止所有資料庫並結束，請按「關店」。安裝程式尚未簽章，SmartScreen 若顯示「Windows 已保護您的電腦」，請按「其他資訊」→「仍要執行」。

## 技術棧

- **C# / .NET 10** + **WinUI 3**（Windows App SDK，unpackaged、隨附執行環境，使用者不需另外安裝）
- 支援 **Windows 10 2004（19041）以上**，`x64` 與 `ARM64`
- 執行檔來源：**Scoop**（使用者層級安裝，不需管理員權限；可在 App 內一鍵安裝 Scoop 與各資料庫版本）與自訂資料夾（解壓縮的官方 ZIP）；與 macOS 版共用格式的遠端 `manifest.json` 下載尚在規劃中

## 專案結構

```text
src/
├── KuraTako.Core/        # 平台無關邏輯：模型、引擎驅動、行程管理、執行檔掃描（macOS / Linux 也能編譯與測試）
├── KuraTako.RuntimeShim/    # 依專案切換 PHP 與 Node.js 版本的小程式（Native AOT）
└── KuraTako.App/         # WinUI 3 介面與 Windows 專用功能（Port 佔用查詢、終端機）；僅能在 Windows 上建置
tests/
└── KuraTako.Core.Tests/  # xUnit v3 測試
installer/                # Inno Setup 安裝程式（KuraTako.iss）與發版腳本
```

## 開發

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)。建置 App 需在 Windows 上安裝 Visual Studio 2026（含「WinUI 應用程式開發」與「使用 C++ 的桌面開發」工作負載）；後者用來建置 `KuraTako.RuntimeShim`，只用 .NET SDK 時也需要。

```powershell
dotnet test --project tests/KuraTako.Core.Tests          # 核心測試（任何作業系統）
dotnet build src/KuraTako.App -p:Platform=x64 -r win-x64  # 建置 App（Windows）
dotnet run --project src/KuraTako.App -p:Platform=x64 -r win-x64
dotnet build installer -c Release -p:Platform=x64          # 建置安裝程式（Windows），輸出到 artifacts\installer\
```

開發時可設定環境變數 `KURATAKO_HOME` 指向另一個資料夾，App 的設定與所有實例都會放在那裡，不會影響 `%LOCALAPPDATA%\KuraTako`：

```powershell
$env:KURATAKO_HOME = "$env:TEMP\kuratako-dev"
dotnet run --project src/KuraTako.App -p:Platform=x64 -r win-x64
```

本專案不使用 GitHub Actions，合併前請在 Windows 上執行測試並建置 App。

發佈新版本時，先更新 `Directory.Build.props` 的 `<Version>`，並把 CHANGELOG 的 `[Unreleased]` 移到新版本的段落，合併到 `main` 後在 Windows 上執行：

```powershell
powershell -ExecutionPolicy Bypass -File installer/Publish-Release.ps1 -DryRun   # 只建置安裝程式，輸出到 artifacts\release\，不發佈
powershell -ExecutionPolicy Bypass -File installer/Publish-Release.ps1           # 建置並建立 GitHub Release（需要已登入 gh）
```

## 本機資料存放結構

```text
%LOCALAPPDATA%\KuraTako\
├── bin\<engine>\<version>\   # 透過版本中心下載的執行檔
├── cache\manifest.json
├── instances\<GUID>\         # meta.json、data\、config\、logs\service.log、run.pid
├── settings.json
└── crash.log                 # 未處理的例外（回報問題時附上）
```

## 授權條款

本專案採用 [MIT License](LICENSE) 授權釋出。
