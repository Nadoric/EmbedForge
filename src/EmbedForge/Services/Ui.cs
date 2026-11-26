using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace EmbedForge.Services;

/// <summary>下拉框条目：显示文字 + 值。</summary>
public sealed record Choice<T>(string Text, T Value)
{
    public override string ToString() => Text;
}

public static class Ui
{
    /// <summary>后台枚举串口并填充下拉框，保留之前的选择。</summary>
    public static async Task FillPortsAsync(ComboBox box, string preferred)
    {
        var current = (box.SelectedItem as PortInfo)?.Name ?? preferred;
        List<PortInfo> ports;
        try { ports = await Task.Run(PortHelper.List); }
        catch { ports = new(); }
        box.ItemsSource = ports;
        var sel = ports.FirstOrDefault(p => p.Name.Equals(current, StringComparison.OrdinalIgnoreCase)) ?? ports.FirstOrDefault();
        box.SelectedItem = sel;
    }

    public static string? SelectedPort(ComboBox box) => (box.SelectedItem as PortInfo)?.Name;

    public static void Fill<T>(ComboBox box, IEnumerable<Choice<T>> items, T selected)
    {
        var list = items.ToList();
        box.ItemsSource = list;
        box.SelectedItem = list.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, selected)) ?? list.FirstOrDefault();
    }

    public static T Value<T>(ComboBox box, T fallback) => box.SelectedItem is Choice<T> c ? c.Value : fallback;

    /// <summary>解析整数，支持 0x 前缀、h 后缀与下划线分隔。</summary>
    public static bool TryParseInt(string? s, out long v)
    {
        v = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim().Replace("_", "").Replace(" ", "");
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
        if (s.EndsWith("h", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(s[..^1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
        if (s.EndsWith("k", StringComparison.OrdinalIgnoreCase) && long.TryParse(s[..^1], out v)) { v *= 1024; return true; }
        return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
    }

    public static int ParseIntOr(string? s, int fallback, int min = int.MinValue, int max = int.MaxValue)
        => TryParseInt(s, out var v) ? (int)Math.Clamp(v, min, max) : fallback;

    public static void Error(string msg) =>
        MessageBox.Show(Application.Current.MainWindow, msg, App.AppName, MessageBoxButton.OK, MessageBoxImage.Error);

    public static void Info(string msg) =>
        MessageBox.Show(Application.Current.MainWindow, msg, App.AppName, MessageBoxButton.OK, MessageBoxImage.Information);

    public static bool Confirm(string msg) =>
        MessageBox.Show(Application.Current.MainWindow, msg, App.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public static string FormatSize(long n) => n switch
    {
        < 1024 => $"{n} B",
        < 1024 * 1024 => $"{n / 1024.0:0.##} KB",
        _ => $"{n / 1048576.0:0.##} MB",
    };
}
