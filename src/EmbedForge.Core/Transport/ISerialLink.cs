using System.IO.Ports;

namespace EmbedForge.Core.Transport;

/// <summary>
/// 烧录协议使用的最小串口抽象。真实实现是 <see cref="SerialLink"/>，
/// 单元测试里用模拟单片机实现它，以便在没有硬件的情况下验证协议状态机。
/// </summary>
public interface ISerialLink : IDisposable
{
    int BaudRate { get; set; }
    Parity Parity { get; set; }
    bool Dtr { get; set; }
    bool Rts { get; set; }
    /// <summary>读超时（毫秒）。</summary>
    int ReadTimeout { get; set; }
    int BytesToRead { get; }
    void Write(byte[] data, int offset, int count);
    /// <summary>读取恰好 count 个字节，超时抛 <see cref="TimeoutException"/>。</summary>
    void ReadExact(byte[] buffer, int offset, int count);
    void DiscardInBuffer();
    /// <summary>等待（真实串口为 Thread.Sleep，模拟器可以立即返回）。</summary>
    void Sleep(int ms);
}

public static class SerialLinkExtensions
{
    public static void Write(this ISerialLink link, byte[] data) => link.Write(data, 0, data.Length);
    public static void Write(this ISerialLink link, params byte[][] parts)
    {
        foreach (var p in parts) link.Write(p, 0, p.Length);
    }
    public static byte[] Read(this ISerialLink link, int count)
    {
        var b = new byte[count];
        link.ReadExact(b, 0, count);
        return b;
    }
    public static byte ReadByte(this ISerialLink link) => link.Read(1)[0];
}
