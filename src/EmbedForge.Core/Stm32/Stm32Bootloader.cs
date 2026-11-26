// STM32 系统存储器 USART 自举程序协议（ST AN3155）的 C# 实现。
// 命令流程参考 stm32flash（https://sourceforge.net/projects/stm32flash/）的 stm32.c。
using System.Diagnostics;
using System.IO.Ports;
using EmbedForge.Core.Transport;

namespace EmbedForge.Core.Stm32;

public class Stm32Exception(string msg) : Exception(msg);

public enum Stm32Cmd : byte
{
    Get = 0x00, GetVersion = 0x01, GetId = 0x02, ReadMemory = 0x11, Go = 0x21,
    WriteMemory = 0x31, WriteMemoryNs = 0x32, Erase = 0x43, ExtendedErase = 0x44, ExtendedEraseNs = 0x45,
    WriteProtect = 0x63, WriteUnprotect = 0x73, ReadoutProtect = 0x82, ReadoutUnprotect = 0x92, Crc = 0xA1,
}

public sealed class Stm32Info
{
    public byte BootloaderVersion { get; set; }
    public byte Option1 { get; set; }
    public byte Option2 { get; set; }
    public List<byte> Commands { get; } = new();
    public int Pid { get; set; }
    public Stm32Device? Device { get; set; }
    public byte EraseCommand { get; set; } = 0xFF;
    public byte WriteCommand { get; set; } = 0xFF;
    public bool Has(byte c) => Commands.Contains(c);
    public string VersionText => $"{BootloaderVersion >> 4}.{BootloaderVersion & 0xF}";
}

/// <summary>BOOT0 / RESET 由串口 DTR/RTS 控制的方式（一键下载电路）。</summary>
public sealed class Stm32AutoBoot
{
    public enum Pin { None, Dtr, Rts }
    public Pin ResetPin { get; set; } = Pin.Dtr;
    public Pin Boot0Pin { get; set; } = Pin.Rts;
    /// <summary>为 true 时“有效”= 线路置位（DtrEnable/RtsEnable=true，TTL 电平为低）。</summary>
    public bool ResetActiveWhenAsserted { get; set; } = true;
    public bool Boot0ActiveWhenAsserted { get; set; } = false;
    public int ResetPulseMs { get; set; } = 100;
    public int AfterResetMs { get; set; } = 200;

    public static string Describe(Pin p) => p switch { Pin.Dtr => "DTR", Pin.Rts => "RTS", _ => "不使用" };

    void Set(ISerialLink l, Pin p, bool active, bool activeWhenAsserted)
    {
        bool level = activeWhenAsserted ? active : !active;
        if (p == Pin.Dtr) l.Dtr = level;
        else if (p == Pin.Rts) l.Rts = level;
    }

    /// <summary>BOOT0=1 并复位，进入系统存储器自举模式。</summary>
    public void EnterBootloader(ISerialLink l)
    {
        Set(l, Boot0Pin, true, Boot0ActiveWhenAsserted);
        Set(l, ResetPin, true, ResetActiveWhenAsserted);
        l.Sleep(ResetPulseMs);
        Set(l, ResetPin, false, ResetActiveWhenAsserted);
        l.Sleep(AfterResetMs);
    }

    /// <summary>BOOT0=0 并复位，运行用户程序。</summary>
    public void RunApplication(ISerialLink l)
    {
        Set(l, Boot0Pin, false, Boot0ActiveWhenAsserted);
        Set(l, ResetPin, true, ResetActiveWhenAsserted);
        l.Sleep(ResetPulseMs);
        Set(l, ResetPin, false, ResetActiveWhenAsserted);
    }
}

public sealed class Stm32Bootloader
{
    public const byte Ack = 0x79, Nack = 0x1F, Busy = 0x76, Init = 0x7F;

    readonly ISerialLink _l;
    readonly Action<string> _log;
    readonly CancellationToken _ct;
    public Stm32Info Info { get; } = new();

    public Stm32Bootloader(ISerialLink link, Action<string>? log = null, CancellationToken ct = default)
    {
        _l = link; _log = log ?? (_ => { }); _ct = ct;
    }

    // ───── 底层收发 ─────

    /// <summary>等待 ACK。timeoutMs 内持续容忍 BUSY(0x76) 与读超时（擦除可能很久）。</summary>
    void GetAck(string what, int timeoutMs = 0)
    {
        var sw = Stopwatch.StartNew();
        int saved = _l.ReadTimeout;
        try
        {
            while (true)
            {
                _ct.ThrowIfCancellationRequested();
                byte b;
                try
                {
                    if (timeoutMs > 0) _l.ReadTimeout = Math.Min(1000, Math.Max(50, timeoutMs));
                    b = _l.ReadByte();
                }
                catch (TimeoutException)
                {
                    if (timeoutMs > 0 && sw.ElapsedMilliseconds < timeoutMs) continue;
                    throw new Stm32Exception($"{what}：等待 ACK 超时");
                }
                if (b == Ack) return;
                if (b == Nack) throw new Stm32Exception($"{what}：芯片返回 NACK（拒绝）");
                if (b == Busy) continue;
                throw new Stm32Exception($"{what}：收到意外字节 0x{b:X2}，期望 ACK");
            }
        }
        finally { _l.ReadTimeout = saved; }
    }

    void SendCommand(byte cmd, string what, int timeoutMs = 0)
    {
        _l.Write(new[] { cmd, (byte)(cmd ^ 0xFF) });
        GetAck(what, timeoutMs);
    }

    static byte[] AddressFrame(uint addr)
    {
        var b = new byte[5];
        b[0] = (byte)(addr >> 24); b[1] = (byte)(addr >> 16); b[2] = (byte)(addr >> 8); b[3] = (byte)addr;
        b[4] = (byte)(b[0] ^ b[1] ^ b[2] ^ b[3]);
        return b;
    }

    // ───── 初始化 ─────

    /// <summary>发送 0x7F 让自举程序自动识别波特率（串口须为 8E1）。</summary>
    public void Sync(int attempts = 3)
    {
        _l.Parity = Parity.Even;
        _l.DiscardInBuffer();
        for (int i = 0; i < attempts; i++)
        {
            _ct.ThrowIfCancellationRequested();
            _l.Write(new[] { Init });
            try
            {
                byte b = _l.ReadByte();
                if (b == Ack) return;
                if (b == Nack) { _log("提示：自举程序已处于同步状态（上次未正常关闭）"); return; }
            }
            catch (TimeoutException) { }
            // stm32flash：如果上一个 0x7F 被当成命令首字节，再发一个应收到 NACK
            _l.Write(new[] { Init });
            try
            {
                byte b = _l.ReadByte();
                if (b == Nack || b == Ack) return;
            }
            catch (TimeoutException) { }
            _l.Sleep(100);
            _l.DiscardInBuffer();
        }
        throw new Stm32Exception("无法与自举程序同步。请确认 BOOT0=1 后复位，串口 TX/RX 交叉连接（PA9/PA10）");
    }

    /// <summary>GET、GET VERSION、GET ID，读取芯片信息。</summary>
    public Stm32Info Connect()
    {
        // GET VERSION
        SendCommand((byte)Stm32Cmd.GetVersion, "GET VERSION");
        var v = _l.Read(3);
        Info.BootloaderVersion = v[0]; Info.Option1 = v[1]; Info.Option2 = v[2];
        GetAck("GET VERSION");

        // GET
        SendCommand((byte)Stm32Cmd.Get, "GET");
        int n = _l.ReadByte();
        var data = _l.Read(n + 1);
        Info.BootloaderVersion = data[0];
        Info.Commands.Clear();
        for (int i = 1; i < data.Length; i++) Info.Commands.Add(data[i]);
        GetAck("GET");
        Info.EraseCommand = Info.Has(0x44) ? (byte)0x44 : Info.Has(0x45) ? (byte)0x45 : Info.Has(0x43) ? (byte)0x43 : (byte)0xFF;
        Info.WriteCommand = Info.Has(0x31) ? (byte)0x31 : Info.Has(0x32) ? (byte)0x32 : (byte)0xFF;

        // GET ID
        SendCommand((byte)Stm32Cmd.GetId, "GET ID");
        int len = _l.ReadByte() + 1;
        var pid = _l.Read(len);
        if (len < 2) throw new Stm32Exception("芯片返回的 PID 长度不正确");
        Info.Pid = (pid[0] << 8) | pid[1];
        GetAck("GET ID");
        Info.Device = Stm32DeviceDb.Find(Info.Pid);
        return Info;
    }

    // ───── 存储器操作 ─────

    public byte[] ReadMemory(uint address, int len)
    {
        if (len < 1 || len > 256) throw new ArgumentOutOfRangeException(nameof(len), "单次读取 1~256 字节");
        if (!Info.Has((byte)Stm32Cmd.ReadMemory)) throw new Stm32Exception("自举程序不支持 READ 命令（可能已开启读保护）");
        SendCommand((byte)Stm32Cmd.ReadMemory, "READ");
        _l.Write(AddressFrame(address));
        GetAck($"READ 地址 0x{address:X8}");
        byte nb = (byte)(len - 1);
        _l.Write(new[] { nb, (byte)(nb ^ 0xFF) });
        GetAck("READ 长度");
        return _l.Read(len);
    }

    public void WriteMemory(uint address, ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return;
        if (data.Length > 256) throw new ArgumentOutOfRangeException(nameof(data), "单次写入最多 256 字节");
        if ((address & 3) != 0) throw new Stm32Exception("写入地址必须 4 字节对齐");
        if (Info.WriteCommand == 0xFF) throw new Stm32Exception("自举程序不支持 WRITE 命令");
        SendCommand(Info.WriteCommand, "WRITE");
        _l.Write(AddressFrame(address));
        GetAck($"WRITE 地址 0x{address:X8}");
        int aligned = (data.Length + 3) & ~3;
        var buf = new byte[aligned + 2];
        byte cs = (byte)(aligned - 1);
        buf[0] = (byte)(aligned - 1);
        for (int i = 0; i < aligned; i++)
        {
            byte b = i < data.Length ? data[i] : (byte)0xFF;
            buf[i + 1] = b; cs ^= b;
        }
        buf[aligned + 1] = cs;
        _l.Write(buf);
        GetAck($"WRITE 数据 0x{address:X8}", 2000);
    }

    /// <summary>全片擦除。</summary>
    public void MassErase()
    {
        if (Info.EraseCommand == 0xFF) throw new Stm32Exception("自举程序不支持擦除命令");
        if (Info.EraseCommand == 0x43)
        {
            SendCommand(0x43, "ERASE");
            _l.Write(new byte[] { 0xFF, 0x00 });
            GetAck("全片擦除", 35000);
        }
        else
        {
            SendCommand(Info.EraseCommand, "EXTENDED ERASE");
            _l.Write(new byte[] { 0xFF, 0xFF, 0x00 });
            GetAck("全片擦除", 35000);
        }
    }

    /// <summary>按页擦除（扩展擦除每次最多 512 页，与 stm32flash 一致分批）。</summary>
    public void ErasePages(int startPage, int count)
    {
        if (Info.EraseCommand == 0xFF) throw new Stm32Exception("自举程序不支持擦除命令");
        while (count > 0)
        {
            int n = Math.Min(count, Info.EraseCommand == 0x43 ? 255 : 512);
            if (Info.EraseCommand == 0x43)
            {
                SendCommand(0x43, "ERASE");
                var buf = new List<byte> { (byte)(n - 1) };
                byte cs = (byte)(n - 1);
                for (int p = startPage; p < startPage + n; p++) { buf.Add((byte)p); cs ^= (byte)p; }
                buf.Add(cs);
                _l.Write(buf.ToArray());
            }
            else
            {
                SendCommand(Info.EraseCommand, "EXTENDED ERASE");
                var buf = new List<byte> { (byte)((n - 1) >> 8), (byte)(n - 1) };
                byte cs = (byte)(buf[0] ^ buf[1]);
                for (int p = startPage; p < startPage + n; p++)
                {
                    byte hi = (byte)(p >> 8), lo = (byte)p;
                    buf.Add(hi); buf.Add(lo); cs ^= hi; cs ^= lo;
                }
                buf.Add(cs);
                _l.Write(buf.ToArray());
            }
            GetAck($"擦除第 {startPage}~{startPage + n - 1} 页", n * 5000);
            startPage += n; count -= n;
        }
    }

    public void Go(uint address)
    {
        if (!Info.Has((byte)Stm32Cmd.Go)) throw new Stm32Exception("自举程序不支持 GO 命令");
        SendCommand((byte)Stm32Cmd.Go, "GO");
        _l.Write(AddressFrame(address));
        GetAck("GO 地址");
    }

    /// <summary>解除读保护（会触发全片擦除并复位，之后需要重新同步）。</summary>
    public void ReadoutUnprotect()
    {
        SendCommand((byte)Stm32Cmd.ReadoutUnprotect, "READOUT UNPROTECT");
        GetAck("解除读保护", 35000);
    }

    /// <summary>解除写保护（芯片随后会复位）。</summary>
    public void WriteUnprotect()
    {
        SendCommand((byte)Stm32Cmd.WriteUnprotect, "WRITE UNPROTECT");
        GetAck("解除写保护", 2000);
    }

    public static string CommandName(byte c) => c switch
    {
        0x00 => "GET", 0x01 => "GET VERSION", 0x02 => "GET ID", 0x11 => "READ", 0x21 => "GO",
        0x31 => "WRITE", 0x32 => "WRITE(NS)", 0x43 => "ERASE", 0x44 => "EXT ERASE", 0x45 => "EXT ERASE(NS)",
        0x63 => "WP", 0x64 => "WP(NS)", 0x73 => "UNWP", 0x74 => "UNWP(NS)", 0x82 => "RDP", 0x83 => "RDP(NS)",
        0x92 => "UNRDP", 0x93 => "UNRDP(NS)", 0xA1 => "CRC", _ => $"0x{c:X2}",
    };
}
