using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using EmbedForge.Core.Tools;

namespace EmbedForge.Views.Tools;

public sealed record KeyValue(string Key, string Value);

public partial class FloatTool : UserControl
{
    static readonly (Ieee754.ByteOrder Order, string Name)[] Orders =
    {
        (Ieee754.ByteOrder.ABCD, "ABCD 大端"),
        (Ieee754.ByteOrder.DCBA, "DCBA 小端（x86/ARM 内存）"),
        (Ieee754.ByteOrder.BADC, "BADC 字内交换"),
        (Ieee754.ByteOrder.CDAB, "CDAB 字交换"),
    };

    readonly TextBox[,] _cells = new TextBox[4, 2];

    public FloatTool()
    {
        InitializeComponent();
        BuildGrid();
        ValueBox.Text = "3.1415926";
        BytesBox.Text = "40 49 0F DB";
    }

    void BuildGrid()
    {
        FloatGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddText("字节序", 0, 0, true);
        AddText("float（4 字节）", 0, 1, true);
        AddText("double（8 字节）", 0, 2, true);
        for (int i = 0; i < Orders.Length; i++)
        {
            FloatGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            AddText(Orders[i].Name, i + 1, 0, false);
            for (int k = 0; k < 2; k++)
            {
                var tb = new TextBox { Style = (Style)FindResource("ReadOnlyMono"), Margin = new Thickness(0, 0, 12, 0) };
                Grid.SetRow(tb, i + 1); Grid.SetColumn(tb, k + 1);
                FloatGrid.Children.Add(tb);
                _cells[i, k] = tb;
            }
        }
    }

    void AddText(string text, int row, int col, bool header)
    {
        var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, header ? 6 : 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, header ? "Fg.Dim" : "Fg.Main");
        Grid.SetRow(t, row); Grid.SetColumn(t, col);
        FloatGrid.Children.Add(t);
    }

    static bool TryParseDouble(string s, out double v)
    {
        s = s.Trim();
        if (s.Equals("nan", StringComparison.OrdinalIgnoreCase)) { v = double.NaN; return true; }
        if (s is "inf" or "Infinity" or "+inf" or "∞") { v = double.PositiveInfinity; return true; }
        if (s is "-inf" or "-Infinity" or "-∞") { v = double.NegativeInfinity; return true; }
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    void Value_Changed(object sender, TextChangedEventArgs e)
    {
        if (!TryParseDouble(ValueBox.Text, out var d))
        {
            ValueStatus.Text = "请输入有效的数字";
            foreach (var c in _cells) c.Text = "";
            Describe.Text = Precision.Text = "";
            return;
        }
        ValueStatus.Text = "";
        float f = (float)d;
        for (int i = 0; i < Orders.Length; i++)
        {
            _cells[i, 0].Text = HexCodec.Format(Ieee754.FloatToBytes(f, Orders[i].Order));
            _cells[i, 1].Text = HexCodec.Format(Ieee754.DoubleToBytes(d, Orders[i].Order));
        }
        Describe.Text = "float 结构：" + Ieee754.Describe(f);
        Precision.Text = double.IsFinite(d) && (double)f != d
            ? $"float 实际存储值 {((double)f).ToString("R", CultureInfo.InvariantCulture)}，误差 {Math.Abs((double)f - d):G3}"
            : "float 可精确表示该值";
    }

    void Bytes_Changed(object sender, TextChangedEventArgs e)
    {
        if (!HexCodec.TryParse(BytesBox.Text, out var b, out var err))
        {
            BytesStatus.Text = "HEX 格式错误：" + err;
            DecodeList.ItemsSource = null;
            return;
        }
        if (b.Length != 4 && b.Length != 8)
        {
            BytesStatus.Text = $"需要 4 或 8 个字节（当前 {b.Length} 个）";
            DecodeList.ItemsSource = null;
            return;
        }
        BytesStatus.Text = b.Length == 4 ? "按 float 解析" : "按 double 解析";
        var rows = new List<KeyValue>();
        foreach (var (order, name) in Orders)
        {
            string v = b.Length == 4
                ? ((double)Ieee754.BytesToFloat(b, order)).ToString("G9", CultureInfo.InvariantCulture)
                : Ieee754.BytesToDouble(b, order).ToString("G17", CultureInfo.InvariantCulture);
            rows.Add(new KeyValue(name, v));
        }
        if (b.Length == 4)
        {
            rows.Add(new KeyValue("int32（大端 / 小端）", $"{BitConverter.ToInt32(b.Reverse().ToArray())} / {BitConverter.ToInt32(b)}"));
            rows.Add(new KeyValue("uint32（大端 / 小端）", $"{BitConverter.ToUInt32(b.Reverse().ToArray())} / {BitConverter.ToUInt32(b)}"));
        }
        DecodeList.ItemsSource = rows;
    }
}
