using System.Globalization;
using System.Text;

namespace EmbedForge.Core.Hex;

/// <summary>一段连续的数据。</summary>
public sealed record HexSegment(uint Address, byte[] Data)
{
    public uint End => Address + (uint)Data.Length;
}

/// <summary>Intel HEX 文件解析结果（支持 00/01/02/03/04/05 记录）。</summary>
public sealed class HexImage
{
    public List<HexSegment> Segments { get; } = new();
    public uint? StartAddress { get; set; }   // 03 或 05 记录
    public bool HasLinearAddress { get; set; } // 出现过 04 记录
    public int RecordCount { get; set; }

    public uint MinAddress => Segments.Count == 0 ? 0 : Segments.Min(s => s.Address);
    public uint MaxAddress => Segments.Count == 0 ? 0 : Segments.Max(s => s.End);
    public long DataBytes => Segments.Sum(s => (long)s.Data.Length);

    /// <summary>
    /// 转成从 <paramref name="baseAddress"/> 开始的连续二进制，空隙用 <paramref name="fill"/> 填充。
    /// baseAddress 为 null 时从最低地址开始。
    /// </summary>
    public byte[] ToBinary(uint? baseAddress = null, byte fill = 0xFF, long maxSize = 64L * 1024 * 1024)
    {
        if (Segments.Count == 0) return Array.Empty<byte>();
        uint start = baseAddress ?? MinAddress;
        uint end = MaxAddress;
        if (end <= start) return Array.Empty<byte>();
        long size = (long)end - start;
        if (size > maxSize) throw new InvalidDataException($"地址跨度过大（{size} 字节），请检查起始地址是否正确");
        var buf = new byte[size];
        if (fill != 0) Array.Fill(buf, fill);
        foreach (var s in Segments)
        {
            if (s.End <= start) continue;
            int srcOff = s.Address < start ? (int)(start - s.Address) : 0;
            long dst = (long)s.Address + srcOff - start;
            Array.Copy(s.Data, srcOff, buf, dst, s.Data.Length - srcOff);
        }
        return buf;
    }
}

public static class IntelHex
{
    public static HexImage ParseFile(string path) => Parse(File.ReadAllText(path, Encoding.ASCII));

    public static HexImage Parse(string text)
    {
        var img = new HexImage();
        uint upper = 0;           // 04 记录的高 16 位，或 02 记录的段地址*16
        bool eof = false;
        int lineNo = 0;
        // 先收集 (地址, 字节) 片段，最后合并相邻片段
        var raw = new List<HexSegment>();
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            lineNo++;
            line = line.Trim();
            if (line.Length == 0) continue;
            if (eof) continue;
            if (line[0] != ':') throw new InvalidDataException($"第 {lineNo} 行：缺少起始冒号");
            if (line.Length < 11 || (line.Length - 1) % 2 != 0) throw new InvalidDataException($"第 {lineNo} 行：长度不正确");
            var bytes = new byte[(line.Length - 1) / 2];
            for (int i = 0; i < bytes.Length; i++)
                if (!byte.TryParse(line.AsSpan(1 + i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
                    throw new InvalidDataException($"第 {lineNo} 行：含有非十六进制字符");
            int len = bytes[0];
            if (bytes.Length != len + 5) throw new InvalidDataException($"第 {lineNo} 行：数据长度字段与实际不符");
            byte sum = 0;
            foreach (var b in bytes) sum += b;
            if (sum != 0) throw new InvalidDataException($"第 {lineNo} 行：校验和错误");
            ushort addr = (ushort)((bytes[1] << 8) | bytes[2]);
            byte type = bytes[3];
            img.RecordCount++;
            switch (type)
            {
                case 0x00:
                    {
                        var data = new byte[len];
                        Array.Copy(bytes, 4, data, 0, len);
                        raw.Add(new HexSegment(upper + addr, data));
                        break;
                    }
                case 0x01: eof = true; break;
                case 0x02: upper = (uint)(((bytes[4] << 8) | bytes[5]) << 4); break;
                case 0x03: img.StartAddress = (uint)((((bytes[4] << 8) | bytes[5]) << 4) + ((bytes[6] << 8) | bytes[7])); break;
                case 0x04: upper = (uint)(((bytes[4] << 8) | bytes[5]) << 16); img.HasLinearAddress = true; break;
                case 0x05: img.StartAddress = (uint)((bytes[4] << 24) | (bytes[5] << 16) | (bytes[6] << 8) | bytes[7]); break;
                default: throw new InvalidDataException($"第 {lineNo} 行：未知记录类型 {type:X2}");
            }
        }
        raw.Sort((a, b) => a.Address.CompareTo(b.Address));
        foreach (var seg in raw)
        {
            if (img.Segments.Count > 0)
            {
                var last = img.Segments[^1];
                if (seg.Address < last.End)
                    throw new InvalidDataException($"地址 0x{seg.Address:X8} 处数据重叠");
                if (seg.Address == last.End)
                {
                    var merged = new byte[last.Data.Length + seg.Data.Length];
                    last.Data.CopyTo(merged, 0);
                    seg.Data.CopyTo(merged, last.Data.Length);
                    img.Segments[^1] = new HexSegment(last.Address, merged);
                    continue;
                }
            }
            img.Segments.Add(seg);
        }
        return img;
    }

    /// <summary>把二进制数据写成 Intel HEX 文本（每行 bytesPerLine 字节，自动插入 04 扩展线性地址记录）。</summary>
    public static string FromBinary(ReadOnlySpan<byte> data, uint baseAddress = 0, int bytesPerLine = 16, uint? startAddress = null)
    {
        var sb = new StringBuilder();
        uint curUpper = 0xFFFFFFFF;
        int off = 0;
        while (off < data.Length)
        {
            uint addr = baseAddress + (uint)off;
            uint up = addr >> 16;
            if (up != curUpper)
            {
                if (!(up == 0 && curUpper == 0xFFFFFFFF))
                    WriteRecord(sb, 0, 0x04, new[] { (byte)(up >> 8), (byte)up });
                curUpper = up;
            }
            // 不跨越 64K 边界
            int n = Math.Min(bytesPerLine, data.Length - off);
            uint toBoundary = 0x10000 - (addr & 0xFFFF);
            if (n > toBoundary) n = (int)toBoundary;
            WriteRecord(sb, (ushort)(addr & 0xFFFF), 0x00, data.Slice(off, n).ToArray());
            off += n;
        }
        if (startAddress is uint sa)
            WriteRecord(sb, 0, 0x05, new[] { (byte)(sa >> 24), (byte)(sa >> 16), (byte)(sa >> 8), (byte)sa });
        sb.Append(":00000001FF\r\n");
        return sb.ToString();
    }

    static void WriteRecord(StringBuilder sb, ushort addr, byte type, byte[] data)
    {
        byte sum = (byte)(data.Length + (addr >> 8) + (addr & 0xFF) + type);
        sb.Append(':').Append(data.Length.ToString("X2")).Append(addr.ToString("X4")).Append(type.ToString("X2"));
        foreach (var b in data) { sb.Append(b.ToString("X2")); sum += b; }
        sb.Append(((byte)(-sum)).ToString("X2")).Append("\r\n");
    }
}

/// <summary>按扩展名加载烧录用固件文件。</summary>
public static class FirmwareLoader
{
    public sealed record Firmware(string Path, bool IsHex, HexImage? Hex, byte[] Binary, uint BaseAddress)
    {
        public string Summary => IsHex
            ? $"Intel HEX，{Hex!.Segments.Count} 段，数据 {Hex.DataBytes} 字节，地址 0x{Hex.MinAddress:X8}–0x{Hex.MaxAddress - 1:X8}"
            : $"二进制，{Binary.Length} 字节，烧录地址 0x{BaseAddress:X8}";
    }

    public static bool IsHexPath(string path)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return ext is ".hex" or ".ihx" or ".ihex";
    }

    /// <param name="binBase">bin 文件的烧录地址；hex 文件忽略此参数。</param>
    /// <param name="hexBase">hex 文件转连续镜像时的起始地址（null 表示从最低地址开始）。</param>
    public static Firmware Load(string path, uint binBase, uint? hexBase)
    {
        if (IsHexPath(path))
        {
            var img = IntelHex.ParseFile(path);
            if (img.Segments.Count == 0) throw new InvalidDataException("HEX 文件中没有数据记录");
            uint b = hexBase ?? img.MinAddress;
            if (img.MinAddress < b) b = img.MinAddress;
            return new Firmware(path, true, img, img.ToBinary(b), b);
        }
        var bin = File.ReadAllBytes(path);
        if (bin.Length == 0) throw new InvalidDataException("文件为空");
        return new Firmware(path, false, null, bin, binBase);
    }
}
