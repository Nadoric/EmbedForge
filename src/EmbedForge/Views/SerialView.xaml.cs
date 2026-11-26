using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EmbedForge.Core.Checksums;
using EmbedForge.Core.Serial;
using EmbedForge.Models;
using EmbedForge.Services;
using Microsoft.Win32;

namespace EmbedForge.Views;

/// <summary>接收区中的一行。</summary>
public sealed class RxLine
{
    public string Prefix { get; init; } = "";
    public string Text { get; init; } = "";
    public bool IsTx { get; init; }
    public bool IsInfo { get; init; }
    public override string ToString() => string.IsNullOrEmpty(Prefix) ? Text : Prefix + " " + Text;
}

public partial class SerialView : UserControl
{
    const int MaxLines = 200_000;

    readonly SerialPrefs _p = App.Settings.Serial;
    readonly ObservableCollection<RxLine> _lines = new();
    readonly List<RxLine> _pausedLines = new();
    readonly ConcurrentQueue<(DateTime Time, byte[] Data)> _rxQueue = new();
    readonly RxFramer _framer = new();
    readonly DispatcherTimer _uiTimer;
    readonly DispatcherTimer _sendTimer;
    readonly DispatcherTimer _loopTimer;
    readonly ObservableCollection<QuickSendItem> _quick;
    SerialPort? _port;
    Encoding _enc = Encoding.UTF8;
    long _rxBytes, _txBytes;
    int _loopIndex, _tick;
    bool _paused, _loading = true;

    public SerialView()
    {
        InitializeComponent();
        RxList.ItemsSource = _lines;
        _quick = new ObservableCollection<QuickSendItem>(_p.QuickSends);
        QuickList.ItemsSource = _quick;

        BaudBox.ItemsSource = PortHelper.CommonBauds;
        BaudBox.Text = _p.Baud.ToString();
        Ui.Fill(DataBitsBox, new[] { 5, 6, 7, 8 }.Select(b => new Choice<int>(b.ToString(), b)), _p.DataBits);
        Ui.Fill(ParityBox, new[]
        {
            new Choice<Parity>("无 None", Parity.None), new Choice<Parity>("奇 Odd", Parity.Odd),
            new Choice<Parity>("偶 Even", Parity.Even), new Choice<Parity>("标记 Mark", Parity.Mark),
            new Choice<Parity>("空格 Space", Parity.Space),
        }, Enum.TryParse<Parity>(_p.Parity, out var par) ? par : Parity.None);
        Ui.Fill(StopBitsBox, new[]
        {
            new Choice<StopBits>("1", StopBits.One), new Choice<StopBits>("1.5", StopBits.OnePointFive), new Choice<StopBits>("2", StopBits.Two),
        }, Enum.TryParse<StopBits>(_p.StopBits, out var sb) ? sb : StopBits.One);
        Ui.Fill(FlowBox, new[]
        {
            new Choice<Handshake>("无", Handshake.None), new Choice<Handshake>("RTS/CTS 硬件", Handshake.RequestToSend),
            new Choice<Handshake>("XON/XOFF 软件", Handshake.XOnXOff),
        }, Enum.TryParse<Handshake>(_p.Handshake, out var hs) ? hs : Handshake.None);
        Ui.Fill(EncodingBox, TextEncodings.Names.Select(n => new Choice<string>(n, n)), _p.Encoding);
        Ui.Fill(NewlineBox, new[]
        {
            new Choice<NewlineMode>("无", NewlineMode.None), new Choice<NewlineMode>("\\r\\n", NewlineMode.CrLf),
            new Choice<NewlineMode>("\\n", NewlineMode.Lf), new Choice<NewlineMode>("\\r", NewlineMode.Cr),
        }, Enum.TryParse<NewlineMode>(_p.Newline, out var nl) ? nl : NewlineMode.None);
        Ui.Fill(ChecksumBox, ChecksumAppender.Choices.Select(c => new Choice<AppendChecksum>(c.Name, c.Kind)),
            Enum.TryParse<AppendChecksum>(_p.Checksum, out var ck) ? ck : AppendChecksum.None);

        RxHexBox.IsChecked = _p.RxHex;
        TimestampBox.IsChecked = _p.Timestamp;
        ShowTxBox.IsChecked = _p.ShowTx;
        AutoScrollBox.IsChecked = _p.AutoScroll;
        IdleBox.Text = _p.IdleMs.ToString();
        TxHexBox.IsChecked = _p.TxHex;
        EscapeBox.IsChecked = _p.TxEscapes;
        TimerMsBox.Text = _p.TimerMs.ToString();
        LoopMsBox.Text = _p.LoopMs.ToString();
        HistoryBox.ItemsSource = _p.History.ToList();
        UpdateEscapeEnabled();

        _enc = TextEncodings.Get(_p.Encoding);
        _framer.TextMode = !_p.RxHex;
        _framer.IdleMs = _p.IdleMs;

        _uiTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(30) };
        _uiTimer.Tick += (_, _) => DrainRx();
        _uiTimer.Start();
        _sendTimer = new DispatcherTimer();
        _sendTimer.Tick += (_, _) => { if (!SendText(SendBox.Text, TxHexBox.IsChecked == true, addHistory: false)) StopTimer(); };
        _loopTimer = new DispatcherTimer();
        _loopTimer.Tick += (_, _) => LoopTick();

        _ = Ui.FillPortsAsync(PortBox, _p.Port);
        _loading = false;
    }

    // ───────────────────────── 串口开关 ─────────────────────────

    async void RefreshPorts_Click(object sender, RoutedEventArgs e) => await Ui.FillPortsAsync(PortBox, _p.Port);

    void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_port != null) { ClosePort(); return; }
        var name = Ui.SelectedPort(PortBox);
        if (name == null) { Ui.Error("没有可用的串口。请插入 USB 转串口模块后点击刷新。"); return; }
        if (!int.TryParse(BaudBox.Text.Trim(), out var baud) || baud <= 0) { Ui.Error("波特率无效。"); return; }
        try
        {
            var port = new SerialPort(name, baud,
                Ui.Value(ParityBox, Parity.None), Ui.Value(DataBitsBox, 8), Ui.Value(StopBitsBox, StopBits.One))
            {
                Handshake = Ui.Value(FlowBox, Handshake.None),
                ReadBufferSize = 1 << 20,
                WriteBufferSize = 1 << 16,
                WriteTimeout = 2000,
                ReceivedBytesThreshold = 1,
            };
            port.Open();
            port.DtrEnable = DtrBox.IsChecked == true;
            if (port.Handshake != Handshake.RequestToSend && port.Handshake != Handshake.RequestToSendXOnXOff)
                port.RtsEnable = RtsBox.IsChecked == true;
            port.DataReceived += Port_DataReceived;
            port.ErrorReceived += (_, ev) => _rxQueue.Enqueue((DateTime.Now, Array.Empty<byte>()));
            _port = port;
        }
        catch (UnauthorizedAccessException)
        {
            Ui.Error($"无法打开 {name}：串口被占用（可能已被其它软件或烧录页面打开）。");
            return;
        }
        catch (Exception ex)
        {
            Ui.Error($"无法打开 {name}：{ex.Message}");
            return;
        }
        _p.Port = name; _p.Baud = baud;
        SavePrefs();
        UpdateOpenState();
        AddInfo($"已打开 {name}，{baud} bps，{(ParityBox.SelectedItem as Choice<Parity>)?.Text}，{Ui.Value(DataBitsBox, 8)} 数据位，停止位 {(StopBitsBox.SelectedItem as Choice<StopBits>)?.Text}");
    }

    void Port_DataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        var port = (SerialPort)sender;
        try
        {
            int n = port.BytesToRead;
            if (n <= 0) return;
            var buf = new byte[n];
            int got = port.Read(buf, 0, n);
            if (got < n) Array.Resize(ref buf, got);
            _rxQueue.Enqueue((DateTime.Now, buf));
        }
        catch { /* 串口被拔出等情况由 UI 定时器检测 */ }
    }

    void ClosePort(string? reason = null)
    {
        var port = _port;
        _port = null;
        StopTimer();
        StopLoop();
        if (port != null)
        {
            port.DataReceived -= Port_DataReceived;
            // SerialPort.Close 在某些 USB 驱动上可能阻塞，放到后台线程
            Task.Run(() => { try { port.Close(); port.Dispose(); } catch { } });
            FlushFramer();
            AddInfo(reason ?? $"已关闭 {port.PortName}");
        }
        UpdateOpenState();
    }

    public void Shutdown()
    {
        SavePrefs();
        var port = _port;
        _port = null;
        if (port != null) { try { port.DataReceived -= Port_DataReceived; port.Close(); } catch { } }
    }

    void UpdateOpenState()
    {
        bool open = _port != null;
        OpenText.Text = open ? "关闭串口" : "打开串口";
        OpenIcon.Text = open ? "\uE71A" : "\uE768";
        OpenButton.Style = (Style)FindResource(open ? "DangerButton" : "AccentButton");
        foreach (var c in new Control[] { PortBox, BaudBox, DataBitsBox, ParityBox, StopBitsBox, FlowBox }) c.IsEnabled = !open;
        MainWindow.SetRightStatus(open ? $"串口调试：{_port!.PortName} @ {_port.BaudRate}" : "");
        MainWindow.SetStatus(open ? $"{_port!.PortName} 已打开" : "就绪");
    }

    void Lines_Click(object sender, RoutedEventArgs e)
    {
        if (_port == null) return;
        try
        {
            _port.DtrEnable = DtrBox.IsChecked == true;
            if (_port.Handshake == Handshake.None || _port.Handshake == Handshake.XOnXOff)
                _port.RtsEnable = RtsBox.IsChecked == true;
        }
        catch (Exception ex) { AddInfo("设置 DTR/RTS 失败：" + ex.Message); }
    }

    // ───────────────────────── 接收 ─────────────────────────

    void DrainRx()
    {
        if (_port != null && (!_port.IsOpen || (++_tick % 33 == 0 && !PortStillPresent(_port.PortName))))
        {
            ClosePort("串口已断开（设备可能被拔出）");
            return;
        }
        var now = DateTime.Now;
        var frames = new List<RxFrame>();
        int budget = 2000;
        while (budget-- > 0 && _rxQueue.TryDequeue(out var item))
        {
            if (item.Data.Length == 0) continue;
            _rxBytes += item.Data.Length;
            frames.AddRange(_framer.Feed(item.Data, item.Time));
        }
        var f = _framer.Poll(now);
        if (f != null) frames.Add(f);
        if (frames.Count > 0) AddFrames(frames);
        UpdateCounters();
    }

    static bool PortStillPresent(string name)
    {
        try { return SerialPort.GetPortNames().Contains(name, StringComparer.OrdinalIgnoreCase); }
        catch { return true; }
    }

    void FlushFramer()
    {
        while (_rxQueue.TryDequeue(out var item))
        {
            if (item.Data.Length == 0) continue;
            _rxBytes += item.Data.Length;
            AddFrames(_framer.Feed(item.Data, item.Time).ToList());
        }
        var f = _framer.FlushAll();
        if (f != null) AddFrames(new() { f });
    }

    void AddFrames(List<RxFrame> frames)
    {
        bool hex = RxHexBox.IsChecked == true, ts = TimestampBox.IsChecked == true;
        var lines = frames.Select(fr => new RxLine
        {
            Prefix = ts ? $"[{fr.Time:HH:mm:ss.fff}] 收←" : "",
            Text = RxFormatter.Format(fr.Data, hex, _enc),
        });
        Append(lines);
    }

    void Append(IEnumerable<RxLine> lines)
    {
        if (_paused)
        {
            _pausedLines.AddRange(lines);
            if (_pausedLines.Count > MaxLines) _pausedLines.RemoveRange(0, _pausedLines.Count - MaxLines);
            return;
        }
        bool any = false;
        foreach (var l in lines) { _lines.Add(l); any = true; }
        if (!any) return;
        if (_lines.Count > MaxLines)
        {
            // 超过上限时一次删除 10%，避免逐行删除过慢
            var keep = _lines.Skip(MaxLines / 10).ToList();
            _lines.Clear();
            foreach (var l in keep) _lines.Add(l);
        }
        EmptyHint.Visibility = Visibility.Collapsed;
        if (AutoScrollBox.IsChecked == true && _lines.Count > 0) RxList.ScrollIntoView(_lines[^1]);
    }

    void AddInfo(string text)
    {
        Append(new[] { new RxLine { Prefix = TimestampBox.IsChecked == true ? $"[{DateTime.Now:HH:mm:ss.fff}] ──" : "──", Text = text, IsInfo = true } });
    }

    void UpdateCounters()
    {
        RxCountText.Text = $"RX {_rxBytes:N0}";
        TxCountText.Text = $"TX {_txBytes:N0}";
        LineCountText.Text = $"{_lines.Count:N0} 行";
    }

    void RxMode_Click(object sender, RoutedEventArgs e)
    {
        FlushFramer();
        _framer.TextMode = RxHexBox.IsChecked != true;
        SavePrefs();
    }

    void Encoding_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _enc = TextEncodings.Get(Ui.Value(EncodingBox, "UTF-8"));
        SavePrefs();
    }

    void Idle_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        if (int.TryParse(IdleBox.Text, out var v) && v >= 1 && v <= 10000) _framer.IdleMs = v;
    }

    void Pause_Click(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        PauseButton.Content = _paused ? "\uE768" : "\uE769";
        PauseButton.ToolTip = _paused ? "继续显示" : "暂停显示（数据仍在接收）";
        PausedBadge.Visibility = _paused ? Visibility.Visible : Visibility.Collapsed;
        if (!_paused && _pausedLines.Count > 0)
        {
            var l = _pausedLines.ToList();
            _pausedLines.Clear();
            Append(l);
        }
    }

    void ClearRx_Click(object sender, RoutedEventArgs e)
    {
        _lines.Clear();
        _pausedLines.Clear();
        EmptyHint.Visibility = Visibility.Visible;
        UpdateCounters();
    }

    void ResetCounters_Click(object sender, RoutedEventArgs e) { _rxBytes = _txBytes = 0; UpdateCounters(); }

    void Copy_Click(object sender, RoutedEventArgs e) => CopySelection();

    void SelectAll_Click(object sender, RoutedEventArgs e) => RxList.SelectAll();

    void RxList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { CopySelection(); e.Handled = true; }
    }

    void CopySelection()
    {
        var sel = RxList.SelectedItems.Cast<RxLine>().OrderBy(l => _lines.IndexOf(l)).ToList();
        if (sel.Count == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, sel)); } catch { }
    }

    void SaveLog_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "保存接收日志",
            Filter = "文本文件 (*.txt)|*.txt|日志文件 (*.log)|*.log|所有文件 (*.*)|*.*",
            FileName = $"串口日志_{DateTime.Now:yyyyMMdd_HHmmss}.txt",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            using var w = new StreamWriter(dlg.FileName, false, new UTF8Encoding(true));
            foreach (var l in _lines) w.WriteLine(l.ToString());
            MainWindow.SetStatus($"已保存 {_lines.Count} 行到 {dlg.FileName}");
        }
        catch (Exception ex) { Ui.Error("保存失败：" + ex.Message); }
    }

    void ToggleQuick_Click(object sender, RoutedEventArgs e)
    {
        bool show = QuickPanel.Visibility != Visibility.Visible;
        QuickPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        QuickCol.Width = show ? new GridLength(270) : new GridLength(0);
    }

    // ───────────────────────── 发送 ─────────────────────────

    /// <returns>是否发送成功。</returns>
    bool SendText(string input, bool hex, bool addHistory, bool? escapesOverride = null)
    {
        if (_port == null) { MainWindow.SetStatus("串口未打开", MainWindow.Level.Warn); return false; }
        byte[] data;
        try
        {
            data = SendBuilder.Build(input, hex, _enc, escapesOverride ?? (EscapeBox.IsChecked == true),
                Ui.Value(ChecksumBox, AppendChecksum.None), Ui.Value(NewlineBox, NewlineMode.None));
        }
        catch (FormatException ex) { MainWindow.SetStatus("HEX 格式错误：" + ex.Message, MainWindow.Level.Error); return false; }
        if (data.Length == 0) return true;
        try { _port.Write(data, 0, data.Length); }
        catch (TimeoutException) { AddInfo("发送超时（流控阻塞或设备未就绪）"); return false; }
        catch (Exception ex) { ClosePort("发送失败，串口已关闭：" + ex.Message); return false; }
        _txBytes += data.Length;
        if (ShowTxBox.IsChecked == true)
        {
            FlushFramer();
            Append(new[] { new RxLine
            {
                Prefix = TimestampBox.IsChecked == true ? $"[{DateTime.Now:HH:mm:ss.fff}] 发→" : "发→",
                Text = RxFormatter.Format(data, RxHexBox.IsChecked == true || hex, _enc),
                IsTx = true,
            } });
        }
        if (addHistory) AddHistory(input);
        UpdateCounters();
        return true;
    }

    void Send_Click(object sender, RoutedEventArgs e) => SendText(SendBox.Text, TxHexBox.IsChecked == true, addHistory: true);

    void SendBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Send_Click(sender, e);
            e.Handled = true;
        }
    }

    void AddHistory(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return;
        _p.History.Remove(s);
        _p.History.Insert(0, s);
        if (_p.History.Count > 50) _p.History.RemoveRange(50, _p.History.Count - 50);
        _loading = true;
        HistoryBox.ItemsSource = _p.History.ToList();
        HistoryBox.SelectedIndex = -1;
        _loading = false;
    }

    void History_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || HistoryBox.SelectedItem is not string s) return;
        SendBox.Text = s;
        SendBox.CaretIndex = s.Length;
        SendBox.Focus();
    }

    void ClearSend_Click(object sender, RoutedEventArgs e) => SendBox.Clear();

    void TxHex_Click(object sender, RoutedEventArgs e)
    {
        // 切换时尝试转换已有内容
        var text = SendBox.Text;
        try
        {
            if (TxHexBox.IsChecked == true && text.Length > 0)
                SendBox.Text = Core.Tools.HexCodec.Format(_enc.GetBytes(EscapeBox.IsChecked == true ? Core.Tools.HexCodec.Unescape(text) : text));
            else if (TxHexBox.IsChecked != true && text.Length > 0)
                SendBox.Text = _enc.GetString(Core.Tools.HexCodec.Parse(text));
        }
        catch { }
        UpdateEscapeEnabled();
        SavePrefs();
    }

    void UpdateEscapeEnabled() => EscapeBox.IsEnabled = TxHexBox.IsChecked != true;

    void Timer_Click(object sender, RoutedEventArgs e)
    {
        if (TimerBox.IsChecked == true)
        {
            if (_port == null) { TimerBox.IsChecked = false; MainWindow.SetStatus("请先打开串口", MainWindow.Level.Warn); return; }
            int ms = Ui.ParseIntOr(TimerMsBox.Text, 1000, 1, 3_600_000);
            TimerMsBox.Text = ms.ToString();
            _sendTimer.Interval = TimeSpan.FromMilliseconds(ms);
            _sendTimer.Start();
            TimerMsBox.IsEnabled = false;
        }
        else StopTimer();
    }

    void StopTimer()
    {
        _sendTimer.Stop();
        TimerBox.IsChecked = false;
        TimerMsBox.IsEnabled = true;
    }

    // ───────────────────────── 快捷发送 ─────────────────────────

    void QuickSend_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is QuickSendItem q) SendText(q.Content, q.Hex, addHistory: false, escapesOverride: true);
    }

    void QuickDelete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is QuickSendItem q) { _quick.Remove(q); SavePrefs(); }
    }

    void AddQuick_Click(object sender, RoutedEventArgs e)
    {
        var text = SendBox.Text;
        _quick.Add(new QuickSendItem
        {
            Name = $"命令 {_quick.Count + 1}",
            Content = text,
            Hex = TxHexBox.IsChecked == true,
            Selected = true,
        });
        SavePrefs();
    }

    void Loop_Click(object sender, RoutedEventArgs e)
    {
        if (LoopBox.IsChecked == true)
        {
            if (_port == null) { LoopBox.IsChecked = false; MainWindow.SetStatus("请先打开串口", MainWindow.Level.Warn); return; }
            if (!_quick.Any(q => q.Selected)) { LoopBox.IsChecked = false; MainWindow.SetStatus("请至少勾选一条快捷命令", MainWindow.Level.Warn); return; }
            int ms = Ui.ParseIntOr(LoopMsBox.Text, 500, 1, 3_600_000);
            LoopMsBox.Text = ms.ToString();
            _loopIndex = 0;
            _loopTimer.Interval = TimeSpan.FromMilliseconds(ms);
            _loopTimer.Start();
            LoopMsBox.IsEnabled = false;
            LoopTick();
        }
        else StopLoop();
    }

    void LoopTick()
    {
        var items = _quick.Where(q => q.Selected).ToList();
        if (items.Count == 0) { StopLoop(); return; }
        var q = items[_loopIndex++ % items.Count];
        if (!SendText(q.Content, q.Hex, addHistory: false, escapesOverride: true)) StopLoop();
    }

    void StopLoop()
    {
        _loopTimer.Stop();
        LoopBox.IsChecked = false;
        LoopMsBox.IsEnabled = true;
    }

    // ───────────────────────── 设置保存 ─────────────────────────

    void SavePrefs()
    {
        if (_loading) return;
        if (int.TryParse(BaudBox.Text.Trim(), out var baud) && baud > 0) _p.Baud = baud;
        _p.DataBits = Ui.Value(DataBitsBox, 8);
        _p.Parity = Ui.Value(ParityBox, Parity.None).ToString();
        _p.StopBits = Ui.Value(StopBitsBox, StopBits.One).ToString();
        _p.Handshake = Ui.Value(FlowBox, Handshake.None).ToString();
        _p.RxHex = RxHexBox.IsChecked == true;
        _p.Timestamp = TimestampBox.IsChecked == true;
        _p.ShowTx = ShowTxBox.IsChecked == true;
        _p.AutoScroll = AutoScrollBox.IsChecked == true;
        _p.Encoding = Ui.Value(EncodingBox, "GBK");
        _p.IdleMs = Ui.ParseIntOr(IdleBox.Text, 30, 1, 10000);
        _p.TxHex = TxHexBox.IsChecked == true;
        _p.TxEscapes = EscapeBox.IsChecked == true;
        _p.Newline = Ui.Value(NewlineBox, NewlineMode.None).ToString();
        _p.Checksum = Ui.Value(ChecksumBox, AppendChecksum.None).ToString();
        _p.TimerMs = Ui.ParseIntOr(TimerMsBox.Text, 1000, 1);
        _p.LoopMs = Ui.ParseIntOr(LoopMsBox.Text, 500, 1);
        _p.QuickSends = _quick.ToList();
    }
}
