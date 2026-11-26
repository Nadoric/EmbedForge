using System.Windows.Controls;
using EmbedForge.Views.Tools;

namespace EmbedForge.Views;

public partial class ToolsView : UserControl
{
    /// <summary>
    /// 工具列表项。注意必须是引用相等的 class，不能用 record：
    /// record 的 Equals/GetHashCode 包含可变的 Instance 属性，创建工具页后哈希值改变，
    /// ListBox（Selector）内部按哈希登记的“已选中项”就再也找不到，导致之后无法切换选择。
    /// </summary>
    public sealed class ToolEntry(string icon, string name, string desc, Func<UserControl> factory)
    {
        public string Icon { get; } = icon;
        public string Name { get; } = name;
        public string Desc { get; } = desc;
        public UserControl? Instance { get; private set; }
        public UserControl GetView() => Instance ??= factory();
    }

    readonly List<ToolEntry> _tools = new()
    {
        new("\uE8EF", "计算器", "四则运算与括号", () => new CalculatorTool()),
        new("\uE8EF", "进制 / 文本转换", "HEX ↔ 字符串，进制换算", () => new ConvertTool()),
        new("\uE9D5", "CRC / 校验计算", "CRC8/16/32、累加和、异或", () => new CrcTool()),
        new("\uE7C3", "HEX 文件工具", "Intel HEX ↔ BIN，查看内容", () => new HexFileTool()),
        new("\uE9F9", "浮点数转换", "float/double ↔ IEEE754", () => new FloatTool()),
        new("\uE916", "51 波特率/定时器", "计算重装值并生成代码", () => new BaudTool()),
        new("\uE945", "电阻计算", "色环电阻、LED 限流电阻", () => new ResistorTool()),
        new("\uE8D2", "ASCII 码表", "0~127 字符与控制码", () => new AsciiTool()),
        new("\uE968", "Modbus RTU", "生成与解析 RTU 帧", () => new ModbusTool()),
    };

    public ToolsView()
    {
        InitializeComponent();
        ToolList.ItemsSource = _tools;
        ToolList.SelectedIndex = 0;
    }

    void ToolList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ToolList.SelectedItem is not ToolEntry t) return;
        Host.Content = t.GetView();
        Scroller.ScrollToTop();
    }
}
