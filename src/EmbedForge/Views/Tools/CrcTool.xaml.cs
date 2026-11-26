using System.Text;
using System.Windows;
using System.Windows.Controls;
using EmbedForge.Core.Checksums;
using EmbedForge.Core.Tools;
using EmbedForge.Services;

namespace EmbedForge.Views.Tools;

public sealed record CrcRow(string Name, string Value, string Be, string Le, string Params);

public partial class CrcTool : UserControl
{
    bool _ready;
    byte[] _data = Array.Empty<byte>();

    public CrcTool()
    {
        InitializeComponent();
        Ui.Fill(WidthBox, new[] { 8, 16, 32 }.Select(w => new Choice<int>(w.ToString(), w)), 16);
        _ready = true;
        InputBox.Text = "31 32 33 34 35 36 37 38 39";
    }

    void Input_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (HexMode.IsChecked == true)
        {
            if (!HexCodec.TryParse(InputBox.Text, out var b, out var err))
            {
                InputStatus.Text = "HEX 格式错误：" + err;
                ResultList.ItemsSource = null;
                CustomOut.Text = "";
                return;
            }
            _data = b;
        }
        else _data = Encoding.UTF8.GetBytes(InputBox.Text);
        InputStatus.Text = $"{_data.Length} 字节" + (_data.SequenceEqual("123456789"u8.ToArray()) ? "（标准校验串 \"123456789\"）" : "");
        Compute();
        Custom_Changed(sender, e);
    }

    static string Hex(uint v, int bytes) => "0x" + v.ToString("X" + bytes * 2);

    static string Bytes(uint v, int n, bool be)
    {
        var b = new byte[n];
        for (int i = 0; i < n; i++) b[be ? n - 1 - i : i] = (byte)(v >> (8 * i));
        return HexCodec.Format(b);
    }

    static CrcRow Row(string name, uint v, int n, string p) => new(name, Hex(v, n), Bytes(v, n, true), Bytes(v, n, false), p);

    void Compute()
    {
        var rows = new List<CrcRow>();
        foreach (var a in CrcCatalog.All)
        {
            var v = a.Compute(_data);
            rows.Add(Row(a.Name, v, a.ByteCount,
                $"Poly 0x{a.Poly.ToString("X" + a.ByteCount * 2)}  Init 0x{a.Init.ToString("X" + a.ByteCount * 2)}  RefIn {(a.RefIn ? "是" : "否")}  RefOut {(a.RefOut ? "是" : "否")}  XorOut 0x{a.XorOut.ToString("X" + a.ByteCount * 2)}"));
        }
        rows.Add(Row("累加和 Sum8", SimpleChecksum.Sum8(_data), 1, "所有字节相加取低 8 位"));
        rows.Add(Row("累加和 Sum16", SimpleChecksum.Sum16(_data), 2, "所有字节相加取低 16 位"));
        rows.Add(Row("累加和取反", SimpleChecksum.Sum8Inverted(_data), 1, "Sum8 按位取反"));
        rows.Add(Row("LRC（Modbus ASCII）", SimpleChecksum.Lrc(_data), 1, "Sum8 取补码"));
        rows.Add(Row("异或 XOR8 (BCC)", SimpleChecksum.Xor8(_data), 1, "所有字节异或"));
        ResultList.ItemsSource = rows;
    }

    void Custom_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || CustomOut == null) return;
        int w = Ui.Value(WidthBox, 16);
        if (!Ui.TryParseInt(PolyBox.Text, out var poly) || !Ui.TryParseInt(InitBox.Text, out var init) || !Ui.TryParseInt(XorBox.Text, out var xor))
        {
            CustomOut.Text = "参数格式错误";
            CustomCheck.Text = "";
            return;
        }
        uint mask = w == 32 ? 0xFFFFFFFF : (1u << w) - 1;
        var alg = new CrcAlgorithm("自定义", w, (uint)poly & mask, (uint)init & mask, RefInBox.IsChecked == true, RefOutBox.IsChecked == true, (uint)xor & mask, 0);
        CustomOut.Text = Hex(alg.Compute(_data), alg.ByteCount);
        var check = alg.Compute("123456789"u8);
        var match = CrcCatalog.All.FirstOrDefault(a => a.Width == alg.Width && a.Poly == alg.Poly && a.Init == alg.Init && a.RefIn == alg.RefIn && a.RefOut == alg.RefOut && a.XorOut == alg.XorOut);
        CustomCheck.Text = $"校验值（\"123456789\"）= {Hex(check, alg.ByteCount)}" + (match != null ? $"，等同于 {match.Name}" : "");
    }
}
