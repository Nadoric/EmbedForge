using System.IO;
using System.Windows;
using System.Windows.Controls;
using EmbedForge.Core.Checksums;
using EmbedForge.Core.Hex;
using EmbedForge.Core.Tools;
using EmbedForge.Services;
using Microsoft.Win32;

namespace EmbedForge.Views.Tools;

public partial class HexFileTool : UserControl
{
    HexImage? _hex;
    byte[]? _bin;     // 连续镜像
    uint _base;
    string? _path;

    public HexFileTool()
    {
        InitializeComponent();
        Ui.Fill(LineBox, new[] { 16, 32 }.Select(n => new Choice<int>(n.ToString(), n)), 16);
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "HEX/BIN 文件 (*.hex;*.ihx;*.bin)|*.hex;*.ihx;*.bin|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog() == true) Load(dlg.FileName);
    }

    void File_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void File_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f) Load(f[0]);
    }

    void Load(string path)
    {
        try
        {
            if (!Ui.TryParseInt(BaseBox.Text, out var b) || b < 0 || b > uint.MaxValue) throw new FormatException("BIN 基地址格式错误");
            _path = path;
            FileBox.Text = path;
            if (FirmwareLoader.IsHexPath(path))
            {
                _hex = IntelHex.ParseFile(path);
                if (_hex.Segments.Count == 0) throw new InvalidDataException("文件中没有数据记录");
                _base = _hex.MinAddress;
                _bin = _hex.ToBinary(_base, Fill());
                InfoText.Text = $"Intel HEX：{_hex.RecordCount} 条记录，{_hex.Segments.Count} 个连续段，数据 {_hex.DataBytes:N0} 字节；" +
                                $"地址 0x{_hex.MinAddress:X8} – 0x{_hex.MaxAddress - 1:X8}" +
                                (_hex.StartAddress is uint s ? $"；入口地址 0x{s:X8}" : "");
                SegList.ItemsSource = _hex.Segments.Take(64).Select(sg => $"0x{sg.Address:X8} – 0x{sg.End - 1:X8}  ({sg.Data.Length:N0} B)").ToList();
            }
            else
            {
                _hex = null;
                _bin = File.ReadAllBytes(path);
                _base = (uint)b;
                InfoText.Text = $"二进制文件：{_bin.Length:N0} 字节，按基地址 0x{_base:X8} 显示";
                SegList.ItemsSource = null;
            }
            var crc = CrcCatalog.Crc32.Compute(_bin);
            InfoText.Text += $"\n连续镜像 {_bin.Length:N0} 字节，CRC-32 = 0x{crc:X8}，Sum16 = 0x{SimpleChecksum.Sum16(_bin):X4}";
            const int maxLines = 8192;
            DumpBox.Text = HexCodec.Dump(_bin, _base, maxLines);
            DumpInfo.Text = _bin.Length > maxLines * 16 ? $"仅预览前 {maxLines * 16 / 1024} KB" : "";
            ToBinButton.IsEnabled = _hex != null;
            ToHexButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            _hex = null; _bin = null;
            ToBinButton.IsEnabled = ToHexButton.IsEnabled = false;
            InfoText.Text = "读取失败：" + ex.Message;
            DumpBox.Clear();
            SegList.ItemsSource = null;
        }
    }

    byte Fill() => Ui.TryParseInt(FillBox.Text, out var f) ? (byte)f : (byte)0xFF;

    void ToBin_Click(object sender, RoutedEventArgs e)
    {
        if (_hex == null || _path == null) return;
        var dlg = new SaveFileDialog { Filter = "二进制文件 (*.bin)|*.bin", FileName = Path.GetFileNameWithoutExtension(_path) + ".bin" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var data = _hex.ToBinary(_hex.MinAddress, Fill());
            File.WriteAllBytes(dlg.FileName, data);
            MainWindow.SetStatus($"已保存 {data.Length:N0} 字节（起始地址 0x{_hex.MinAddress:X8}）到 {dlg.FileName}");
        }
        catch (Exception ex) { Ui.Error("转换失败：" + ex.Message); }
    }

    void ToHex_Click(object sender, RoutedEventArgs e)
    {
        if (_bin == null || _path == null) return;
        uint start = _base;
        if (_hex == null)
        {
            if (!Ui.TryParseInt(BaseBox.Text, out var b) || b < 0 || b > uint.MaxValue) { Ui.Error("BIN 基地址格式错误"); return; }
            start = (uint)b;
        }
        var dlg = new SaveFileDialog { Filter = "Intel HEX (*.hex)|*.hex", FileName = Path.GetFileNameWithoutExtension(_path) + (_hex != null ? "_merged" : "") + ".hex" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, IntelHex.FromBinary(_bin, start, Ui.Value(LineBox, 16), _hex?.StartAddress));
            MainWindow.SetStatus($"已保存 HEX（起始地址 0x{start:X8}）到 {dlg.FileName}");
        }
        catch (Exception ex) { Ui.Error("转换失败：" + ex.Message); }
    }
}
