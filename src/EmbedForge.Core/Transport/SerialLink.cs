using System.Diagnostics;
using System.IO.Ports;

namespace EmbedForge.Core.Transport;

/// <summary>基于 System.IO.Ports 的真实串口链路（同步读写，供烧录协议在后台线程中使用）。</summary>
public sealed class SerialLink : ISerialLink
{
    readonly SerialPort _port;

    public SerialLink(string portName, int baud, Parity parity = Parity.None)
    {
        _port = new SerialPort(portName, baud, parity, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            ReadTimeout = 500,
            WriteTimeout = 3000,
            ReadBufferSize = 64 * 1024,
            WriteBufferSize = 16 * 1024,
        };
        _port.Open();
    }

    public SerialPort Port => _port;
    public int BaudRate { get => _port.BaudRate; set => _port.BaudRate = value; }
    public Parity Parity { get => _port.Parity; set => _port.Parity = value; }
    public bool Dtr { get => _port.DtrEnable; set => _port.DtrEnable = value; }
    public bool Rts { get => _port.RtsEnable; set => _port.RtsEnable = value; }
    public int ReadTimeout { get; set; } = 500;
    public int BytesToRead => _port.BytesToRead;

    public void Write(byte[] data, int offset, int count)
    {
        _port.Write(data, offset, count);
        _port.BaseStream.Flush();
    }

    public void ReadExact(byte[] buffer, int offset, int count)
    {
        var sw = Stopwatch.StartNew();
        int got = 0;
        while (got < count)
        {
            int left = ReadTimeout - (int)sw.ElapsedMilliseconds;
            if (left <= 0) throw new TimeoutException($"串口读取超时（已收到 {got}/{count} 字节）");
            _port.ReadTimeout = Math.Max(1, left);
            try
            {
                int n = _port.Read(buffer, offset + got, count - got);
                got += n;
            }
            catch (TimeoutException)
            {
                throw new TimeoutException($"串口读取超时（已收到 {got}/{count} 字节）");
            }
        }
    }

    public void DiscardInBuffer() => _port.DiscardInBuffer();
    public void Sleep(int ms) { if (ms > 0) Thread.Sleep(ms); }

    public void Dispose()
    {
        try { if (_port.IsOpen) _port.Close(); } catch { }
        _port.Dispose();
    }
}
