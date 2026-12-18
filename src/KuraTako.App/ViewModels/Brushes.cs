using System.Globalization;
using KuraTako.Core.Models;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace KuraTako.App.ViewModels;

/// <summary>Shared brushes. Must be used on the UI thread.</summary>
public static class AppBrushes
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = [];

    public static SolidColorBrush FromHex(string hex)
    {
        if (Cache.TryGetValue(hex, out var brush)) return brush;
        var value = uint.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        brush = new SolidColorBrush(Color.FromArgb(0xFF, (byte)(value >> 16), (byte)(value >> 8), (byte)value));
        Cache[hex] = brush;
        return brush;
    }

    public static SolidColorBrush Accent(DatabaseEngineType engine) => FromHex(engine.Metadata().AccentColorHex);

    public static SolidColorBrush Status(InstanceStatus status) => status switch
    {
        InstanceStatus.Running => FromHex("#34C759"),
        InstanceStatus.Starting or InstanceStatus.Stopping => FromHex("#FF9F0A"),
        InstanceStatus.Error => FromHex("#FF3B30"),
        _ => FromHex("#8E8E93"),
    };

    public static SolidColorBrush Transparent { get; } = new(Colors.Transparent);
}
