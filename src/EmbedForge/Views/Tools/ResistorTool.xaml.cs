using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using EmbedForge.Core.Tools;
using C = EmbedForge.Core.Tools.Electronics;

namespace EmbedForge.Views.Tools;

public sealed record BandItem(C.ColorBand Band, string Text, string Hex);

public partial class ResistorTool : UserControl
{
    readonly List<ComboBox> _combos = new();
    bool _ready;

    public ResistorTool()
    {
        InitializeComponent();
        VfBox.ItemsSource = new[] { "1.8（红）", "2.0（黄/橙）", "2.2（绿 普亮）", "3.0（白/蓝/绿 高亮）", "3.2" };
        VfBox.Text = "2.0";
        VfBox.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Led_Changed(this, null!)));
        _ready = true;
        BuildCombos();
        Led_Changed(this, null!);
    }

    void Bands_Changed(object sender, RoutedEventArgs e) { if (_ready) BuildCombos(); }

    bool FiveBand => Five.IsChecked == true;

    void BuildCombos()
    {
        ComboPanel.Children.Clear();
        _combos.Clear();
        int digits = FiveBand ? 3 : 2;
        string[] labels = FiveBand ? new[] { "第1环", "第2环", "第3环", "倍率", "误差" } : new[] { "第1环", "第2环", "倍率", "误差" };
        int[] defaults = FiveBand ? new[] { 1, 0, 0, 1, 1 } : new[] { 1, 0, 3, 10 }; // 10kΩ
        for (int i = 0; i < labels.Length; i++)
        {
            IEnumerable<C.ColorBand> list = i < digits ? C.Colors.Where(c => c.Digit != null)
                : i == digits ? C.Colors.Where(c => c.Multiplier != null)
                : C.Colors.Where(c => c.Tolerance != null);
            int idx = i;
            var items = list.Select(c => new BandItem(c, c.Name + " " + (idx < digits ? $"{c.Digit}" : idx == digits ? "×" + FormatMul(c.Multiplier!.Value) : $"±{c.Tolerance}%"), c.Hex)).ToList();
            var cb = new ComboBox { Width = 120, Margin = new Thickness(0, 0, 12, 8), ItemsSource = items, ItemTemplate = SwatchTemplate() };
            var def = C.Colors[defaults[i]];
            cb.SelectedItem = items.FirstOrDefault(b => b.Band == def) ?? items[0];
            cb.SelectionChanged += (_, _) => Update();
            var sp = new StackPanel();
            var label = new TextBlock { Text = labels[i], Margin = new Thickness(0, 0, 0, 4) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Dim");
            sp.Children.Add(label);
            sp.Children.Add(cb);
            ComboPanel.Children.Add(sp);
            _combos.Add(cb);
        }
        Update();
    }

    static string FormatMul(double m) => m switch
    {
        >= 1e9 => $"{m / 1e9:G}G",
        >= 1e6 => $"{m / 1e6:G}M",
        >= 1e3 => $"{m / 1e3:G}k",
        _ => m.ToString("G", CultureInfo.InvariantCulture),
    };

    static DataTemplate SwatchTemplate()
    {
        var f = new FrameworkElementFactory(typeof(StackPanel));
        f.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var r = new FrameworkElementFactory(typeof(Rectangle));
        r.SetValue(WidthProperty, 14.0);
        r.SetValue(HeightProperty, 14.0);
        r.SetValue(Rectangle.RadiusXProperty, 3.0);
        r.SetValue(Rectangle.RadiusYProperty, 3.0);
        r.SetValue(Shape.StrokeProperty, Brushes.Gray);
        r.SetValue(Shape.StrokeThicknessProperty, 0.5);
        r.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
        r.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Hex"));
        f.AppendChild(r);
        var t = new FrameworkElementFactory(typeof(TextBlock));
        t.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text"));
        f.AppendChild(t);
        return new DataTemplate { VisualTree = f };
    }

    void Update()
    {
        if (_combos.Any(c => c.SelectedItem == null)) return;
        int digits = FiveBand ? 3 : 2;
        var bands = _combos.Select(c => ((BandItem)c.SelectedItem).Band).ToList();
        BandPanel.Children.Clear();
        for (int i = 0; i < bands.Count; i++)
        {
            var rect = new Rectangle
            {
                Width = 14, Height = 56,
                Fill = (Brush)new BrushConverter().ConvertFromString(bands[i].Hex)!,
                Margin = new Thickness(i == bands.Count - 1 ? 34 : 0, 0, 12, 0),
            };
            BandPanel.Children.Add(rect);
        }
        try
        {
            var (ohms, tol) = C.Resistor(bands.Take(digits).ToList(), bands[digits], bands[digits + 1]);
            ResultText.Text = C.FormatOhms(ohms) + (tol is double t ? $"  ±{t}%" : "");
            RangeText.Text = tol is double t2 ? $"范围 {C.FormatOhms(ohms * (1 - t2 / 100))} ~ {C.FormatOhms(ohms * (1 + t2 / 100))}" : "";
        }
        catch (Exception ex) { ResultText.Text = ex.Message; RangeText.Text = ""; }
    }

    static bool Num(string s, out double v)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"^\s*([0-9]*\.?[0-9]+)");
        v = 0;
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    void Led_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready || LedResult == null) return;
        if (!Num(VccBox.Text, out var vcc) || !Num(VfBox.Text, out var vf) || !Num(MaBox.Text, out var ma) || !int.TryParse(CountBox.Text, out var n) || n < 1)
        {
            LedResult.Text = "请输入有效的参数";
            return;
        }
        var r = C.Led(vcc, vf, ma, n);
        LedResult.Text = r.Ok
            ? $"理论阻值 {C.FormatOhms(r.Ohms)}　→　选用 E24 标准值 {C.FormatOhms(r.E24Ohms)}\n实际电流 {r.ActualMa:0.##} mA　电阻功耗 {r.PowerW * 1000:0.#} mW　{r.Message}"
            : r.Message;
    }
}
