using System.Text;
using EmbedForge.Core.Checksums;
using EmbedForge.Core.Tools;

namespace EmbedForge.Core.Serial;

public enum NewlineMode { None, CrLf, Lf, Cr }

public static class TextEncodings
{
    static bool _registered;
    public static void EnsureRegistered()
    {
        if (_registered) return;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _registered = true;
    }

    public static readonly string[] Names = { "GBK", "UTF-8", "ASCII", "Big5", "Shift-JIS", "Latin-1" };

    public static Encoding Get(string name)
    {
        EnsureRegistered();
        return name switch
        {
            "GBK" => Encoding.GetEncoding(936),
            "UTF-8" => new UTF8Encoding(false),
            "ASCII" => Encoding.ASCII,
            "Big5" => Encoding.GetEncoding(950),
            "Shift-JIS" => Encoding.GetEncoding(932),
            "Latin-1" => Encoding.Latin1,
            _ => new UTF8Encoding(false),
        };
    }
}

/// <summary>根据发送设置生成要发出的字节。</summary>
public static class SendBuilder
{
    public static byte[] NewlineBytes(NewlineMode m) => m switch
    {
        NewlineMode.CrLf => new byte[] { 0x0D, 0x0A },
        NewlineMode.Lf => new byte[] { 0x0A },
        NewlineMode.Cr => new byte[] { 0x0D },
        _ => Array.Empty<byte>(),
    };

    /// <param name="hex">HEX 模式：把输入当作十六进制解析。</param>
    /// <param name="escapes">文本模式下是否解析 \r \n \xHH 等转义。</param>
    public static byte[] Build(string input, bool hex, Encoding enc, bool escapes, AppendChecksum checksum, NewlineMode newline)
    {
        byte[] body;
        if (hex) body = HexCodec.Parse(input);
        else
        {
            var text = escapes ? HexCodec.Unescape(input) : input;
            // \xHH 转义产生的 0x80~0xFF 字符按原字节发送，而不是按编码转换
            if (escapes && text.Any(c => c >= 0x80 && c <= 0xFF) && input.Contains("\\x"))
                body = EncodeMixed(text, enc);
            else body = enc.GetBytes(text);
        }
        body = ChecksumAppender.Append(checksum, body);
        var nl = NewlineBytes(newline);
        if (nl.Length == 0) return body;
        var r = new byte[body.Length + nl.Length];
        body.CopyTo(r, 0); nl.CopyTo(r, body.Length);
        return r;
    }

    static byte[] EncodeMixed(string text, Encoding enc)
    {
        var list = new List<byte>();
        var sb = new StringBuilder();
        void Flush() { if (sb.Length > 0) { list.AddRange(enc.GetBytes(sb.ToString())); sb.Clear(); } }
        foreach (char c in text)
        {
            if (c >= 0x80 && c <= 0xFF) { Flush(); list.Add((byte)c); }
            else sb.Append(c);
        }
        Flush();
        return list.ToArray();
    }
}

/// <summary>收到的一帧数据。</summary>
public sealed class RxFrame
{
    public DateTime Time { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();
    /// <summary>true 表示这是本机发送的回显。</summary>
    public bool IsTx { get; init; }
}

/// <summary>
/// 接收分帧器：文本模式按换行或空闲超时分行；HEX 模式按空闲超时（或最大长度）分包。
/// 线程不安全，由 UI 定时器单线程驱动。
/// </summary>
public sealed class RxFramer
{
    readonly List<byte> _buf = new();
    DateTime _firstTime, _lastTime;

    public bool TextMode { get; set; } = true;
    /// <summary>空闲超过该毫秒数就结束当前帧。</summary>
    public int IdleMs { get; set; } = 30;
    public int MaxFrame { get; set; } = 4096;

    public IEnumerable<RxFrame> Feed(byte[] chunk, DateTime t)
    {
        var result = new List<RxFrame>();
        // 距离上一块超过空闲时间，先结束旧帧
        if (_buf.Count > 0 && (t - _lastTime).TotalMilliseconds > IdleMs) result.Add(Take());
        foreach (var b in chunk)
        {
            if (_buf.Count == 0) _firstTime = t;
            _buf.Add(b);
            if ((TextMode && b == 0x0A) || _buf.Count >= MaxFrame) result.Add(Take());
        }
        _lastTime = t;
        return result;
    }

    /// <summary>定时调用：缓冲区空闲超时则输出。</summary>
    public RxFrame? Poll(DateTime now)
    {
        if (_buf.Count > 0 && (now - _lastTime).TotalMilliseconds > IdleMs) return Take();
        return null;
    }

    public RxFrame? FlushAll() => _buf.Count > 0 ? Take() : null;

    RxFrame Take()
    {
        var f = new RxFrame { Time = _firstTime, Data = _buf.ToArray() };
        _buf.Clear();
        return f;
    }
}

/// <summary>把帧格式化为显示文本。</summary>
public static class RxFormatter
{
    public static string Format(byte[] data, bool hex, Encoding enc)
    {
        if (hex) return HexCodec.Format(data);
        var s = enc.GetString(data);
        // 去掉行尾换行，其余控制字符换成可见符号
        s = s.TrimEnd('\r', '\n');
        if (s.Length == 0) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c == '\t') sb.Append("    ");
            else if (c == '\r' || c == '\n') sb.Append('↵');
            else if (c < 0x20 || c == 0x7F) sb.Append('·');
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
