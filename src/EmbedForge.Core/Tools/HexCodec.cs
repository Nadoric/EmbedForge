using System.Globalization;
using System.Text;

namespace EmbedForge.Core.Tools;

/// <summary>HEX 字符串与字节数组互转。</summary>
public static class HexCodec
{
    /// <summary>
    /// 解析 HEX 字符串，容忍空格、逗号、换行、0x 前缀、"h" 后缀。
    /// 连续写法 "A1B2" 与分隔写法 "A1 B2" 都支持；单个半字节如 "A 1" 视为 0A 01。
    /// </summary>
    public static byte[] Parse(string text)
    {
        if (!TryParse(text, out var r, out var err)) throw new FormatException(err);
        return r;
    }

    public static bool TryParse(string text, out byte[] result, out string error)
    {
        var list = new List<byte>();
        error = "";
        result = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(text)) return true;
        var tokens = text.Split(new[] { ' ', '\t', '\r', '\n', ',', ';', '-', ':' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in tokens)
        {
            var t = raw;
            if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
            if (t.EndsWith("h", StringComparison.OrdinalIgnoreCase) && t.Length > 1) t = t[..^1];
            if (t.Length == 0) continue;
            if (t.Length % 2 == 1) t = "0" + t;
            for (int i = 0; i < t.Length; i += 2)
            {
                if (!byte.TryParse(t.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                {
                    error = $"无效的 HEX 字符：\"{raw}\"";
                    return false;
                }
                list.Add(b);
            }
        }
        result = list.ToArray();
        return true;
    }

    public static string Format(ReadOnlySpan<byte> data, string separator = " ")
    {
        if (data.Length == 0) return "";
        var sb = new StringBuilder(data.Length * (2 + separator.Length));
        for (int i = 0; i < data.Length; i++)
        {
            if (i > 0) sb.Append(separator);
            sb.Append(Digits[data[i] >> 4]).Append(Digits[data[i] & 0xF]);
        }
        return sb.ToString();
    }

    const string Digits = "0123456789ABCDEF";

    /// <summary>
    /// 解析发送框里的文本转义：\r \n \t \\ \xHH \0。
    /// </summary>
    public static string Unescape(string s)
    {
        if (s.IndexOf('\\') < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c != '\\' || i == s.Length - 1) { sb.Append(c); continue; }
            char n = s[++i];
            switch (n)
            {
                case 'r': sb.Append('\r'); break;
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case '0': sb.Append('\0'); break;
                case '\\': sb.Append('\\'); break;
                case 'x' when i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]):
                    sb.Append((char)Convert.ToByte(s.Substring(i + 1, 2), 16)); i += 2; break;
                default: sb.Append('\\').Append(n); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>经典 16 字节一行的十六进制查看格式。</summary>
    public static string Dump(ReadOnlySpan<byte> data, uint baseAddress = 0, int maxLines = int.MaxValue)
    {
        var sb = new StringBuilder();
        int lines = 0;
        for (int off = 0; off < data.Length; off += 16)
        {
            if (++lines > maxLines) { sb.AppendLine($"…（共 {data.Length} 字节，仅显示前 {maxLines * 16} 字节）"); break; }
            sb.Append((baseAddress + (uint)off).ToString("X8")).Append("  ");
            int n = Math.Min(16, data.Length - off);
            for (int i = 0; i < 16; i++)
            {
                if (i < n) sb.Append(data[off + i].ToString("X2")).Append(' ');
                else sb.Append("   ");
                if (i == 7) sb.Append(' ');
            }
            sb.Append(" |");
            for (int i = 0; i < n; i++)
            {
                byte b = data[off + i];
                sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
            }
            sb.AppendLine("|");
        }
        return sb.ToString();
    }
}
