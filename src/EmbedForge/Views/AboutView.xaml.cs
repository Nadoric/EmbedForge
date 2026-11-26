using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;

namespace EmbedForge.Views;

public partial class AboutView : UserControl
{
    bool _sync;

    public AboutView()
    {
        InitializeComponent();
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"版本 {v?.ToString(3)}  ·  .NET {Environment.Version}  ·  C# / WPF";
        SettingsPath.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EmbedForge", "settings.json");
        SyncTheme();
    }

    public void SyncTheme()
    {
        _sync = true;
        DarkTheme.IsChecked = App.IsDark;
        LightTheme.IsChecked = !App.IsDark;
        _sync = false;
    }

    void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (_sync) return;
        App.ApplyTheme(sender == LightTheme ? "Light" : "Dark");
        MainWindow.Instance?.UpdateThemeIcon();
    }

    void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath.Text)!;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch { }
    }

    void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
        e.Handled = true;
    }
}
