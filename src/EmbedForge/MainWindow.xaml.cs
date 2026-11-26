using System.Windows;
using System.Windows.Controls;
using EmbedForge.Views;

namespace EmbedForge;

public partial class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    SerialView? _serial;
    StcView? _stc;
    Stm32View? _stm32;
    ToolsView? _tools;
    AboutView? _about;

    public MainWindow()
    {
        Instance = this;
        InitializeComponent();
        TitleBar.Hook(this);
        var s = App.Settings;
        if (s.WindowWidth > 600) Width = s.WindowWidth;
        if (s.WindowHeight > 400) Height = s.WindowHeight;
        if (s.Maximized) WindowState = WindowState.Maximized;
        UpdateThemeIcon();
        var navs = new[] { NavSerial, NavStc, NavStm32, NavTools, NavSettings };
        navs[Math.Clamp(s.LastPage, 0, navs.Length - 1)].IsChecked = true;
    }

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (Host == null) return;
        UserControl view;
        int page;
        if (sender == NavSerial) { view = _serial ??= new SerialView(); page = 0; }
        else if (sender == NavStc) { view = _stc ??= new StcView(); page = 1; }
        else if (sender == NavStm32) { view = _stm32 ??= new Stm32View(); page = 2; }
        else if (sender == NavTools) { view = _tools ??= new ToolsView(); page = 3; }
        else { view = _about ??= new AboutView(); page = 4; }
        Host.Content = view;
        App.Settings.LastPage = page;
    }

    void Theme_Click(object sender, RoutedEventArgs e)
    {
        App.ApplyTheme(App.IsDark ? "Light" : "Dark");
        UpdateThemeIcon();
        _about?.SyncTheme();
    }

    public void UpdateThemeIcon()
    {
        ThemeButton.Content = "主题";
        ThemeButton.ToolTip = App.IsDark ? "切换到浅色主题" : "切换到深色主题";
    }

    public enum Level { Ok, Busy, Warn, Error }

    public static void SetStatus(string text, Level level = Level.Ok)
    {
        var w = Instance;
        if (w == null) return;
        void Do()
        {
            w.StatusText.Text = text;
            w.StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, level switch
            {
                Level.Busy => "Msg.Note",
                Level.Warn => "Msg.Warning",
                Level.Error => "Msg.Error",
                _ => "Msg.Ok",
            });
        }
        if (w.Dispatcher.CheckAccess()) Do(); else w.Dispatcher.BeginInvoke(Do);
    }

    public static void SetRightStatus(string text)
    {
        if (Instance == null) return;
        Instance.Dispatcher.BeginInvoke(() => Instance.RightStatus.Text = text);
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if ((_stc?.IsBusy ?? false) || (_stm32?.IsBusy ?? false))
        {
            if (MessageBox.Show(this, "正在烧录，确定要退出吗？中途退出可能导致芯片程序不完整。", App.AppName,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }
        _serial?.Shutdown();
        _stc?.Shutdown();
        _stm32?.Shutdown();
        var s = App.Settings;
        s.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) { s.WindowWidth = Width; s.WindowHeight = Height; }
        s.Save();
    }
}
