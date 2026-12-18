<div align="center">
  <img src="src/KuraTako.App/Assets/AppIcon.png" alt="KuraTako App Icon" width="128" height="128" />
  <h1>KuraTako for Windows</h1>
  <p><strong>One dock, all DBs. · Eight arms, zero Docker.</strong></p>
  <p>Windows 原生、免 Docker、免系統管理員權限的多引擎本機資料庫管理工具</p>
</div>

---

> [!NOTE]
> 本專案為 [KuraTako（macOS 版）](https://github.com/Nero03026/KuraTako) 的 Windows 移植版本，目前處於**早期開發階段**：已能從 Scoop 或自訂資料夾的執行檔建立、啟動、停止資料庫實例；版本下載、系統匣圖示等功能尚未完成。Windows 版的設計決策請參閱 [SPEC.md](SPEC.md)。

## 技術棧

- **C# / .NET 10** + **WinUI 3**（Windows App SDK，unpackaged、隨附執行環境，使用者不需另外安裝）
- 支援 **Windows 10 2004（19041）以上**，`x64` 與 `ARM64`
- 執行檔來源：**Scoop**（使用者層級安裝，不需管理員權限；可在 App 內一鍵安裝 Scoop 與各資料庫版本）與自訂資料夾（解壓縮的官方 ZIP）；與 macOS 版共用格式的遠端 `manifest.json` 下載尚在規劃中

## 專案結構

```text
src/
├── KuraTako.Core/        # 平台無關邏輯：模型、引擎驅動、行程管理、執行檔掃描（macOS / Linux 也能編譯與測試）
└── KuraTako.App/         # WinUI 3 介面與 Windows 專用功能（Port 佔用查詢、終端機）；僅能在 Windows 上建置
tests/
└── KuraTako.Core.Tests/  # xUnit v3 測試
```

## 開發

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)。建置 App 需在 Windows 上安裝 Visual Studio 2026（含「WinUI 應用程式開發」工作負載）或僅使用 .NET SDK。

```powershell
dotnet test --project tests/KuraTako.Core.Tests          # 核心測試（任何作業系統）
dotnet build src/KuraTako.App -p:Platform=x64 -r win-x64  # 建置 App（Windows）
dotnet run --project src/KuraTako.App -p:Platform=x64 -r win-x64
```

開發時可設定環境變數 `KURATAKO_HOME` 指向另一個資料夾，App 的設定與所有實例都會放在那裡，不會影響 `%LOCALAPPDATA%\KuraTako`：

```powershell
$env:KURATAKO_HOME = "$env:TEMP\kuratako-dev"
dotnet run --project src/KuraTako.App -p:Platform=x64 -r win-x64
```

每次推送到 `main` 時，GitHub Actions 會在 Windows 上執行測試、建置 x64 與 ARM64，並提供可下載的 x64 建置成品（Actions → 該次執行 → Artifacts）。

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
