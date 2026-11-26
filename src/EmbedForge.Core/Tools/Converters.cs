using System.Globalization;
using System.Numerics;
using System.Text;

namespace EmbedForge.Core.Tools;

/// <summary>进制换算。</summary>
public static class NumberBase
{
    /// <summary>
    /// 解析整数，支持 0x/0b/0o 前缀、h/b 后缀、下划线与空格分组、负号。
    /// </summary>
    public static bool TryParse(string s, int defaultRadix, out BigInteger value)
    {
        value = BigInteger.Zero;
        s = s.Trim().Replace("_", "").Replace(" ", "");
        if (s.Length == 0) return false;
        bool neg = false;
        if (s[0] == '-') { neg = true; s = s[1..]; }
        else if (s[0] == '+') s = s[1..];
        int radix = defaultRadix;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { radix = 16; s = s[2..]; }
        else if (s.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) { radix = 2; s = s[2..]; }
        else if (s.StartsWith("0o", StringComparison.OrdinalIgnoreCase)) { radix = 8; s = s[2..]; }
        else if (defaultRadix == 10 && s.EndsWith("h", StringComparison.OrdinalIgnoreCase)) { radix = 16; s = s[..^1]; }
        if (s.Length == 0) return false;
        foreach (char c in s)
        {
            int d = c >= '0' && c <= '9' ? c - '0'
                : c >= 'a' && c <= 'z' ? c - 'a' + 10
                : c >= 'A' && c <= 'Z' ? c - 'A' + 10 : 99;
            if (d >= radix) return false;
            value = value * radix + d;
        }
        if (neg) value = -value;
        return true;
    }

    public static string ToRadix(BigInteger v, int radix, int minDigits = 1)
    {
        if (v.Sign < 0) return "-" + ToRadix(-v, radix, minDigits);
        if (v.IsZero) return new string('0', Math.Max(1, minDigits));
        var sb = new StringBuilder();
        while (!v.IsZero)
        {
            int d = (int)(v % radix);
            sb.Insert(0, (char)(d < 10 ? '0' + d : 'A' + d - 10));
            v /= radix;
        }
        while (sb.Length < minDigits) sb.Insert(0, '0');
        return sb.ToString();
    }

    /// <summary>把值截断/补码到指定位宽后的无符号表示。</summary>
    public static BigInteger ToUnsigned(BigInteger v, int bits)
    {
        var mod = BigInteger.One << bits;
        var r = v % mod;
        if (r.Sign < 0) r += mod;
        return r;
    }

    public static BigInteger ToSigned(BigInteger unsignedValue, int bits)
    {
        var u = ToUnsigned(unsignedValue, bits);
        return u >= (BigInteger.One << (bits - 1)) ? u - (BigInteger.One << bits) : u;
    }

    /// <summary>二进制每 4 位加空格分组。</summary>
    public static string GroupBinary(string bin)
    {
        var sb = new StringBuilder();
        int first = bin.Length % 4;
        for (int i = 0; i < bin.Length; i++)
        {
            if (i > 0 && (i - first) % 4 == 0) sb.Append(' ');
            sb.Append(bin[i]);
        }
        return sb.ToString();
    }
}

/// <summary>IEEE754 浮点与十六进制互转。</summary>
public static class Ieee754
{
    /// <summary>字节序（ABCD = 大端，DCBA = 小端，BADC/CDAB 为 Modbus 常见的字交换）。</summary>
    public enum ByteOrder { ABCD, DCBA, BADC, CDAB }

    public static byte[] FloatToBytes(float f, ByteOrder order) => Reorder(BigEndian(BitConverter.SingleToUInt32Bits(f), 4), order);
    public static byte[] DoubleToBytes(double d, ByteOrder order) => Reorder(BigEndian(BitConverter.DoubleToUInt64Bits(d), 8), order);

    public static float BytesToFloat(byte[] b, ByteOrder order)
    {
        if (b.Length != 4) throw new ArgumentException("单精度需要 4 个字节");
        var be = Unorder(b, order);
        return BitConverter.UInt32BitsToSingle((uint)((be[0] << 24) | (be[1] << 16) | (be[2] << 8) | be[3]));
    }

    public static double BytesToDouble(byte[] b, ByteOrder order)
    {
        if (b.Length != 8) throw new ArgumentException("双精度需要 8 个字节");
        var be = Unorder(b, order);
        ulong v = 0;
        foreach (var x in be) v = (v << 8) | x;
        return BitConverter.UInt64BitsToDouble(v);
    }

    /// <summary>拆分单精度的符号、指数、尾数位。</summary>
    public static (int Sign, int Exponent, uint Mantissa) Decompose(float f)
    {
        uint u = BitConverter.SingleToUInt32Bits(f);
        return ((int)(u >> 31), (int)((u >> 23) & 0xFF), u & 0x7FFFFF);
    }

    static byte[] BigEndian(ulong v, int n)
    {
        var r = new byte[n];
        for (int i = n - 1; i >= 0; i--) { r[i] = (byte)v; v >>= 8; }
        return r;
    }

    static byte[] Reorder(byte[] be, ByteOrder order)
    {
        var r = (byte[])be.Clone();
        switch (order)
        {
            case ByteOrder.DCBA: Array.Reverse(r); break;
            case ByteOrder.BADC: for (int i = 0; i + 1 < r.Length; i += 2) (r[i], r[i + 1]) = (r[i + 1], r[i]); break;
            case ByteOrder.CDAB:
                // 按 16 位字逆序，字内保持大端
                var words = new List<byte[]>();
                for (int i = 0; i < r.Length; i += 2) words.Add(new[] { r[i], r[i + 1] });
                words.Reverse();
                r = words.SelectMany(w => w).ToArray();
                break;
        }
        return r;
    }

    static byte[] Unorder(byte[] b, ByteOrder order)
    {
        // 四种变换都是对合（自逆）的
        return Reorder(b, order);
    }

    public static string Describe(float f)
    {
        var (s, e, m) = Decompose(f);
        string kind = e == 0xFF ? (m == 0 ? "无穷大" : "NaN") : e == 0 ? (m == 0 ? "零" : "非规格化数") : "规格化数";
        return $"符号 {s}　指数 {e}（偏移后 {(e == 0 ? -126 : e - 127)}）　尾数 0x{m:X6}　{kind}";
    }
}

/// <summary>ASCII 码表数据。</summary>
public static class AsciiTable
{
    static readonly string[] Ctrl =
    {
        "NUL 空字符", "SOH 标题开始", "STX 正文开始", "ETX 正文结束", "EOT 传输结束", "ENQ 询问", "ACK 确认", "BEL 响铃",
        "BS 退格", "HT 水平制表", "LF 换行", "VT 垂直制表", "FF 换页", "CR 回车", "SO 移出", "SI 移入",
        "DLE 数据链路转义", "DC1 设备控制1/XON", "DC2 设备控制2", "DC3 设备控制3/XOFF", "DC4 设备控制4", "NAK 否认", "SYN 同步空闲", "ETB 块传输结束",
        "CAN 取消", "EM 介质结束", "SUB 替换", "ESC 转义", "FS 文件分隔", "GS 组分隔", "RS 记录分隔", "US 单元分隔",
    };

    public sealed record Row(int Dec, string Hex, string Oct, string Bin, string Char, string Note);

    public static IReadOnlyList<Row> Rows { get; } = Enumerable.Range(0, 128).Select(i =>
    {
        string ch, note;
        if (i < 32) { var p = Ctrl[i].Split(' ', 2); ch = p[0]; note = p[1]; }
        else if (i == 32) { ch = "SP"; note = "空格"; }
        else if (i == 127) { ch = "DEL"; note = "删除"; }
        else { ch = ((char)i).ToString(); note = char.IsDigit((char)i) ? "数字" : char.IsUpper((char)i) ? "大写字母" : char.IsLower((char)i) ? "小写字母" : "符号"; }
        string esc = i switch { 0 => @"\0", 7 => @"\a", 8 => @"\b", 9 => @"\t", 10 => @"\n", 11 => @"\v", 12 => @"\f", 13 => @"\r", _ => "" };
        if (esc.Length > 0) note += $"（{esc}）";
        return new Row(i, i.ToString("X2"), Convert.ToString(i, 8).PadLeft(3, '0'), Convert.ToString(i, 2).PadLeft(8, '0'), ch, note);
    }).ToList();
}
