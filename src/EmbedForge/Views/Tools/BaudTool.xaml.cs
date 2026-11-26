using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using EmbedForge.Core.Tools;
using EmbedForge.Services;

namespace EmbedForge.Views.Tools;

public sealed record BaudRow(string Baud, string Reload, string Error, string Note);

public partial class BaudTool : UserControl
{
    bool _ready;

    public BaudTool()
    {
        InitializeComponent();
        var crystals = Mcs51Calc.CommonCrystals.Select(c => (c / 1e6).ToString("0.####", CultureInfo.InvariantCulture)).ToList();
        FoscBox.ItemsSource = crystals;
        TFoscBox.ItemsSource = crystals;
        FoscBox.Text = "11.0592";
        TFoscBox.Text = "12";
        BaudBox.ItemsSource = Mcs51Calc.CommonBauds;
        BaudBox.Text = "9600";
        Ui.Fill(ModeBox, Mcs51Calc.Modes.Select(m => new Choice<Mcs51Calc.BaudMode>(m.Name, m.Mode)), Mcs51Calc.BaudMode.T1Mode2_12T);
        foreach (var cb in new[] { FoscBox, BaudBox })
            cb.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Calc(this, new RoutedEventArgs())));
        TFoscBox.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => TimerCalc(this, new RoutedEventArgs())));
        _ready = true;
        Loaded += (_, _) => { Calc(this, new RoutedEventArgs()); TimerCalc(this, new RoutedEventArgs()); };
    }

    static bool Num(string s, out double v) => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0;

    void Calc(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (!Num(FoscBox.Text, out var mhz) || !Num(BaudBox.Text, out var baud))
        {
            ReloadText.Text = "—"; ActualText.Text = ErrorText.Text = ""; MsgText.Text = "请输入有效的晶振频率和波特率";
            CodeBox.Text = ""; TableList.ItemsSource = null;
            return;
        }
        double fosc = mhz * 1e6;
        var mode = Ui.Value(ModeBox, Mcs51Calc.BaudMode.T1Mode2_12T);
        bool smod = SmodBox.IsChecked == true;
        SmodBox.IsEnabled = mode is Mcs51Calc.BaudMode.T1Mode2_12T or Mcs51Calc.BaudMode.T1Mode2_1T;
        if (!SmodBox.IsEnabled) smod = false;
        var r = Mcs51Calc.Baud(fosc, baud, mode, smod);
        if (r.Ok)
        {
            ReloadText.Text = r.ReloadHex;
            ActualText.Text = $"{r.ActualBaud:0.##} bps";
            ErrorText.Text = $"{r.ErrorPercent:+0.000;-0.000;0.000}%";
            MsgText.Text = r.Message;
            MsgText.SetResourceReference(TextBlock.ForegroundProperty, Math.Abs(r.ErrorPercent) <= 1 ? "Msg.Ok" : Math.Abs(r.ErrorPercent) <= 2.5 ? "Msg.Warning" : "Msg.Error");
            CodeBox.Text = Mcs51Calc.BaudCode(r, mode, smod, fosc, baud);
        }
        else
        {
            ReloadText.Text = "—"; ActualText.Text = ErrorText.Text = "";
            MsgText.Text = r.Message;
            MsgText.SetResourceReference(TextBlock.ForegroundProperty, "Msg.Error");
            CodeBox.Text = "";
        }
        TableList.ItemsSource = Mcs51Calc.CommonBauds.Select(b =>
        {
            var x = Mcs51Calc.Baud(fosc, b, mode, smod);
            return x.Ok
                ? new BaudRow(b.ToString(), x.ReloadHex, $"{x.ErrorPercent:+0.00;-0.00;0.00}%", Math.Abs(x.ErrorPercent) <= 1 ? "✔" : Math.Abs(x.ErrorPercent) <= 2.5 ? "可用" : "误差大")
                : new BaudRow(b.ToString(), "—", "", "超出范围");
        }).ToList();
    }

    void TimerCalc(object sender, RoutedEventArgs e)
    {
        if (!_ready || TimerOut == null) return;
        if (!Num(TFoscBox.Text, out var mhz) || !Num(UsBox.Text, out var us)) { TimerOut.Text = "请输入有效的晶振频率与定时时长"; return; }
        double fosc = mhz * 1e6;
        bool oneT = T1Box.IsChecked == true;
        var t16 = Mcs51Calc.Timer16(fosc, us, oneT);
        var t8 = Mcs51Calc.Timer8(fosc, us, oneT);
        var lines = new List<string>
        {
            $"// {mhz:0.####} MHz, {(oneT ? "1T" : "12T")}, 定时 {us:0.###} µs",
        };
        if (t16.Ok)
        {
            lines.Add($"方式1（16位）：TH0 = 0x{t16.Reload >> 8:X2}; TL0 = 0x{t16.Reload & 0xFF:X2};   // 初值 0x{t16.Reload:X4}，实际 {t16.ActualUs:0.###} µs");
            lines.Add($"               TMOD &= 0xF0; TMOD |= 0x01;{(oneT ? "  AUXR |= 0x80;  // T0 1T 模式" : "")}");
        }
        else lines.Add("方式1（16位）：" + t16.Message);
        if (t8.Ok)
            lines.Add($"方式2（8位重装）：TH0 = TL0 = 0x{t8.Reload:X2};   // 实际 {t8.ActualUs:0.###} µs");
        else lines.Add("方式2（8位重装）：" + t8.Message);
        TimerOut.Text = string.Join("\n", lines);
    }

    void CopyCode_Click(object sender, RoutedEventArgs e) { try { if (CodeBox.Text.Length > 0) Clipboard.SetText(CodeBox.Text); } catch { } }
}
