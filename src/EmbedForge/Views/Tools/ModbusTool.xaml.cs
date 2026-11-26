using System.Windows;
using System.Windows.Controls;
using EmbedForge.Core.Tools;
using EmbedForge.Services;

namespace EmbedForge.Views.Tools;

public partial class ModbusTool : UserControl
{
    bool _ready;

    public ModbusTool()
    {
        InitializeComponent();
        Ui.Fill(FcBox, ModbusRtu.Functions.Select(f => new Choice<byte>(f.Name, f.Code)), (byte)3);
        _ready = true;
        Build(this, new RoutedEventArgs());
        ParseIn.Text = HexCodec.Format(ModbusRtu.WithCrc(new byte[] { 0x01, 0x03, 0x14 }.Concat(Enumerable.Range(1, 10).SelectMany(i => new[] { (byte)0, (byte)i }))));
    }

    void Build(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        byte fc = Ui.Value(FcBox, (byte)3);
        bool read = fc is 1 or 2 or 3 or 4;
        CountLabel.Visibility = CountBox.Visibility = read ? Visibility.Visible : Visibility.Collapsed;
        ValuesPanel.Visibility = read ? Visibility.Collapsed : Visibility.Visible;
        ValuesLabel.Text = fc switch
        {
            5 => "写入值：1/ON 或 0/OFF",
            6 => "写入值：十进制或 0x 十六进制（0~65535）",
            0x0F => "线圈状态：用空格或逗号分隔的 0/1，例如 1 0 1 1",
            _ => "寄存器值：用空格或逗号分隔，例如 100 0x200 -1",
        };
        try
        {
            if (!Ui.TryParseInt(SlaveBox.Text, out var slave) || slave < 0 || slave > 247) throw new ArgumentException("从站地址应为 0~247");
            if (!Ui.TryParseInt(AddrBox.Text, out var addr) || addr < 0 || addr > 0xFFFF) throw new ArgumentException("地址应为 0~65535");
            byte[] frame;
            if (read)
            {
                if (!Ui.TryParseInt(CountBox.Text, out var cnt) || cnt < 0 || cnt > 0xFFFF) throw new ArgumentException("数量格式错误");
                frame = ModbusRtu.BuildRead((byte)slave, fc, (ushort)addr, (ushort)cnt);
            }
            else
            {
                var parts = ValuesBox.Text.Split(new[] { ' ', ',', '，', ';' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) throw new ArgumentException("请输入写入值");
                if (fc == 5)
                {
                    var p = parts[0].ToUpperInvariant();
                    bool on = p is "1" or "ON" or "TRUE" or "0xFF00" or "FF00";
                    frame = ModbusRtu.BuildWriteCoil((byte)slave, (ushort)addr, on);
                }
                else if (fc == 6)
                    frame = ModbusRtu.BuildWriteRegister((byte)slave, (ushort)addr, ParseReg(parts[0]));
                else if (fc == 0x0F)
                    frame = ModbusRtu.BuildWriteCoils((byte)slave, (ushort)addr, parts.Select(x => x is "1" or "on" or "ON").ToList());
                else
                    frame = ModbusRtu.BuildWriteRegisters((byte)slave, (ushort)addr, parts.Select(ParseReg).ToList());
            }
            FrameBox.Text = HexCodec.Format(frame);
            BuildStatus.Text = $"{frame.Length} 字节，CRC16 = {frame[^2]:X2} {frame[^1]:X2}（低字节在前）";
        }
        catch (Exception ex)
        {
            FrameBox.Text = "";
            BuildStatus.Text = ex.Message;
        }
    }

    static ushort ParseReg(string s)
    {
        if (!Ui.TryParseInt(s, out var v) || v < short.MinValue || v > 0xFFFF) throw new ArgumentException($"无效的寄存器值：{s}");
        return (ushort)(v & 0xFFFF);
    }

    void CopyFrame_Click(object sender, RoutedEventArgs e) { try { if (FrameBox.Text.Length > 0) Clipboard.SetText(FrameBox.Text); } catch { } }

    void ToParse_Click(object sender, RoutedEventArgs e)
    {
        ParseIn.Text = FrameBox.Text;
        ReqKind.IsChecked = true;
    }

    void Parse(object sender, RoutedEventArgs e)
    {
        if (!_ready || ParseOut == null) return;
        if (string.IsNullOrWhiteSpace(ParseIn.Text)) { ParseOut.Text = ""; return; }
        if (!HexCodec.TryParse(ParseIn.Text, out var b, out var err)) { ParseOut.Text = "HEX 格式错误：" + err; return; }
        bool? kind = ReqKind.IsChecked == true ? false : RespKind.IsChecked == true ? true : null;
        ParseOut.Text = ModbusRtu.Parse(b, kind);
    }
}
