namespace KuraTako.Core.Engines;

public enum EngineErrorKind
{
    BinaryNotFound,
    InitializationFailed,
    ConfigurationFailed,
    InvalidPort,
    PortConflict,
    StartupTimeout,
    ProcessExited,
}

/// <summary>Errors from engine lifecycle operations. <see cref="Exception.Message"/> is user-facing text.</summary>
public sealed class EngineException(EngineErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public EngineErrorKind Kind { get; } = kind;

    public static EngineException BinaryNotFound(string path) =>
        new(EngineErrorKind.BinaryNotFound, $"找不到資料庫執行檔：{path}");

    public static EngineException InitializationFailed(string detail) =>
        new(EngineErrorKind.InitializationFailed, $"初始化資料目錄失敗：{detail}");

    public static EngineException ConfigurationFailed(string detail, Exception? inner = null) =>
        new(EngineErrorKind.ConfigurationFailed, $"產生設定檔失敗：{detail}", inner);

    public static EngineException InvalidPort(int port) =>
        new(EngineErrorKind.InvalidPort, $"無效的 Port（{port}），必須介於 1025 ~ 65535 之間。");

    public static EngineException PortConflict(int port, string? owner) =>
        new(EngineErrorKind.PortConflict, owner is null
            ? $"Port {port} 已被其他程式佔用，請更換 Port。"
            : $"Port {port} 已被佔用（{owner}），請更換 Port 或停止佔用程式。");

    public static EngineException StartupTimeout(string instanceName) =>
        new(EngineErrorKind.StartupTimeout, $"{instanceName} 啟動逾時，請查看實例日誌以了解原因。");

    public static EngineException ProcessExited(string instanceName, int exitCode) =>
        new(EngineErrorKind.ProcessExited, $"{instanceName} 啟動後立即結束（exit code {exitCode}），請查看實例日誌以了解原因。");
}
