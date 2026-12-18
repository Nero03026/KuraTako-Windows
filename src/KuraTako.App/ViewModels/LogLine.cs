namespace KuraTako.App.ViewModels;

/// <summary>
/// One log line, as an object rather than a bare string. The log ListView maps rows back to items by value:
/// with string items, identical lines (servers repeat many) are indistinguishable, and walking the list for
/// UI Automation (screen readers) spun the UI thread forever. Each line now has its own identity.
/// </summary>
public sealed class LogLine(string text)
{
    public string Text { get; } = text;

    public override string ToString() => Text;
}
