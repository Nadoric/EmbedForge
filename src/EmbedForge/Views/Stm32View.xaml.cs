using System.IO;
using System.Windows;
using System.Windows.Controls;
using EmbedForge.Core.External;
using EmbedForge.Core.Hex;
using EmbedForge.Core.Stm32;
using EmbedForge.Core.Transport;
using EmbedForge.Models;
using EmbedForge.Services;
using Microsoft.Win32;

namespace EmbedForge.Views;

public partial class Stm32View : UserControl
{
    readonly Stm32Prefs _p = App.Settings.Stm32;
    readonly LogSink _log;
    CancellationTokenSource? _cts;
    FirmwareLoader.Firmware? _fw;
    bool _loading = true;

    public bool IsBusy => _cts != null;
    bool SwdMode => ModeSwd.IsChecked == true;

    public Stm32View()
    {
        InitializeComponent();
        _log = new LogSink(LogBox);

        BaudBox.ItemsSource = new[] { 9600, 19200, 38400, 57600, 115200, 230400, 460800 };
        BaudBox.Text = _p.Baud.ToString();
        Ui.Fill(EraseBox, new[]
        {
            new Choice<Stm32EraseMode>("按页擦除（仅擦除程序占用的页）", Stm32EraseMode.Pages),
            new Choice<Stm32EraseMode>("全片擦除", Stm32EraseMode.Mass),
            new Choice<Stm32EraseMode>("不擦除", Stm32EraseMode.None),
        }, Enum.TryParse<Stm32EraseMode>(_p.EraseMode, out var em) ? em : Stm32EraseMode.Pages);
        var pins = new[]
        {
            new Choice<Stm32AutoBoot.Pin>("DTR", Stm32AutoBoot.Pin.Dtr),
            new Choice<Stm32AutoBoot.Pin>("RTS", Stm32AutoBoot.Pin.Rts),
            new Choice<Stm32AutoBoot.Pin>("不使用", Stm32AutoBoot.Pin.None),
        };
        Ui.Fill(ResetPinBox, pins, Enum.TryParse<Stm32AutoBoot.Pin>(_p.ResetPin, out var r) ? r : Stm32AutoBoot.Pin.Dtr);
        Ui.Fill(Boot0PinBox, pins, Enum.TryParse<Stm32AutoBoot.Pin>(_p.Boot0Pin, out var b) ? b : Stm32AutoBoot.Pin.Rts);
        ResetPolBox.IsChecked = _p.ResetAsserted;
        Boot0PolBox.IsChecked = _p.Boot0Asserted;
        AutoBootBox.IsChecked = _p.AutoBoot;
        VerifyBox.IsChecked = _p.Verify;
        RunBox.IsChecked = _p.RunAfter;
        AddressBox.Text = _p.Address;
        ReadAddrBox.Text = _p.ReadAddress;
        ReadLenBox.Text = _p.ReadLength;
        Ui.Fill(OcdTargetBox, SwdTools.OpenOcdTargets.Select(t => new Choice<string>(t, t)), _p.OcdTarget);
        UpdateAutoBoot();
        if (!string.IsNullOrEmpty(_p.LastFile) && File.Exists(_p.LastFile)) LoadFile(_p.LastFile, quiet: true);
        _ = Ui.FillPortsAsync(PortBox, _p.Port);
        _loading = false;
    }

    // ───── 模式 / 设置 ─────

    void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (SerialCard == null) return;
        bool swd = SwdMode;
        SerialCard.Visibility = swd ? Visibility.Collapsed : Visibility.Visible;
        SwdCard.Visibility = swd ? Visibility.Visible : Visibility.Collapsed;
        ReadCard.Visibility = swd ? Visibility.Collapsed : Visibility.Visible;
        GoButton.IsEnabled = UnprotectButton.IsEnabled = WriteUnprotectButton.IsEnabled = !swd && !IsBusy;
        ConnectButton.ToolTip = swd ? "通过 ST-Link 读取目标信息" : null;
        if (swd && ToolBox.ItemsSource == null) DetectTools();
    }

    async void RefreshPorts_Click(object sender, RoutedEventArgs e) => await Ui.FillPortsAsync(PortBox, _p.Port);

    void AutoBoot_Click(object sender, RoutedEventArgs e) => UpdateAutoBoot();
    void UpdateAutoBoot() => AutoBootPanel.IsEnabled = AutoBootBox.IsChecked == true;

    void DetectTools_Click(object sender, RoutedEventArgs e) => DetectTools();

    void DetectTools()
    {
        var extra = new List<string>();
        if (!string.IsNullOrEmpty(_p.SwdToolPath)) extra.Add(Path.GetDirectoryName(_p.SwdToolPath) ?? "");
        var tools = SwdTools.Detect(extra);
        if (!string.IsNullOrEmpty(_p.SwdToolPath) && File.Exists(_p.SwdToolPath) && !tools.Any(t => t.Path.Equals(_p.SwdToolPath, StringComparison.OrdinalIgnoreCase)))
            tools.Insert(0, SwdTools.FromPath(_p.SwdToolPath));
        var items = tools.Select(t => new Choice<SwdTool>($"{t.DisplayName}  ·  {t.Path}", t)).ToList();
        ToolBox.ItemsSource = items;
        ToolBox.SelectedItem = items.FirstOrDefault(i => i.Value.Path.Equals(_p.SwdToolPath, StringComparison.OrdinalIgnoreCase)) ?? items.FirstOrDefault();
        if (items.Count == 0)
        {
            SwdHint.Text = SwdTools.InstallHint;
            _log.Write("未检测到 ST-Link 烧录工具");
        }
        else
        {
            SwdHint.Text = $"检测到 {items.Count} 个工具。";
            _log.Write("检测到：" + string.Join("，", tools.Select(t => t.DisplayName)));
        }
        UpdateOcdTarget();
    }

    void BrowseTool_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择 ST-Link 烧录工具", Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog() != true) return;
        _p.SwdToolPath = dlg.FileName;
        DetectTools();
    }

    void Tool_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (ToolBox.SelectedItem is Choice<SwdTool> c) _p.SwdToolPath = c.Value.Path;
        UpdateOcdTarget();
    }

    void UpdateOcdTarget() => OcdTargetBox.IsEnabled = (ToolBox.SelectedItem as Choice<SwdTool>)?.Value.Kind == SwdToolKind.OpenOcd;

    void Address_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_fw is { IsHex: false } && !string.IsNullOrWhiteSpace(FileBox.Text)) LoadFile(FileBox.Text.Trim().Trim('"'), quiet: true);
    }

    // ───── 文件 ─────

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择固件", Filter = "固件 (*.hex;*.bin)|*.hex;*.bin;*.ihx|所有文件 (*.*)|*.*" };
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

    uint BinAddress()
    {
        if (!Ui.TryParseInt(AddressBox.Text, out var a) || a < 0 || a > uint.MaxValue) throw new FormatException("bin 起始地址格式错误，例如 0x08000000");
        return (uint)a;
    }

    bool LoadFile(string path, bool quiet = false)
    {
        try
        {
            var fw = FirmwareLoader.Load(path, BinAddress(), null);
            if (fw.Binary.Length > 16 * 1024 * 1024) throw new InvalidDataException("固件超过 16MB，地址范围可能不连续（例如包含 Option Bytes），请检查 hex 文件");
            _fw = fw;
            FileBox.Text = path;
            FileInfo.Text = fw.Summary + $"\n写入镜像：0x{fw.BaseAddress:X8} 起 {fw.Binary.Length:N0} 字节（{Ui.FormatSize(fw.Binary.Length)}），修改时间 {File.GetLastWriteTime(path):yyyy-MM-dd HH:mm:ss}";
            _p.LastFile = path;
            return true;
        }
        catch (Exception ex)
        {
            _fw = null;
            FileInfo.Text = "文件无法读取：" + ex.Message;
            if (!quiet) Ui.Error("无法读取固件：\n" + ex.Message);
            return false;
        }
    }

    // ───── 串口 ISP 会话 ─────

    sealed record SerialOptions(string Port, int Baud, bool AutoBoot, Stm32AutoBoot Boot, bool RunAfter);

    SerialOptions? CollectSerial()
    {
        var port = Ui.SelectedPort(PortBox);
        if (port == null) { Ui.Error("没有可用的串口。"); return null; }
        if (!int.TryParse(BaudBox.Text.Trim(), out var baud) || baud < 1200) { Ui.Error("波特率无效。"); return null; }
        _p.Port = port; _p.Baud = baud;
        _p.AutoBoot = AutoBootBox.IsChecked == true;
        _p.ResetPin = Ui.Value(ResetPinBox, Stm32AutoBoot.Pin.Dtr).ToString();
        _p.Boot0Pin = Ui.Value(Boot0PinBox, Stm32AutoBoot.Pin.Rts).ToString();
        _p.ResetAsserted = ResetPolBox.IsChecked == true;
        _p.Boot0Asserted = Boot0PolBox.IsChecked == true;
        _p.EraseMode = Ui.Value(EraseBox, Stm32EraseMode.Pages).ToString();
        _p.Verify = VerifyBox.IsChecked == true;
        _p.RunAfter = RunBox.IsChecked == true;
        _p.Address = AddressBox.Text.Trim();
        var boot = new Stm32AutoBoot
        {
            ResetPin = Ui.Value(ResetPinBox, Stm32AutoBoot.Pin.Dtr),
            Boot0Pin = Ui.Value(Boot0PinBox, Stm32AutoBoot.Pin.Rts),
            ResetActiveWhenAsserted = _p.ResetAsserted,
            Boot0ActiveWhenAsserted = _p.Boot0Asserted,
        };
        return new SerialOptions(port, baud, _p.AutoBoot, boot, _p.RunAfter);
    }

    /// <summary>打开串口 → （自动进入 BOOT）→ 同步 → 读取信息 → 执行 work → （运行程序）→ 关闭。</summary>
    async Task RunSerial(string title, Func<Stm32Flasher, CancellationToken, string?> work, bool allowRunAfter)
    {
        if (_cts != null) return;
        var o = CollectSerial();
        if (o == null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true);
        _log.Separator(title);
        SetStage("连接中", 0, 0);
        MainWindow.SetStatus($"STM32：{title}…", MainWindow.Level.Busy);
        try
        {
            var result = await Task.Run(() =>
            {
                using ISerialLink link = new SerialLink(o.Port, o.Baud, System.IO.Ports.Parity.Even);
                link.ReadTimeout = 1000;
                if (o.AutoBoot)
                {
                    _log.Write($"自动进入自举模式：复位={Stm32AutoBoot.Describe(o.Boot.ResetPin)}，BOOT0={Stm32AutoBoot.Describe(o.Boot.Boot0Pin)}");
                    o.Boot.EnterBootloader(link);
                }
                var bl = new Stm32Bootloader(link, _log.Write, ct);
                _log.Write($"同步 {o.Port} @ {o.Baud} bps（8E1）…");
                bl.Sync();
                var info = bl.Connect();
                Dispatcher.Invoke(() => ShowInfo(info));
                _log.Write($"芯片：{info.Device?.Name ?? "未知型号"}（PID 0x{info.Pid:X3}），自举程序 v{info.VersionText}");
                var flasher = new Stm32Flasher(bl, _log.Write, (d, t) => SetStage(null, d, t), ct);
                var r = work(flasher, ct);
                if (allowRunAfter && o.RunAfter)
                {
                    if (o.AutoBoot && o.Boot.ResetPin != Stm32AutoBoot.Pin.None)
                    {
                        _log.Write("复位并运行用户程序（BOOT0=0）");
                        o.Boot.RunApplication(link);
                    }
                    else
                    {
                        uint go = info.Device?.FlashStart ?? 0x08000000;
                        _log.Write($"GO 0x{go:X8}");
                        bl.Go(go);
                    }
                }
                return r;
            }, ct);
            SetStage("完成", 1, 1);
            _log.Write("✔ " + (result ?? $"{title}完成"));
            MainWindow.SetStatus("STM32：" + (result ?? $"{title}完成"));
        }
        catch (OperationCanceledException)
        {
            _log.Write("已停止");
            SetStage("已停止", 0, 0);
            MainWindow.SetStatus("STM32：已停止", MainWindow.Level.Warn);
        }
        catch (UnauthorizedAccessException)
        {
            Fail($"无法打开 {o.Port}：串口被占用。请先在“串口调试”页面关闭该串口。");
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

    // ───── ST-Link 会话 ─────

    async Task RunSwd(string title, SwdTools.Action action, string? file, uint address)
    {
        if (_cts != null) return;
        if (ToolBox.SelectedItem is not Choice<SwdTool> c) { Ui.Info(SwdTools.InstallHint); return; }
        var tool = c.Value;
        _p.OcdTarget = Ui.Value(OcdTargetBox, "stm32f1x");
        var args = SwdTools.BuildArgs(tool, action, file, address, SwdVerifyBox.IsChecked == true, SwdResetBox.IsChecked == true, _p.OcdTarget);
        _cts = new CancellationTokenSource();
        SetBusy(true);
        _log.Separator(title);
        _log.Write($"> {Path.GetFileName(tool.Path)} {args}");
        SetStage(title + "中", 0, 0);
        MainWindow.SetStatus($"ST-Link：{title}…", MainWindow.Level.Busy);
        try
        {
            int code = await SwdTools.RunAsync(tool, args, _log.Write, _cts.Token);
            if (_cts.IsCancellationRequested) throw new OperationCanceledException();
            if (code == 0)
            {
                SetStage("完成", 1, 1);
                _log.Write($"✔ {title}完成");
                MainWindow.SetStatus($"ST-Link：{title}完成");
            }
            else Fail($"{tool.DisplayName} 返回错误码 {code}，请查看日志");
        }
        catch (OperationCanceledException)
        {
            _log.Write("已停止");
            SetStage("已停止", 0, 0);
            MainWindow.SetStatus("ST-Link：已停止", MainWindow.Level.Warn);
        }
        catch (Exception ex) { Fail("无法运行烧录工具：" + ex.Message); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            _log.Flush();
        }
    }

    // ───── 按钮 ─────

    void Program_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(FileBox.Text)) { Ui.Error("请先选择要下载的 .hex 或 .bin 固件。"); return; }
        if (!LoadFile(FileBox.Text.Trim().Trim('"'))) return;
        var fw = _fw!;
        if (SwdMode) { _ = RunSwd("下载", SwdTools.Action.Program, fw.Path, fw.BaseAddress); return; }

        var mode = Ui.Value(EraseBox, Stm32EraseMode.Pages);
        bool verify = VerifyBox.IsChecked == true;
        if (fw.BaseAddress < 0x08000000 || fw.BaseAddress >= 0x08000000 + 0x02000000)
            if (!Ui.Confirm($"固件起始地址 0x{fw.BaseAddress:X8} 不在常见的 Flash 区域（0x08000000 起），确定继续吗？")) return;
        _ = RunSerial("下载", (f, ct) =>
        {
            var dev = f.Bootloader.Info.Device;
            if (dev != null && (fw.BaseAddress < dev.FlashStart || fw.BaseAddress + (uint)fw.Binary.Length > dev.FlashEnd))
                _log.Write($"警告：固件范围 0x{fw.BaseAddress:X8}–0x{fw.BaseAddress + fw.Binary.Length - 1:X8} 超出该型号 Flash（0x{dev.FlashStart:X8}–0x{dev.FlashEnd - 1:X8}）");
            SetStage("擦除中", 0, 0);
            f.Erase(mode, fw.BaseAddress, fw.Binary.Length);
            SetStage("写入中", 0, fw.Binary.Length);
            f.Write(fw.BaseAddress, fw.Binary);
            if (verify)
            {
                SetStage("校验中", 0, fw.Binary.Length);
                var bad = f.Verify(fw.BaseAddress, fw.Binary);
                if (bad != null) throw new Stm32Exception($"校验失败，首个不一致地址 0x{bad:X8}");
            }
            return $"下载成功：{fw.Binary.Length:N0} 字节 @ 0x{fw.BaseAddress:X8}{(verify ? "，校验通过" : "")}";
        }, allowRunAfter: true);
    }

    void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (SwdMode) { _ = RunSwd("读取信息", SwdTools.Action.Info, null, 0); return; }
        _ = RunSerial("读取芯片信息", (f, ct) => "已读取芯片信息", allowRunAfter: false);
    }

    void Erase_Click(object sender, RoutedEventArgs e)
    {
        if (!Ui.Confirm("确定要擦除整片 Flash 吗？此操作不可恢复。")) return;
        if (SwdMode) { _ = RunSwd("全片擦除", SwdTools.Action.EraseAll, null, 0); return; }
        _ = RunSerial("全片擦除", (f, ct) => { SetStage("擦除中", 0, 0); f.Erase(Stm32EraseMode.Mass, 0, 0); return "全片擦除完成"; }, allowRunAfter: false);
    }

    void Go_Click(object sender, RoutedEventArgs e)
    {
        _ = RunSerial("运行程序", (f, ct) =>
        {
            uint go = f.Bootloader.Info.Device?.FlashStart ?? 0x08000000;
            f.Bootloader.Go(go);
            return $"已从 0x{go:X8} 开始运行";
        }, allowRunAfter: false);
    }

    void Unprotect_Click(object sender, RoutedEventArgs e)
    {
        if (!Ui.Confirm("解除读保护会自动擦除整片 Flash，芯片随后复位。确定继续吗？")) return;
        _ = RunSerial("解除读保护", (f, ct) =>
        {
            SetStage("解除读保护中（芯片正在擦除）", 0, 0);
            f.Bootloader.ReadoutUnprotect();
            return "已解除读保护，芯片已擦除并复位，需要重新连接";
        }, allowRunAfter: false);
    }

    void WriteUnprotect_Click(object sender, RoutedEventArgs e)
    {
        _ = RunSerial("解除写保护", (f, ct) =>
        {
            f.Bootloader.WriteUnprotect();
            return "已解除写保护，芯片已复位，需要重新连接";
        }, allowRunAfter: false);
    }

    void Read_Click(object sender, RoutedEventArgs e)
    {
        if (!Ui.TryParseInt(ReadAddrBox.Text, out var addr) || addr < 0 || addr > uint.MaxValue) { Ui.Error("读取地址格式错误。"); return; }
        if (!Ui.TryParseInt(ReadLenBox.Text, out var len) || len <= 0 || len > 16 * 1024 * 1024) { Ui.Error("读取长度应为 1 字节 ~ 16MB。"); return; }
        var dlg = new SaveFileDialog
        {
            Title = "保存读出的数据",
            Filter = "二进制文件 (*.bin)|*.bin|Intel HEX (*.hex)|*.hex",
            FileName = $"stm32_0x{addr:X8}_{DateTime.Now:yyyyMMdd_HHmmss}.bin",
        };
        if (dlg.ShowDialog() != true) return;
        _p.ReadAddress = ReadAddrBox.Text.Trim();
        _p.ReadLength = ReadLenBox.Text.Trim();
        var path = dlg.FileName;
        _ = RunSerial("读出 Flash", (f, ct) =>
        {
            SetStage("读取中", 0, len);
            _log.Write($"读取 0x{addr:X8} 起 {len:N0} 字节…");
            var data = f.Read((uint)addr, (int)len);
            if (FirmwareLoader.IsHexPath(path)) File.WriteAllText(path, IntelHex.FromBinary(data, (uint)addr));
            else File.WriteAllBytes(path, data);
            return $"已读出 {len:N0} 字节，保存到 {path}";
        }, allowRunAfter: false);
    }

    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _log.Write("正在停止…");
    }

    // ───── 显示 ─────

    void ShowInfo(Stm32Info info)
    {
        var dev = info.Device;
        var lines = new List<(string Key, string Value)>
        {
            ("型号", dev?.Name ?? "未知（不在数据库中）"),
            ("PID", $"0x{info.Pid:X3}"),
            ("自举程序", $"v{info.VersionText}"),
        };
        if (dev != null)
        {
            lines.Add(("Flash", $"0x{dev.FlashStart:X8}，最大 {Ui.FormatSize(dev.FlashSize)}"));
            lines.Add(("页/扇区", dev.Layout.Name));
            lines.Add(("系统存储器", $"0x{dev.MemStart:X8}"));
        }
        lines.Add(("擦除命令", info.EraseCommand == 0xFF ? "不支持" : Stm32Bootloader.CommandName(info.EraseCommand)));
        lines.Add(("支持命令", string.Join(" ", info.Commands.Select(Stm32Bootloader.CommandName))));
        ChipInfoList.ItemsSource = lines.Select(l => new { l.Key, l.Value }).ToList();
        ChipEmpty.Visibility = Visibility.Collapsed;
    }

    void Fail(string msg)
    {
        _log.Write("✘ 失败：" + msg);
        SetStage("失败", 0, 0);
        MainWindow.SetStatus("STM32：" + msg, MainWindow.Level.Error);
    }

    void SetStage(string? text, long done, long total)
    {
        void Do()
        {
            if (text != null) StageText.Text = text;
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
        ProgramButton.IsEnabled = ConnectButton.IsEnabled = EraseButton.IsEnabled = ReadButton.IsEnabled = !busy;
        GoButton.IsEnabled = UnprotectButton.IsEnabled = WriteUnprotectButton.IsEnabled = !busy && !SwdMode;
        ModeSerial.IsEnabled = ModeSwd.IsEnabled = !busy;
        CancelButton.IsEnabled = busy;
        PortBox.IsEnabled = !busy;
        if (!busy) Progress.IsIndeterminate = false;
    }

    void CopyLog_Click(object sender, RoutedEventArgs e) { try { Clipboard.SetText(LogBox.Text); } catch { } }
    void ClearLog_Click(object sender, RoutedEventArgs e) => _log.Clear();

    public void Shutdown() => _cts?.Cancel();
}
