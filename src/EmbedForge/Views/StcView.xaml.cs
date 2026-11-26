using System.IO;
using System.Windows;
using System.Windows.Controls;
using EmbedForge.Core.Hex;
using EmbedForge.Core.Stc;
using EmbedForge.Core.Transport;
using EmbedForge.Models;
using EmbedForge.Services;
using Microsoft.Win32;

namespace EmbedForge.Views;

public partial class StcView : UserControl
{
    readonly StcPrefs _p = App.Settings.Stc;
    readonly LogSink _log;
    CancellationTokenSource? _cts;
    FirmwareLoader.Firmware? _fw;

    public bool IsBusy => _cts != null;

    public StcView()
    {
        InitializeComponent();
        _log = new LogSink(LogBox);

        HandshakeBox.ItemsSource = new[] { 1200, 2400, 4800, 9600 };
        HandshakeBox.Text = _p.HandshakeBaud.ToString();
        TransferBox.ItemsSource = new[] { 9600, 19200, 38400, 57600, 115200, 230400, 460800 };
        TransferBox.Text = _p.TransferBaud.ToString();
        var fams = Enum.GetValues<StcFamily>().Where(f => f != StcFamily.Stc15A)
            .Select(f => new Choice<StcFamily>(StcModelDb.FamilyName(f), f));
        Ui.Fill(FamilyBox, fams, Enum.TryParse<StcFamily>(_p.Family, out var fam) ? fam : StcFamily.Auto);
        TrimBox.ItemsSource = new[] { "", "6", "11.0592", "12", "16", "20", "22.1184", "24", "27", "30", "33.1776", "35", "40" };
        TrimBox.Text = _p.TrimMHz;
        Ui.Fill(ResetPinBox, new[]
        {
            new Choice<StcProbe.ResetPin>("DTR（置位=断电）", StcProbe.ResetPin.Dtr),
            new Choice<StcProbe.ResetPin>("RTS（置位=断电）", StcProbe.ResetPin.Rts),
            new Choice<StcProbe.ResetPin>("DTR 反相", StcProbe.ResetPin.DtrInverted),
            new Choice<StcProbe.ResetPin>("RTS 反相", StcProbe.ResetPin.RtsInverted),
        }, Enum.TryParse<StcProbe.ResetPin>(_p.ResetPin, out var rp) ? rp : StcProbe.ResetPin.Dtr);
        AutoResetBox.IsChecked = _p.AutoReset;
        DumpBox.IsChecked = _p.DumpPackets;
        UpdateResetPanel();
        _log.Write($"STC 型号数据库：{StcModelDb.Count} 个型号（来自 stcgal）");

        if (!string.IsNullOrEmpty(_p.LastFile) && File.Exists(_p.LastFile)) LoadFile(_p.LastFile, quiet: true);
        _ = Ui.FillPortsAsync(PortBox, _p.Port);
    }

    async void RefreshPorts_Click(object sender, RoutedEventArgs e) => await Ui.FillPortsAsync(PortBox, _p.Port);

    void AutoReset_Click(object sender, RoutedEventArgs e) => UpdateResetPanel();
    void UpdateResetPanel() => ResetPinPanel.IsEnabled = AutoResetBox.IsChecked == true;

    // ───── 文件 ─────

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择程序文件", Filter = "程序文件 (*.hex;*.ihx;*.bin)|*.hex;*.ihx;*.bin|所有文件 (*.*)|*.*" };
        if (!string.IsNullOrEmpty(_p.LastFile)) dlg.InitialDirectory = Path.GetDirectoryName(_p.LastFile);
        if (dlg.ShowDialog() == true) LoadFile(dlg.FileName);
    }

    void File_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void File_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) LoadFile(files[0]);
    }

    void FileBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var path = FileBox.Text.Trim().Trim('"');
        if (path.Length > 0 && path != _fw?.Path && File.Exists(path)) LoadFile(path);
    }

    bool LoadFile(string path, bool quiet = false)
    {
        try
        {
            var fw = FirmwareLoader.Load(path, 0, 0);
            if (fw.Binary.Length > 256 * 1024) throw new InvalidDataException($"文件转换后有 {fw.Binary.Length} 字节，超过 STC 单片机的容量，请确认这是 51 单片机程序");
            _fw = fw;
            FileBox.Text = path;
            FileInfo.Text = fw.Summary + $"\n写入镜像：{fw.Binary.Length} 字节（{fw.Binary.Length / 1024.0:0.0} KB），修改时间 {File.GetLastWriteTime(path):yyyy-MM-dd HH:mm:ss}";
            _p.LastFile = path;
            return true;
        }
        catch (Exception ex)
        {
            _fw = null;
            FileInfo.Text = "文件无法读取：" + ex.Message;
            if (!quiet) Ui.Error("无法读取程序文件：\n" + ex.Message);
            return false;
        }
    }

    // ───── 操作 ─────

    enum Job { Program, Erase, Info }

    void Program_Click(object sender, RoutedEventArgs e)
    {
        // 重新加载文件，确保烧录的是最新编译结果
        if (string.IsNullOrWhiteSpace(FileBox.Text)) { Ui.Error("请先选择要下载的 .hex 或 .bin 文件。"); return; }
        if (!LoadFile(FileBox.Text.Trim().Trim('"'))) return;
        _ = Run(Job.Program);
    }

    void Erase_Click(object sender, RoutedEventArgs e)
    {
        if (!Ui.Confirm("确定要擦除芯片的全部程序区吗？")) return;
        _ = Run(Job.Erase);
    }

    void Info_Click(object sender, RoutedEventArgs e) => _ = Run(Job.Info);

    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _log.Write("正在停止…");
    }

    StcSettings? CollectSettings()
    {
        if (!int.TryParse(HandshakeBox.Text.Trim(), out var hb) || hb < 300) { Ui.Error("握手波特率无效。"); return null; }
        if (!int.TryParse(TransferBox.Text.Trim(), out var tb) || tb < 300) { Ui.Error("下载波特率无效。"); return null; }
        double trim = 0;
        var t = TrimBox.Text.Trim();
        if (t.Length > 0 && (!double.TryParse(t, out trim) || trim < 1 || trim > 50)) { Ui.Error("IRC 频率请输入 1~50 之间的 MHz 数值，或留空。"); return null; }
        _p.HandshakeBaud = hb; _p.TransferBaud = tb; _p.TrimMHz = t;
        _p.Family = Ui.Value(FamilyBox, StcFamily.Auto).ToString();
        _p.AutoReset = AutoResetBox.IsChecked == true;
        _p.ResetPin = Ui.Value(ResetPinBox, StcProbe.ResetPin.Dtr).ToString();
        _p.DumpPackets = DumpBox.IsChecked == true;
        return new StcSettings
        {
            HandshakeBaud = hb,
            TransferBaud = tb,
            Family = Ui.Value(FamilyBox, StcFamily.Auto),
            TrimKHz = trim * 1000,
            AutoReset = _p.AutoReset,
            ResetPin = Ui.Value(ResetPinBox, StcProbe.ResetPin.Dtr),
            ConnectTimeoutSeconds = 60,
            DumpPackets = _p.DumpPackets,
        };
    }

    async Task Run(Job job)
    {
        if (_cts != null) return;
        var port = Ui.SelectedPort(PortBox);
        if (port == null) { Ui.Error("没有可用的串口。"); return; }
        var s = CollectSettings();
        if (s == null) return;
        _p.Port = port;
        var code = _fw?.Binary;
        bool repeat = job == Job.Program && RepeatBox.IsChecked == true;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true);
        int count = 0;
        try
        {
            do
            {
                _log.Separator(job switch { Job.Program => "下载", Job.Erase => "擦除", _ => "读取信息" } + (repeat ? $" 第 {count + 1} 片" : ""));
                SetStage("等待单片机上电…请给单片机断电后重新上电", 0, 0);
                MainWindow.SetStatus("STC：等待单片机冷启动…", MainWindow.Level.Busy);
                var cb = new StcCallbacks
                {
                    Log = _log.Write,
                    Progress = (done, total) => SetStage("写入中", done, total),
                    Cancel = ct,
                    DumpPackets = s.DumpPackets,
                };
                var ok = await Task.Run(() =>
                {
                    using ISerialLink link = new SerialLink(port, s.HandshakeBaud);
                    var prog = new StcProgrammer(link, s, cb);
                    var info = prog.Connect();
                    Dispatcher.Invoke(() => ShowInfo(info));
                    switch (job)
                    {
                        case Job.Program:
                            SetStage("擦除中", 0, 0);
                            prog.Program(code!);
                            break;
                        case Job.Erase:
                            SetStage("擦除中", 0, 0);
                            prog.Erase();
                            break;
                        default:
                            prog.SafeDisconnect();
                            break;
                    }
                    return true;
                }, ct);
                count++;
                SetStage(job switch { Job.Program => "下载成功", Job.Erase => "擦除完成", _ => "读取完成" }, 1, 1);
                _log.Write(job == Job.Program ? $"✔ 下载成功（{code!.Length} 字节）" : "✔ 完成");
                MainWindow.SetStatus(job == Job.Program ? $"STC：下载成功{(repeat ? $"（已完成 {count} 片）" : "")}" : "STC：完成");
                if (repeat)
                {
                    _log.Write("循环下载：请断开当前芯片并接入下一块，然后上电…");
                    await Task.Delay(1500, ct);
                }
            } while (repeat && !ct.IsCancellationRequested);
        }
        catch (OperationCanceledException)
        {
            _log.Write("已停止");
            SetStage("已停止", 0, 0);
            MainWindow.SetStatus("STC：已停止", MainWindow.Level.Warn);
        }
        catch (UnauthorizedAccessException)
        {
            Fail($"无法打开 {port}：串口被占用。请先在“串口调试”页面关闭该串口，或关闭其它占用它的软件。");
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            _log.Flush();
        }
    }

    void Fail(string msg)
    {
        _log.Write("✘ 失败：" + msg);
        SetStage("失败", 0, 0);
        MainWindow.SetStatus("STC：" + msg, MainWindow.Level.Error);
    }

    void ShowInfo(StcChipInfo info)
    {
        ChipInfoList.ItemsSource = info.Lines().Select(l => new { l.Key, l.Value }).ToList();
        ChipEmpty.Visibility = Visibility.Collapsed;
    }

    void SetStage(string text, long done, long total)
    {
        void Do()
        {
            StageText.Text = text;
            if (total > 0)
            {
                Progress.IsIndeterminate = false;
                Progress.Value = done * 100.0 / total;
                ProgressText.Text = total > 1 ? $"{done:N0} / {total:N0} 字节  {done * 100.0 / total:0}%" : "";
            }
            else
            {
                Progress.IsIndeterminate = IsBusy;
                Progress.Value = 0;
                ProgressText.Text = "";
            }
        }
        if (Dispatcher.CheckAccess()) Do(); else Dispatcher.BeginInvoke(Do);
    }

    void SetBusy(bool busy)
    {
        ProgramButton.IsEnabled = InfoButton.IsEnabled = EraseButton.IsEnabled = !busy;
        CancelButton.IsEnabled = busy;
        PortBox.IsEnabled = !busy;
        if (!busy) Progress.IsIndeterminate = false;
    }

    void CopyLog_Click(object sender, RoutedEventArgs e) { try { Clipboard.SetText(LogBox.Text); } catch { } }
    void ClearLog_Click(object sender, RoutedEventArgs e) => _log.Clear();

    public void Shutdown() => _cts?.Cancel();
}
