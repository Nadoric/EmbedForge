using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EmbedForge;
using EmbedForge.Views;
using EmbedForge.Views.Tools;

// 不调用 Show()，不会弹出任何窗口。
// 1) 实例化所有页面并完成布局；
// 2) 导航测试：对工具箱列表、左侧导航、STM32 模式切换逐项做命中测试（中心点必须命中该项本身，
//    没有被遮挡/鼠标穿透），再分别通过代码选择与 UI 自动化（SelectionItemPattern.Select）切换，
//    断言显示的内容确实变成了对应页面。
internal static class Program
{
    static int _pass, _fail;

    static void Ok(string name) { Console.WriteLine($"  ✔ {name}"); _pass++; }
    static void Bad(string name, string why) { Console.WriteLine($"  ✘ {name}：{why}"); _fail++; }

    static void Check(string name, Func<FrameworkElement> make)
    {
        try
        {
            Layout(make());
            Ok(name);
        }
        catch (Exception ex)
        {
            Bad(name, $"{ex.GetType().Name}: {ex.Message}" + (ex.InnerException != null ? " / " + ex.InnerException.Message : ""));
        }
    }

    static void Layout(FrameworkElement el)
    {
        el.Measure(new Size(1280, 800));
        el.Arrange(new Rect(0, 0, 1280, 800));
        el.UpdateLayout();
    }

    static T Find<T>(FrameworkElement root, string name) where T : class =>
        root.FindName(name) as T ?? throw new InvalidOperationException($"找不到元素 {name}");

    /// <summary>元素中心点的命中测试结果是否落在 target 内部（未被遮挡、未设为鼠标穿透）。</summary>
    static string? HitTestCenter(FrameworkElement root, FrameworkElement target)
    {
        if (!target.IsEnabled) return "控件被禁用";
        if (!target.IsHitTestVisible) return "IsHitTestVisible=False";
        if (target.ActualWidth <= 0 || target.ActualHeight <= 0) return "尺寸为 0（未显示）";
        var p = target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2), root);
        var hit = VisualTreeHelper.HitTest(root, p)?.VisualHit as DependencyObject;
        if (hit == null) return $"中心点 {p} 没有命中任何元素（鼠标穿透）";
        for (var d = hit; d != null; d = VisualTreeHelper.GetParent(d))
            if (d == target) return null;
        return $"中心点被 {hit.GetType().Name} 遮挡";
    }

    static void UiaSelect(UIElement item)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(item) ?? throw new InvalidOperationException("没有自动化对等体");
        var sel = peer.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider
                  ?? throw new InvalidOperationException("不支持 SelectionItemPattern");
        sel.Select();
    }

    /// <summary>与屏幕阅读器/自动化工具相同的路径：ListBox 的自动化对等体 → 子项 → SelectionItemPattern.Select。</summary>
    static void UiaSelectListItem(ListBox list, int index)
    {
        var lp = UIElementAutomationPeer.CreatePeerForElement(list) ?? throw new InvalidOperationException("ListBox 没有自动化对等体");
        var child = lp.GetChildren()?.OfType<ItemAutomationPeer>().FirstOrDefault(c => ReferenceEquals(c.Item, list.Items[index]))
                    ?? throw new InvalidOperationException("自动化树中找不到该项");
        var sel = child.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider
                  ?? throw new InvalidOperationException("不支持 SelectionItemPattern");
        sel.Select();
    }

    static void Dispatch() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);

    // ───── 工具箱 ─────
    static void TestToolbox()
    {
        var view = new ToolsView();
        Layout(view);
        var list = Find<ListBox>(view, "ToolList");
        var host = Find<ContentControl>(view, "Host");
        var expected = new[] { typeof(ConvertTool), typeof(CrcTool), typeof(HexFileTool), typeof(FloatTool), typeof(BaudTool), typeof(ResistorTool), typeof(AsciiTool), typeof(ModbusTool) };
        if (list.Items.Count != expected.Length) { Bad("工具箱：工具数量", $"{list.Items.Count} ≠ {expected.Length}"); return; }

        // 命中测试：每一项都必须可以被鼠标点到
        for (int i = 0; i < list.Items.Count; i++)
        {
            var item = list.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem;
            var why = item == null ? "未生成列表项" : HitTestCenter(view, item);
            if (why == null) Ok($"工具箱：第 {i + 1} 项可点击"); else Bad($"工具箱：第 {i + 1} 项可点击", why);
        }

        // 两种切换方式，各走一圈（含往回切换，覆盖“已创建过的工具再次选中”）
        foreach (var (mode, select) in new (string, Action<int>)[]
        {
            ("代码选择", i => list.SelectedIndex = i),
            ("UI 自动化", i => UiaSelectListItem(list, i)),
        })
        {
            list.SelectedIndex = 0; Dispatch(); Layout(view);   // 每轮从第 1 项开始，保证每一步都是真正的切换
            var order = Enumerable.Range(1, expected.Length - 1).Concat(new[] { 0, 3, 1 }).ToList();
            foreach (int i in order)
            {
                var before = host.Content;
                try { select(i); Dispatch(); Layout(view); }
                catch (Exception ex) { Bad($"工具箱（{mode}）切换到第 {i + 1} 项", ex.Message); continue; }
                var now = host.Content;
                if (list.SelectedIndex != i) Bad($"工具箱（{mode}）切换到第 {i + 1} 项", $"SelectedIndex 仍为 {list.SelectedIndex}");
                else if (now?.GetType() != expected[i]) Bad($"工具箱（{mode}）切换到第 {i + 1} 项", $"显示的是 {now?.GetType().Name ?? "空"}，应为 {expected[i].Name}");
                else if (ReferenceEquals(before, now)) Bad($"工具箱（{mode}）切换到第 {i + 1} 项", "内容没有变化");
                else Ok($"工具箱（{mode}）切换到 {expected[i].Name}");
            }
        }
    }

    // ───── 左侧导航 ─────
    static void TestMainNav()
    {
        var w = new MainWindow();
        var root = (FrameworkElement)w.Content;
        Layout(root);
        var host = Find<ContentControl>(w, "Host");
        var navs = new (string Name, Type View)[]
        {
            ("NavStc", typeof(StcView)), ("NavStm32", typeof(Stm32View)), ("NavTools", typeof(ToolsView)),
            ("NavSettings", typeof(AboutView)), ("NavSerial", typeof(SerialView)), ("NavTools", typeof(ToolsView)),
        };
        foreach (var (name, _) in navs.Distinct())
        {
            var why = HitTestCenter(root, Find<RadioButton>(w, name));
            if (why == null) Ok($"左侧导航：{name} 可点击"); else Bad($"左侧导航：{name} 可点击", why);
        }
        foreach (var (name, type) in navs)
        {
            try { UiaSelect(Find<RadioButton>(w, name)); Dispatch(); Layout(root); }
            catch (Exception ex) { Bad($"左侧导航：{name}", ex.Message); continue; }
            if (host.Content?.GetType() == type) Ok($"左侧导航：{name} → {type.Name}");
            else Bad($"左侧导航：{name}", $"显示的是 {host.Content?.GetType().Name ?? "空"}");
        }
        // 主题按钮
        var theme = Find<Button>(w, "ThemeButton");
        var why2 = HitTestCenter(root, theme);
        if (why2 == null) Ok("左侧导航：主题按钮可点击"); else Bad("左侧导航：主题按钮可点击", why2);
        bool dark = App.IsDark;
        theme.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        if (App.IsDark != dark) Ok("主题按钮切换主题"); else Bad("主题按钮切换主题", "主题未变化");
        theme.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    // ───── STM32 模式切换 ─────
    static void TestStm32Mode()
    {
        var v = new Stm32View();
        Layout(v);
        var serial = Find<RadioButton>(v, "ModeSerial");
        var swd = Find<RadioButton>(v, "ModeSwd");
        var serialCard = Find<FrameworkElement>(v, "SerialCard");
        var swdCard = Find<FrameworkElement>(v, "SwdCard");
        foreach (var rb in new[] { serial, swd })
        {
            var why = HitTestCenter(v, rb);
            if (why == null) Ok($"STM32 模式：{rb.Content} 可点击"); else Bad($"STM32 模式：{rb.Content} 可点击", why);
        }
        UiaSelect(swd); Layout(v);
        if (swdCard.Visibility == Visibility.Visible && serialCard.Visibility != Visibility.Visible) Ok("STM32 模式：切换到 ST-Link");
        else Bad("STM32 模式：切换到 ST-Link", "卡片未切换");
        UiaSelect(serial); Layout(v);
        if (serialCard.Visibility == Visibility.Visible && swdCard.Visibility != Visibility.Visible) Ok("STM32 模式：切换回串口 ISP");
        else Bad("STM32 模式：切换回串口 ISP", "卡片未切换");
    }

    // ───── 关于页主题切换 ─────
    static void TestAboutTheme()
    {
        var v = new AboutView();
        Layout(v);
        var light = Find<RadioButton>(v, "LightTheme");
        var dark = Find<RadioButton>(v, "DarkTheme");
        var why = HitTestCenter(v, light);
        if (why == null) Ok("关于：主题切换可点击"); else Bad("关于：主题切换可点击", why);
        UiaSelect(light);
        bool l = !App.IsDark;
        UiaSelect(dark);
        if (l && App.IsDark) Ok("关于：深色/浅色切换"); else Bad("关于：深色/浅色切换", "主题未变化");
    }

    static void Run(string title, Action a)
    {
        try { a(); }
        catch (Exception ex) { Bad(title, $"{ex.GetType().Name}: {ex.Message}"); }
    }

    [STAThread]
    static int Main()
    {
        var app = new App();
        app.InitializeComponent();
        EmbedForge.Core.Serial.TextEncodings.EnsureRegistered();

        foreach (var theme in new[] { "Dark", "Light" })
        {
            App.ApplyTheme(theme);
            Console.WriteLine($"── 主题：{theme} · 页面加载");
            Check("串口调试", () => new SerialView());
            Check("STC 烧录", () => new StcView());
            Check("STM32 烧录", () => new Stm32View());
            Check("工具箱", () => new ToolsView());
            Check("关于", () => new AboutView());
            Check("进制/文本转换", () => new ConvertTool());
            Check("CRC 计算", () => new CrcTool());
            Check("HEX 文件工具", () => new HexFileTool());
            Check("浮点数转换", () => new FloatTool());
            Check("51 波特率", () => new BaudTool());
            Check("电阻计算", () => new ResistorTool());
            Check("ASCII 码表", () => new AsciiTool());
            Check("Modbus RTU", () => new ModbusTool());
            Check("主窗口（不显示）", () => (FrameworkElement)new MainWindow().Content);

            Console.WriteLine($"── 主题：{theme} · 导航");
            Run("工具箱切换", TestToolbox);
            Run("左侧导航", TestMainNav);
            Run("STM32 模式", TestStm32Mode);
            Run("关于页主题", TestAboutTheme);
            App.ApplyTheme(theme);
        }
        Console.WriteLine($"\n结果：{_pass} 通过，{_fail} 失败");
        return _fail == 0 ? 0 : 1;
    }
}
