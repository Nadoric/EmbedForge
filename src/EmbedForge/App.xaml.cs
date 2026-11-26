using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using EmbedForge.Core.Serial;
using EmbedForge.Models;

namespace EmbedForge;

public partial class App : Application
{
    public const string AppName = "芯铸 嵌入式工具箱";
    public static AppSettings Settings { get; private set; } = new();

    void App_Startup(object sender, StartupEventArgs e)
    {
        TextEncodings.EnsureRegistered();
        Settings = AppSettings.Load();
        DispatcherUnhandledException += (_, ex) =>
        {
            MessageBox.Show("发生未处理的错误：\n" + ex.Exception.Message, AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        ApplyTheme(Settings.Theme);
        var w = new MainWindow();
        MainWindow = w;
        w.Show();
    }

    void App_Exit(object sender, ExitEventArgs e) => Settings.Save();

    public static bool IsDark => Settings.Theme != "Light";

    /// <summary>切换深色/浅色配色。</summary>
    public static void ApplyTheme(string theme)
    {
        Settings.Theme = theme == "Light" ? "Light" : "Dark";
        var dicts = Current.Resources.MergedDictionaries;
        var src = new Uri($"pack://application:,,,/EmbedForge;component/Themes/{Settings.Theme}.xaml");
        dicts[0] = new ResourceDictionary { Source = src };
        foreach (Window w in Current.Windows) TitleBar.Apply(w, IsDark);
    }
}

/// <summary>Windows 10/11 深色标题栏。</summary>
public static class TitleBar
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Apply(Window w, bool dark)
    {
        try
        {
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            int v = dark ? 1 : 0;
            if (DwmSetWindowAttribute(h, 20, ref v, sizeof(int)) != 0)
                DwmSetWindowAttribute(h, 19, ref v, sizeof(int));
        }
        catch { }
    }

    public static void Hook(Window w) => w.SourceInitialized += (_, _) => Apply(w, App.IsDark);
}
