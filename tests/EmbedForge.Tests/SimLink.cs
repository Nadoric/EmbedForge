using System.IO.Ports;
using EmbedForge.Core.Transport;

namespace EmbedForge.Tests;

/// <summary>
/// 模拟串口的基类：上位机写入的字节交给 <see cref="OnHostBytes"/> 处理；
/// 模拟器回复的每个字节都带“发送时的波特率/校验”标签，上位机读取时若当前串口设置不一致，就读到乱码，
/// 以此检验协议切换波特率/校验位的时机是否正确。
/// </summary>
abstract class SimLink : ISerialLink
{
    readonly Queue<(byte B, int Baud, Parity Par)> _rx = new();
    public int BaudRate { get; set; } = 9600;
    public Parity Parity { get; set; } = Parity.None;
    public bool Dtr { get; set; }
    public bool Rts { get; set; }
    public int ReadTimeout { get; set; } = 500;
    public int BytesToRead => _rx.Count;
    public List<string> Events { get; } = new();
    public bool CheckParity { get; set; } = false;
    public int GarbageReads;

    /// <summary>模拟器以指定波特率/校验发出字节。</summary>
    protected void Reply(byte[] data, int baud, Parity parity)
    {
        foreach (var b in data) _rx.Enqueue((b, baud, parity));
    }

    protected abstract void OnHostBytes(byte[] data);

    public void Write(byte[] data, int offset, int count)
    {
        var d = new byte[count];
        Array.Copy(data, offset, d, 0, count);
        OnHostBytes(d);
    }

    public void ReadExact(byte[] buffer, int offset, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (_rx.Count == 0) throw new TimeoutException("模拟串口：没有数据");
            var (b, baud, par) = _rx.Dequeue();
            if (baud != BaudRate || (CheckParity && par != Parity && par != Parity.None && Parity != Parity.None))
            {
                GarbageReads++;
                b = 0x00; // 波特率不一致：读到乱码
            }
            buffer[offset + i] = b;
        }
    }

    public void DiscardInBuffer() => _rx.Clear();
    public void Sleep(int ms) { }
    public void Dispose() { }
}
