using System.Numerics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using EmbedForge.Core.Serial;
using EmbedForge.Core.Tools;
using EmbedForge.Services;

namespace EmbedForge.Views.Tools;

public sealed record BitItem(int Index, string Value, string Tip);

public partial class ConvertTool : UserControl
{
    bool _sync, _ready;
    Encoding _enc = Encoding.UTF8;
    BigInteger _value;
    bool _valueValid;

    public ConvertTool()
    {
        InitializeComponent();
        Ui.Fill(EncBox, TextEncodings.Names.Select(n => new Choice<string>(n, n)), "GBK");
        _enc = TextEncodings.Get("GBK");
        Ui.Fill(RadixBox, new[] { new Choice<int>("十进制", 10), new Choice<int>("十六进制", 16), new Choice<int>("二进制", 2), new Choice<int>("八进制", 8) }, 10);
        Ui.Fill(BitsBox, new[] { 8, 16, 32, 64 }.Select(b => new Choice<int>($"{b} 位", b)), 32);
        _ready = true;
        TextIn.Text = "Hello 芯铸\\r\\n";
        NumIn.Text = "0x1234";
    }

    // ───── 文本 ↔ HEX ─────

    void Enc_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _enc = TextEncodings.Get(Ui.Value(EncBox, "UTF-8"));
        TextToHex();
    }

    void Escape_Click(object sender, RoutedEventArgs e) => TextToHex();
    void TextIn_Changed(object sender, TextChangedEventArgs e) { if (!_sync) TextToHex(); }
    void HexIn_Changed(object sender, TextChangedEventArgs e) { if (!_sync) HexToText(); }

    byte[] TextBytes()
    {
        var t = TextIn.Text;
        return SendBuilder.Build(t, false, _enc, EscapeBox.IsChecked == true, Core.Checksums.AppendChecksum.None, NewlineMode.None);
    }

    void TextToHex()
    {
        if (!_ready) return;
        _sync = true;
        try
        {
            var b = TextBytes();
            HexIn.Text = HexCodec.Format(b);
            TextStatus.Text = $"{b.Length} 字节";
        }
        finally { _sync = false; }
    }

    void HexToText()
    {
        if (!_ready) return;
        _sync = true;
        try
        {
            if (HexCodec.TryParse(HexIn.Text, out var b, out var err))
            {
                var s = _enc.GetString(b);
                if (EscapeBox.IsChecked == true)
                    s = s.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
                TextIn.Text = s;
                TextStatus.Text = $"{b.Length} 字节";
            }
            else TextStatus.Text = "HEX 格式错误：" + err;
        }
        finally { _sync = false; }
    }

    void CopyHex_Click(object sender, RoutedEventArgs e) { try { Clipboard.SetText(HexIn.Text); } catch { } }

    void CopyCArray_Click(object sender, RoutedEventArgs e)
    {
        if (!HexCodec.TryParse(HexIn.Text, out var b, out _)) return;
        var sb = new StringBuilder($"const unsigned char data[{b.Length}] = {{");
        for (int i = 0; i < b.Length; i++)
        {
            if (i % 16 == 0) sb.Append("\n    ");
            sb.Append($"0x{b[i]:X2}");
            if (i < b.Length - 1) sb.Append(", ");
        }
        sb.Append("\n};");
        try { Clipboard.SetText(sb.ToString()); MainWindow.SetStatus("已复制 C 数组"); } catch { }
    }

    // ───── 进制换算 ─────

    void Num_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        int radix = Ui.Value(RadixBox, 10);
        if (NumberBase.TryParse(NumIn.Text, radix, out var v)) { _value = v; _valueValid = true; }
        else _valueValid = false;
        ShowNumber();
    }

    void ShowNumber()
    {
        int bits = Ui.Value(BitsBox, 32);
        if (!_valueValid)
        {
            foreach (var t in new[] { OutDec, OutSDec, OutHex, OutOct, OutBin }) t.Text = "";
            NumStatus.Text = string.IsNullOrWhiteSpace(NumIn.Text) ? "" : "无法解析输入";
            BitList.ItemsSource = null;
            return;
        }
        var u = NumberBase.ToUnsigned(_value, bits);
        var s = NumberBase.ToSigned(u, bits);
        OutDec.Text = u.ToString();
        OutSDec.Text = s.ToString();
        OutHex.Text = "0x" + NumberBase.ToRadix(u, 16, bits / 4);
        OutOct.Text = "0" + NumberBase.ToRadix(u, 8);
        OutBin.Text = NumberBase.GroupBinary(NumberBase.ToRadix(u, 2, bits));
        var max = (BigInteger.One << bits) - 1;
        NumStatus.Text = _value > max || _value < -(BigInteger.One << (bits - 1)) ? $"注意：输入超出 {bits} 位范围，已截断" : "";
        var bin = NumberBase.ToRadix(u, 2, bits);
        BitList.ItemsSource = Enumerable.Range(0, bits).Reverse()
            .Select(i => new BitItem(i, bin[bits - 1 - i].ToString(), $"第 {i} 位，权值 {BigInteger.One << i}")).ToList();
    }

    void Bit_Click(object sender, RoutedEventArgs e)
    {
        if (!_valueValid || (sender as FrameworkElement)?.Tag is not int i) return;
        int bits = Ui.Value(BitsBox, 32);
        var u = NumberBase.ToUnsigned(_value, bits) ^ (BigInteger.One << i);
        _value = u;
        _ready = false;
        RadixBox.SelectedIndex = 1;
        NumIn.Text = "0x" + NumberBase.ToRadix(u, 16, bits / 4);
        _ready = true;
        ShowNumber();
    }
}
