// STC ISP 串口烧录协议的 C# 实现。
// 协议细节移植自 stcgal (https://github.com/grigorig/stcgal, MIT License,
// Copyright (c) 2013-2015 Grigori Goronzy)，结构与其 protocols.py 保持一一对应，便于对照。
using System.IO.Ports;
using EmbedForge.Core.Transport;

namespace EmbedForge.Core.Stc;

public class StcFramingException(string msg) : Exception(msg);
public class StcProtocolException(string msg) : Exception(msg);

/// <summary>烧录过程回调。</summary>
public sealed class StcCallbacks
{
    public Action<string> Log { get; init; } = _ => { };
    /// <summary>(已写字节, 总字节)</summary>
    public Action<int, int> Progress { get; init; } = (_, _) => { };
    public CancellationToken Cancel { get; init; }
    /// <summary>打开调试时输出每个收发包的 HEX。</summary>
    public bool DumpPackets { get; init; }
}

public abstract class StcProtocolBase
{
    protected static readonly byte[] PacketStart = { 0x46, 0xB9 };
    protected const byte PacketEnd = 0x16;
    protected const byte PacketMcu = 0x68;
    protected const byte PacketHost = 0x6A;

    protected ISerialLink Ser = null!;
    protected StcCallbacks Cb = new();

    public int BaudHandshake { get; }
    public int BaudTransfer { get; }

    public byte[] StatusPacket { get; protected set; } = Array.Empty<byte>();
    public int McuMagic { get; protected set; }
    public StcModel Model { get; protected set; } = null!;
    public double McuClockHz { get; protected set; }
    public string McuBslVersion { get; protected set; } = "";
    public int BslVersion { get; protected set; }
    public byte[]? Uid { get; protected set; }
    /// <summary>当前（保持不变的）选项字节，写回时原样使用。</summary>
    public byte[] Msr { get; protected set; } = Array.Empty<byte>();
    public virtual Parity Parity => Parity.None;
    public virtual int ProgramBlockSize => 128;
    public abstract StcFamily Family { get; }
    /// <summary>额外的芯片信息（唤醒频率、参考电压、生产日期等）。</summary>
    public List<string> ExtraInfo { get; } = new();

    protected StcProtocolBase(int baudHandshake, int baudTransfer)
    {
        BaudHandshake = baudHandshake;
        BaudTransfer = baudTransfer;
    }

    protected void Log(string s) => Cb.Log(s);
    protected void Check() => Cb.Cancel.ThrowIfCancellationRequested();

    protected void Dump(byte[] data, bool receive)
    {
        if (Cb.DumpPackets) Log((receive ? "<- " : "-> ") + Tools.HexCodec.Format(data));
    }

    protected byte[] ReadBytesSafe(int n) => Ser.Read(n);

    /// <summary>基础帧尾检查并取出负载（含校验字节）。</summary>
    protected static byte[] BaseExtractPayload(byte[] packet)
    {
        if (packet[^1] != PacketEnd) throw new StcFramingException("帧尾不正确");
        return packet[5..^1];
    }

    /// <summary>按本系列规则校验并取出负载（去掉校验字节）。</summary>
    public abstract byte[] ExtractPayload(byte[] packet);
    public abstract void WritePacket(byte[] payload, int epilogueLen = 0);

    public byte[] ReadPacket() => ExtractPayload(ReadRawPacket(Ser, Dump));

    /// <summary>读取一个 MCU 发来的完整帧（不做校验）。</summary>
    internal static byte[] ReadRawPacket(ISerialLink ser, Action<byte[], bool>? dump = null)
    {
        var packet = new List<byte>(64);
        byte b0 = ser.ReadByte();
        // 部分 BSL 版本的状态包不带帧头，宽松接受
        if (b0 == PacketMcu)
        {
            packet.AddRange(PacketStart);
            packet.Add(PacketMcu);
        }
        else
        {
            if (b0 != PacketStart[0]) throw new StcFramingException("帧头不正确");
            packet.Add(b0);
            byte b1 = ser.ReadByte();
            packet.Add(b1);
            if (b1 != PacketStart[1]) throw new StcFramingException("帧头不正确");
            byte b2 = ser.ReadByte();
            packet.Add(b2);
            if (b2 != PacketMcu) throw new StcFramingException("包方向标志不正确");
        }
        packet.AddRange(ser.Read(2));
        int len = (packet[3] << 8) | packet[4];
        if (len < 4 || len > 4096) throw new StcFramingException($"包长度异常：{len}");
        packet.AddRange(ser.Read(len - 3));
        var arr = packet.ToArray();
        dump?.Invoke(arr, true);
        return arr;
    }

    protected static byte[] Concat(params byte[][] parts)
    {
        var r = new byte[parts.Sum(p => p.Length)];
        int o = 0;
        foreach (var p in parts) { p.CopyTo(r, o); o += p.Length; }
        return r;
    }

    protected static byte[] U16(int v) => new[] { (byte)(v >> 8), (byte)v };
    protected static byte[] U32(long v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
    protected static int GetU16(byte[] b, int i) => (b[i] << 8) | b[i + 1];

    /// <summary>与 stcgal 相同：每 30ms 发一个同步字节，直到收到数据。</summary>
    protected void Pulse(byte ch = 0x7F, double timeoutSec = 0)
    {
        double duration = 0;
        var buf = new[] { ch };
        while (true)
        {
            Check();
            if (timeoutSec > 0 && duration > timeoutSec) throw new TimeoutException("同步超时");
            Ser.Write(buf);
            Ser.Sleep(30);
            duration += 0.030;
            if (Ser.BytesToRead > 0) break;
        }
    }

    protected static int GetIapDelay(double clockHz)
    {
        int w = 0x80;
        if (clockHz < 1e6) w = 0x87;
        else if (clockHz < 2e6) w = 0x86;
        else if (clockHz < 3e6) w = 0x85;
        else if (clockHz < 6e6) w = 0x84;
        else if (clockHz < 12e6) w = 0x83;
        else if (clockHz < 20e6) w = 0x82;
        else if (clockHz < 24e6) w = 0x81;
        return w;
    }

    /// <summary>Python round()：银行家舍入。</summary>
    protected static long PyRound(double v) => (long)Math.Round(v, MidpointRounding.ToEven);

    /// <summary>从自动探测得到的状态包初始化（对应 stcgal initialize(base_protocol)）。</summary>
    public void Initialize(StcProbe probe, ISerialLink ser, StcCallbacks cb)
    {
        Ser = ser;
        Cb = cb;
        Ser.Parity = Parity;
        var raw = probe.StatusPacketRaw; // 负载 + 校验字节
        var packet = Concat(PacketStart, new[] { PacketMcu }, U16(raw.Length + 4), raw, new[] { PacketEnd });
        StatusPacket = ExtractPayload(packet);
        McuMagic = probe.McuMagic;
        Model = probe.Model;
        InitializeStatus(StatusPacket);
        InitializeOptions(StatusPacket);
    }

    protected abstract void InitializeStatus(byte[] s);
    protected abstract void InitializeOptions(byte[] s);
    public abstract void Handshake();
    public abstract void EraseFlash(int eraseSize, int flashSize);
    public abstract void ProgramFlash(byte[] data);
    public abstract void ProgramOptions();

    public virtual void Disconnect()
    {
        WritePacket(new byte[] { 0x82 });
    }

    protected void ReportProgress(int current, int total) => Cb.Progress(current, total);

    protected static string BslText(byte ver, byte stepping) => $"{ver >> 4}.{ver & 0x0F}{(char)stepping}";
    protected static string BslText(byte ver, byte stepping, int minor) => $"{ver >> 4}.{ver & 0x0F}.{minor}{(char)stepping}";

    protected byte[] Expect(byte magic, string what, int minLen = 1)
    {
        var r = ReadPacket();
        if (r.Length < minLen || r[0] != magic)
            throw new StcProtocolException($"{what}：应答标志不正确（收到 {(r.Length > 0 ? r[0].ToString("X2") : "空包")}，期望 {magic:X2}）");
        return r;
    }
}

/// <summary>
/// 自动探测：用最宽松的方式读取状态包并根据型号识别协议（对应 stcgal StcAutoProtocol）。
/// </summary>
public sealed class StcProbe
{
    public byte[] StatusPacketRaw { get; private set; } = Array.Empty<byte>();
    public int McuMagic { get; private set; }
    public StcModel Model { get; private set; } = null!;
    public bool ModelKnown { get; private set; }
    public StcFamily DetectedFamily { get; private set; }

    public enum ResetPin { Dtr, Rts, DtrInverted, RtsInverted }

    /// <summary>
    /// 等待单片机冷启动并读取状态包。autoReset 为 true 时用 DTR/RTS 控制电源（需要外部电路），
    /// 否则请用户手动断电再上电。
    /// </summary>
    public void Connect(ISerialLink ser, StcCallbacks cb, int baudHandshake, bool autoReset, ResetPin pin, TimeSpan timeout)
    {
        ser.Parity = Parity.None;
        ser.BaudRate = baudHandshake;
        ser.ReadTimeout = 500;
        ser.DiscardInBuffer();
        if (autoReset)
        {
            cb.Log("正在通过 " + pin switch { ResetPin.Dtr => "DTR", ResetPin.Rts => "RTS", ResetPin.DtrInverted => "DTR（反相）", _ => "RTS（反相）" } + " 自动断电重启…");
            SetPin(ser, pin, true);
            ser.Sleep(250);
            SetPin(ser, pin, false);
            ser.Sleep(30);
        }
        else
        {
            cb.Log("等待单片机……请现在给单片机断电，再重新上电（冷启动）");
        }

        var started = DateTime.UtcNow;
        byte[]? status = null;
        var sync = new byte[] { 0x7F };
        while (status == null)
        {
            cb.Cancel.ThrowIfCancellationRequested();
            if (DateTime.UtcNow - started > timeout)
                throw new TimeoutException($"等待单片机超时（{timeout.TotalSeconds:0} 秒）。请检查串口连线、波特率，并确认已冷启动");
            try
            {
                // pulse
                while (true)
                {
                    cb.Cancel.ThrowIfCancellationRequested();
                    if (DateTime.UtcNow - started > timeout) throw new TimeoutException("等待单片机超时");
                    ser.Write(sync);
                    ser.Sleep(30);
                    if (ser.BytesToRead > 0) break;
                }
                var p = StcProtocolBase.ReadRawPacket(ser);
                var payload = p[5..^1];
                if (payload.Length > 0 && payload[0] == 0x80)
                {
                    // 需要再次应答（STC15 等）
                    ser.Parity = Parity.Even;
                    ser.Write(new byte[] { 0x46, 0xB9, 0x6A, 0x00, 0x07, 0x80, 0x00, 0xF1, 0x16 });
                    while (ser.BytesToRead == 0)
                    {
                        cb.Cancel.ThrowIfCancellationRequested();
                        if (DateTime.UtcNow - started > timeout) throw new TimeoutException("等待单片机超时");
                        ser.Write(sync);
                        ser.Sleep(30);
                    }
                    p = StcProtocolBase.ReadRawPacket(ser);
                    payload = p[5..^1];
                }
                if (payload.Length < 23) throw new StcProtocolException("状态包太短");
                status = payload;
            }
            catch (StcFramingException) { ser.DiscardInBuffer(); }
            catch (StcProtocolException) { ser.DiscardInBuffer(); }
            catch (TimeoutException) when (DateTime.UtcNow - started <= timeout) { }
        }
        ser.ReadTimeout = 15000;
        StatusPacketRaw = status;
        McuMagic = (status[20] << 8) | status[21];
        var m = StcModelDb.Find(McuMagic);
        ModelKnown = m != null;
        Model = m ?? new StcModel("未知型号", McuMagic, 63488, 63488, 0, false, false, false);
        // 处理重复的识别码（stcgal 中的特殊情况）
        if (McuMagic is 0xF294 or 0xF2D4 && m != null)
            Model = Model with { Name = Model.Name[..^1] + (status[17] < 0x70 ? "E" : "W") };
        DetectedFamily = ModelKnown ? StcModelDb.DetectFamily(Model.Name) : StcFamily.Auto;
        // STC89/90 新版 BSL（7.x）的状态包首字节为 0x50，使用 stc89a 协议
        if (DetectedFamily == StcFamily.Stc89 && status[0] == 0x50) DetectedFamily = StcFamily.Stc89A;
    }

    static void SetPin(ISerialLink ser, ResetPin pin, bool active)
    {
        switch (pin)
        {
            case ResetPin.Dtr: ser.Dtr = active; break;
            case ResetPin.Rts: ser.Rts = active; break;
            case ResetPin.DtrInverted: ser.Dtr = !active; break;
            case ResetPin.RtsInverted: ser.Rts = !active; break;
        }
    }
}

// ───────────────────────────── STC89 / STC90 ─────────────────────────────

public class Stc89Protocol : StcProtocolBase
{
    public Stc89Protocol(int hs, int baud) : base(hs, baud) { }
    public override StcFamily Family => StcFamily.Stc89;
    protected bool Cpu6T;

    public override byte[] ExtractPayload(byte[] packet)
    {
        byte csum = packet[^2];
        int calc = 0;
        for (int i = 2; i < packet.Length - 2; i++) calc += packet[i];
        if (csum != (byte)calc) throw new StcFramingException("校验和不匹配");
        var p = BaseExtractPayload(packet);
        return p[..^1];
    }

    public override void WritePacket(byte[] payload, int epilogueLen = 0)
    {
        var head = Concat(PacketStart, new[] { PacketHost }, U16(payload.Length + 5), payload);
        int sum = 0;
        for (int i = 2; i < head.Length; i++) sum += head[i];
        var packet = Concat(head, new[] { (byte)sum, PacketEnd });
        Dump(packet, false);
        Ser.Write(packet);
    }

    protected override void InitializeOptions(byte[] s)
    {
        if (s.Length < 20) throw new StcProtocolException("状态包中的选项无效");
        Msr = new[] { s[19] };
    }

    protected virtual (int brt, int brtCsum, int iap, int delay) CalculateBaud()
    {
        int sampleRate = Cpu6T ? 16 : 32;
        int brt = (int)(65536 - PyRound(McuClockHz / (BaudTransfer * sampleRate)));
        int brtCsum = (2 * (256 - brt)) & 0xFF;
        double actual = McuClockHz / (sampleRate * (65536 - brt));
        double err = Math.Abs(BaudTransfer - actual) * 100.0 / BaudTransfer;
        if (err > 5.0) Log($"警告：波特率误差 {err:0.00}%，可能需要降低烧录波特率");
        int iap = 0x80;
        if (McuClockHz < 5e6) iap = 0x83;
        else if (McuClockHz < 10e6) iap = 0x82;
        else if (McuClockHz < 20e6) iap = 0x81;
        return (brt, brtCsum, iap, 0xA0);
    }

    protected override void InitializeStatus(byte[] s)
    {
        Cpu6T = (s[19] & 1) == 0;
        double cpuT = Cpu6T ? 6.0 : 12.0;
        double counter = 0;
        for (int i = 0; i < 8; i++) counter += GetU16(s, 1 + 2 * i);
        counter /= 8.0;
        McuClockHz = BaudHandshake * counter * cpuT / 7.0;
        McuBslVersion = BslText(s[17], s[18]);
        BslVersion = s[17];
        ExtraInfo.Add(Cpu6T ? "时钟模式：6T（双倍速）" : "时钟模式：12T");
    }

    public override void Handshake()
    {
        Log($"切换到 {BaudTransfer} 波特率：校验…");
        var (brt, csum, iap, delay) = CalculateBaud();
        WritePacket(Concat(new byte[] { 0x8F }, U16(brt), new[] { (byte)(0xFF - (brt >> 8)), (byte)csum, (byte)delay, (byte)iap }));
        Ser.Sleep(100);
        Ser.BaudRate = BaudTransfer;
        var r = ReadPacket();
        Ser.BaudRate = BaudHandshake;
        if (r[0] != 0x8F) throw new StcProtocolException("握手包应答不正确");

        Log("切换到新波特率…");
        WritePacket(Concat(new byte[] { 0x8E }, U16(brt), new[] { (byte)(0xFF - (brt >> 8)), (byte)csum, (byte)delay }));
        Ser.Sleep(100);
        Ser.BaudRate = BaudTransfer;
        r = ReadPacket();
        if (r[0] != 0x8E) throw new StcProtocolException("握手包应答不正确");

        Log("通信测试…");
        var ping = Concat(new byte[] { 0x80, 0x00, 0x00, 0x36, 0x01 }, U16(McuMagic));
        for (int i = 0; i < 4; i++)
        {
            WritePacket(ping);
            Expect(0x80, "通信测试");
        }
    }

    public override void EraseFlash(int eraseSize, int flashSize)
    {
        int blks = (eraseSize + 511) / 512 * 2;
        Log($"擦除 {blks} 个块…");
        WritePacket(new byte[] { 0x84, (byte)blks, 0x33, 0x33, 0x33, 0x33, 0x33, 0x33 });
        Expect(0x80, "擦除");
    }

    public override void ProgramFlash(byte[] data)
    {
        int bs = ProgramBlockSize;
        for (int i = 0; i < data.Length; i += bs)
        {
            Check();
            var block = new byte[bs];
            int n = Math.Min(bs, data.Length - i);
            Array.Copy(data, i, block, 0, n);
            var packet = Concat(new byte[3], U16(i), U16(bs), block);
            int csum = 0;
            foreach (var b in block) csum += b;
            WritePacket(packet);
            var r = ReadPacket();
            if (r.Length < 1 || r[0] != 0x80) throw new StcProtocolException("写入应答不正确");
            if (r.Length < 2 || r[1] != (byte)csum) throw new StcProtocolException($"地址 0x{i:X4} 校验失败");
            ReportProgress(Math.Min(i + bs, data.Length), data.Length);
        }
    }

    public override void ProgramOptions()
    {
        Log("写入选项字节（保持原值）…");
        WritePacket(new byte[] { 0x8D, Msr[0], 0xFF, 0xFF, 0xFF });
        Expect(0x8D, "写选项");
    }
}

/// <summary>STC89/90 新版 BSL（stcgal 中的 stc89a）。</summary>
public class Stc89AProtocol : StcProtocolBase
{
    public Stc89AProtocol(int hs, int baud) : base(hs, baud) { }
    public override StcFamily Family => StcFamily.Stc89A;

    public override byte[] ExtractPayload(byte[] packet)
    {
        int csum = packet[^2] + (packet[^3] << 8);
        int calc = 0;
        for (int i = 2; i < packet.Length - 3; i++) calc += packet[i];
        if (csum != (calc & 0xFFFF)) throw new StcFramingException("校验和不匹配");
        var p = BaseExtractPayload(packet);
        return p[..^1]; // 与 stcgal 一致：只去掉 1 个字节
    }

    public override void WritePacket(byte[] payload, int epilogueLen = 0)
    {
        var head = Concat(PacketStart, new[] { PacketHost }, U16(payload.Length + 6), payload);
        int sum = 0;
        for (int i = 2; i < head.Length; i++) sum += head[i];
        var packet = Concat(head, U16(sum & 0xFFFF), new[] { PacketEnd });
        Dump(packet, false);
        Ser.Write(packet);
    }

    protected override void InitializeOptions(byte[] s)
    {
        if (s.Length < 20) throw new StcProtocolException("状态包中的选项无效");
        Msr = new[] { s[1] };
        Ser.Parity = Parity.Even;
    }

    protected override void InitializeStatus(byte[] s)
    {
        int counter = GetU16(s, 13);
        McuClockHz = 12.0 * counter * BaudHandshake;
        McuBslVersion = BslText(s[17], s[18], s[22] & 0x0F);
        BslVersion = s[17];
    }

    public override void Handshake()
    {
        Log($"切换到 {BaudTransfer} 波特率…");
        int brt = (int)(65536 - PyRound(McuClockHz / (BaudTransfer * 32.0)));
        double actual = McuClockHz / (32.0 * (65536 - brt));
        double err = Math.Abs(BaudTransfer - actual) * 100.0 / BaudTransfer;
        if (err > 5.0) Log($"警告：波特率误差 {err:0.00}%，可能需要降低烧录波特率");
        int iap = 0x80;
        if (McuClockHz < 10e6) iap = 0x83;
        else if (McuClockHz < 30e6) iap = 0x82;
        else if (McuClockHz < 50e6) iap = 0x81;
        WritePacket(Concat(new byte[] { 0x01 }, U16(brt), new[] { (byte)iap }));
        Ser.Sleep(200);
        Expect(0x01, "握手");
        Ser.BaudRate = BaudTransfer;
        Log("通信测试…");
        WritePacket(new byte[] { 0x05, 0x00, 0x00, 0x46, 0xB9 });
        Expect(0x05, "通信测试");
    }

    public override void EraseFlash(int eraseSize, int flashSize)
    {
        Log("擦除全部扇区…");
        WritePacket(new byte[] { 0x03, 0x00, 0x00, 0x46, 0xB9 });
        var r = Expect(0x03, "擦除");
        if (r.Length >= 8) Uid = r[1..8];
    }

    public override void ProgramFlash(byte[] data)
    {
        int bs = ProgramBlockSize;
        int p = 0;
        for (int i = 0; i < data.Length; i += bs)
        {
            Check();
            byte[] head = p == 0 ? new byte[] { 0x22, 0x00, 0x00 } : Concat(new byte[] { 0x02 }, U16(128 * p));
            p++;
            int n = Math.Min(bs, data.Length - i);
            var packet = Concat(head, new byte[] { 0x46, 0xB9 }, data[i..(i + n)]);
            WritePacket(packet);
            Expect(0x02, "写入");
            ReportProgress(Math.Min(i + bs, data.Length), data.Length);
        }
    }

    public override void ProgramOptions()
    {
        Log("写入选项字节（保持原值）…");
        WritePacket(new byte[] { 0x04, 0x00, 0x00, 0x46, 0xB9, Msr[0] });
        Expect(0x04, "写选项");
    }

    public override void Disconnect() => WritePacket(new byte[] { 0xFF });
}

// ───────────────────────────── STC12x052 (stc12a) ─────────────────────────────

public class Stc12AProtocol : Stc89Protocol
{
    public Stc12AProtocol(int hs, int baud) : base(hs, baud) { }
    public override StcFamily Family => StcFamily.Stc12A;
    protected virtual int EraseCountdown => 0x0D;

    protected override void InitializeStatus(byte[] s)
    {
        double counter = 0;
        for (int i = 0; i < 8; i++) counter += GetU16(s, 1 + 2 * i);
        counter /= 8.0;
        McuClockHz = BaudHandshake * counter * 12.0 / 7.0;
        McuBslVersion = BslText(s[17], s[18]);
        BslVersion = s[17];
    }

    protected override (int brt, int brtCsum, int iap, int delay) CalculateBaud() => Stc12Common.CalculateBaud(McuClockHz, BaudTransfer, Log);

    protected override void InitializeOptions(byte[] s)
    {
        if (s.Length < 31) throw new StcProtocolException("状态包中的选项无效");
        Msr = Concat(s[23..26], s[29..30]);
    }

    public override void Handshake()
    {
        Log($"切换到 {BaudTransfer} 波特率：校验…");
        var (brt, csum, iap, delay) = CalculateBaud();
        WritePacket(new byte[] { 0x8F, 0xC0, (byte)brt, 0x3F, (byte)csum, (byte)delay, (byte)iap });
        Ser.Sleep(100);
        Ser.BaudRate = BaudTransfer;
        var r = ReadPacket();
        Ser.BaudRate = BaudHandshake;
        if (r[0] != 0x8F) throw new StcProtocolException("握手包应答不正确");
        Log("切换到新波特率…");
        WritePacket(new byte[] { 0x8E, 0xC0, (byte)brt, 0x3F, (byte)csum, (byte)delay });
        Ser.Sleep(100);
        Ser.BaudRate = BaudTransfer;
        Expect(0x8E, "握手");
        Log("通信测试…");
        var ping = Concat(new byte[] { 0x80, 0x00, 0x00, 0x36, 0x01 }, U16(McuMagic));
        for (int i = 0; i < 4; i++) { WritePacket(ping); Expect(0x80, "通信测试"); }
    }

    public override void EraseFlash(int eraseSize, int flashSize)
    {
        WritePacket(Stc12Common.ErasePacket(eraseSize, flashSize, EraseCountdown, Log));
        Expect(0x80, "擦除");
    }

    public override void ProgramOptions() => Stc12Common.ProgramOptions12A(this, Msr, McuClockHz, BslVersion);

}

internal static class Stc12Common
{
    public static (int, int, int, int) CalculateBaud(double clock, int baud, Action<string> log)
    {
        int brt = (int)(256 - Math.Round(clock / (baud * 16.0), MidpointRounding.ToEven));
        if (brt <= 1 || brt > 255) throw new StcProtocolException("无法设置该烧录波特率，请换一个");
        int csum = (2 * (256 - brt)) & 0xFF;
        double actual = clock / (16.0 * (256 - brt));
        double err = Math.Abs(baud - actual) * 100.0 / baud;
        if (err > 5.0) log($"警告：波特率误差 {err:0.00}%，可能需要降低烧录波特率");
        return (brt, csum, GetIap(clock), 0x80);
    }

    static int GetIap(double clockHz)
    {
        int w = 0x80;
        if (clockHz < 1e6) w = 0x87;
        else if (clockHz < 2e6) w = 0x86;
        else if (clockHz < 3e6) w = 0x85;
        else if (clockHz < 6e6) w = 0x84;
        else if (clockHz < 12e6) w = 0x83;
        else if (clockHz < 20e6) w = 0x82;
        else if (clockHz < 24e6) w = 0x81;
        return w;
    }

    public static byte[] ErasePacket(int eraseSize, int flashSize, int countdown, Action<string> log)
    {
        int blks = (eraseSize + 511) / 512 * 2;
        int size = (flashSize + 511) / 512 * 2;
        log($"擦除 {blks} 个块…");
        var p = new List<byte> { 0x84, 0xFF, 0x00, (byte)blks, 0x00, 0x00, (byte)size, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        for (int i = 0x80; i > countdown; i--) p.Add((byte)i);
        return p.ToArray();
    }

    /// <summary>Stc12AOptionsMixIn.program_options</summary>
    public static void ProgramOptions12A(StcProtocolBase proto, byte[] msr, double clock, int bslVersion)
    {
        uint clk = (uint)(long)clock;
        var p = new List<byte> { 0x8D, msr[0], msr[1], msr[2], 0xFF, msr[3] };
        p.AddRange(new[] { (byte)(clk >> 24), (byte)(clk >> 16), (byte)(clk >> 8), (byte)clk });
        p.Add(msr[3]);
        p.AddRange(new byte[] { 0xFF, msr[0], msr[1], 0xFF, 0xFF, 0xFF, 0xFF, msr[2] });
        p.AddRange(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });
        p.AddRange(new[] { (byte)(clk >> 24), (byte)(clk >> 16), (byte)(clk >> 8), (byte)clk });
        p.AddRange(new byte[] { 0xFF, 0xFF, 0xFF });
        proto.WritePacket(p.ToArray());
        var r = proto.ReadPacket();
        if (r[0] != 0x80) throw new StcProtocolException("写选项应答不正确");
        if (bslVersion >= 0x66)
        {
            proto.WritePacket(new byte[] { 0x50 });
            r = proto.ReadPacket();
            if (r[0] != 0x10) throw new StcProtocolException("写选项应答不正确");
        }
    }
}

// ───────────────────────────── STC10/11/12 ─────────────────────────────

public abstract class Stc12BaseProtocol : StcProtocolBase
{
    protected Stc12BaseProtocol(int hs, int baud) : base(hs, baud) { }
    public override Parity Parity => Parity.Even;
    protected virtual int EraseCountdown => 0x0D;

    public override byte[] ExtractPayload(byte[] packet)
    {
        int csum = GetU16(packet, packet.Length - 3);
        int calc = 0;
        for (int i = 2; i < packet.Length - 3; i++) calc += packet[i];
        if (csum != (calc & 0xFFFF)) throw new StcFramingException("校验和不匹配");
        var p = BaseExtractPayload(packet);
        return p[..^2];
    }

    public override void WritePacket(byte[] payload, int epilogueLen = 0)
    {
        var head = Concat(PacketStart, new[] { PacketHost }, U16(payload.Length + 6), payload);
        int sum = 0;
        for (int i = 2; i < head.Length; i++) sum += head[i];
        var packet = Concat(head, U16(sum & 0xFFFF), new[] { PacketEnd }, Enumerable.Repeat((byte)0x66, epilogueLen).ToArray());
        Dump(packet, false);
        Ser.Write(packet);
    }

    protected override void InitializeStatus(byte[] s)
    {
        double counter = 0;
        for (int i = 0; i < 8; i++) counter += GetU16(s, 1 + 2 * i);
        counter /= 8.0;
        McuClockHz = BaudHandshake * counter * 12.0 / 7.0;
        McuBslVersion = BslText(s[17], s[18]);
        BslVersion = s[17];
    }

    protected override void InitializeOptions(byte[] s)
    {
        if (s.Length < 29) throw new StcProtocolException("状态包中的选项无效");
        Msr = Concat(s[23..26], s[27..28]);
    }

    public override void Handshake()
    {
        var (brt, csum, iap, delay) = Stc12Common.CalculateBaud(McuClockHz, BaudTransfer, Log);
        Log($"切换到 {BaudTransfer} 波特率…");
        WritePacket(Concat(new byte[] { 0x50, 0x00, 0x00, 0x36, 0x01 }, U16(McuMagic)));
        Expect(0x8F, "握手");
        Log("测试新波特率…");
        WritePacket(new byte[] { 0x8F, 0xC0, (byte)brt, 0x3F, (byte)csum, (byte)delay, (byte)iap });
        Ser.Sleep(100);
        Ser.BaudRate = BaudTransfer;
        var r = ReadPacket();
        Ser.BaudRate = BaudHandshake;
        if (r[0] != 0x8F) throw new StcProtocolException("握手包应答不正确");
        Log("切换到新波特率…");
        WritePacket(new byte[] { 0x8E, 0xC0, (byte)brt, 0x3F, (byte)csum, (byte)delay });
        Ser.Sleep(100);
        Ser.BaudRate = BaudTransfer;
        Expect(0x84, "握手");
    }

    public override void EraseFlash(int eraseSize, int flashSize)
    {
        WritePacket(Stc12Common.ErasePacket(eraseSize, flashSize, EraseCountdown, Log));
        var r = Expect(0x00, "擦除");
        if (r.Length >= 8) Uid = r[1..8];
    }

    public override void ProgramFlash(byte[] data)
    {
        int bs = ProgramBlockSize;
        for (int i = 0; i < data.Length; i += bs)
        {
            Check();
            var block = new byte[bs];
            Array.Copy(data, i, block, 0, Math.Min(bs, data.Length - i));
            WritePacket(Concat(new byte[3], U16(i), U16(bs), block));
            Expect(0x00, "写入");
            ReportProgress(Math.Min(i + bs, data.Length), data.Length);
        }
        Log("结束写入…");
        WritePacket(Concat(new byte[] { 0x69, 0x00, 0x00, 0x36, 0x01 }, U16(McuMagic)));
        Expect(0x8D, "结束写入");
    }
}

public class Stc12Protocol : Stc12BaseProtocol
{
    public Stc12Protocol(int hs, int baud) : base(hs, baud) { }
    public override StcFamily Family => StcFamily.Stc12;

    public override void ProgramOptions()
    {
        Log("写入选项字节（保持原值）…");
        var p = new List<byte> { 0x8D, Msr[0], Msr[1], Msr[2], Msr[3], 0xFF, 0xFF, 0xFF, 0xFF, Msr[3], 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
        p.AddRange(U32((long)McuClockHz));
        WritePacket(p.ToArray());
        var r = Expect(0x50, "写选项");
        if (Uid == null && r.Length >= 25) Uid = r[18..25];
    }
}

public class Stc12BProtocol : Stc12BaseProtocol
{
    public Stc12BProtocol(int hs, int baud) : base(hs, baud) { }
    public override StcFamily Family => StcFamily.Stc12B;
    public override void ProgramOptions()
    {
        Log("写入选项字节（保持原值）…");
        Stc12Common.ProgramOptions12A(this, Msr, McuClockHz, BslVersion);
    }
}

// ───────────────────────────── STC15 ─────────────────────────────

public class Stc15Protocol : Stc12Protocol
{
    public Stc15Protocol(int hs, int baud, int trimHz) : base(hs, baud) { TrimFrequency = trimHz; }
    public override StcFamily Family => StcFamily.Stc15;
    public override int ProgramBlockSize => 64;

    /// <summary>用户指定的目标频率（Hz），≤0 表示沿用芯片中已校准的频率。校准后为实际频率。</summary>
    public int TrimFrequency { get; protected set; }
    protected (byte Adj, byte Range) TrimValue;
    protected bool ExternalClock;
    protected int FreqCount24;
    protected int WakeupFreq;

    protected override void InitializeOptions(byte[] s)
    {
        if (s.Length < 38) throw new StcProtocolException("状态包中的选项无效");
        Msr = Concat(s[5..8], s[12..13], s[37..38]);
    }

    protected override void InitializeStatus(byte[] s)
    {
        ExternalClock = (s[7] & 0x01) == 0;
        if (ExternalClock)
        {
            McuClockHz = (double)BaudHandshake * GetU16(s, 13);
        }
        else
        {
            uint hz = (uint)((s[8] << 24) | (s[9] << 16) | (s[10] << 8) | s[11]);
            McuClockHz = hz == 0xFFFFFFFF ? 0 : hz;
        }
        FreqCount24 = s[4];
        WakeupFreq = GetU16(s, 1);
        McuBslVersion = BslText(s[17], s[18], s[22] & 0x0F);
        BslVersion = s[17];
        ExtraInfo.Add($"时钟来源：{(ExternalClock ? "外部晶振" : "内部 IRC")}");
        ExtraInfo.Add($"掉电唤醒定时器频率：{WakeupFreq / 1000.0:0.000} kHz");
    }

    protected (int Trim, int Range)? ChooseRange(byte[] packet, byte[] response, int targetCount)
    {
        var calib = response[2..];
        var challenge = packet[2..];
        int calibLen = response[1];
        if (calib.Length < 2 * calibLen) throw new StcProtocolException("频率校准数据缺失");
        for (int i = 0; i < calibLen - 1; i++)
        {
            int countA = GetU16(calib, 2 * i), countB = GetU16(calib, 2 * i + 2);
            int trimA = challenge[2 * i], trimB = challenge[2 * i + 2], trimRange = challenge[2 * i + 3];
            if ((countA <= targetCount && countB >= targetCount) || (countB <= targetCount && countA >= targetCount))
            {
                if (countB == countA) continue;
                double m = (double)(trimB - trimA) / (countB - countA);
                double n = trimA - m * countA;
                long target = PyRound(m * targetCount + n);
                if (target > 65536 || target < 0) throw new StcProtocolException("频率校准失败");
                return ((int)target, trimRange);
            }
        }
        return null;
    }

    protected ((byte Adj, byte Range) Trim, int Count) ChooseTrim(byte[] packet, byte[] response, int targetCount)
    {
        var calib = response[2..];
        var challenge = packet[2..];
        int calibLen = response[1];
        if (calib.Length < 2 * calibLen) throw new StcProtocolException("频率微调数据缺失");
        (byte, byte)? best = null; int bestCount = 0; int bestDiff = int.MaxValue;
        for (int i = 0; i < calibLen; i++)
        {
            int count = GetU16(calib, 2 * i);
            byte adj = challenge[2 * i], range = challenge[2 * i + 1];
            if (Math.Abs(count - targetCount) < bestDiff)
            {
                bestDiff = Math.Abs(count - targetCount);
                best = (adj, range); bestCount = count;
            }
        }
        if (best == null) throw new StcProtocolException("频率校准失败");
        return (best.Value, bestCount);
    }

    protected virtual void Calibrate()
    {
        if (McuClockHz == 0 && TrimFrequency <= 0) throw new StcProtocolException("芯片未校准过频率，请手动填写目标频率");
        double userSpeed = TrimFrequency > 0 ? TrimFrequency : McuClockHz;
        const double programSpeed = 22118400;
        int targetUser = (int)PyRound(userSpeed / (BaudHandshake / 2.0));
        int targetProg = (int)PyRound(programSpeed / (BaudHandshake / 2.0));

        Log("频率校准（第 1 轮）…");
        var packet = new byte[] { 0x00, 12,
            0x00, 0xC0, 0x80, 0xC0, 0xFF, 0xC0,
            0x00, 0x80, 0x80, 0x80, 0xFF, 0x80,
            0x00, 0x40, 0x80, 0x40, 0xFF, 0x40,
            0x00, 0x00, 0x80, 0x00, 0xC0, 0x00 };
        WritePacket(packet);
        Pulse(0xFE, 1.0);
        var r = ReadPacket();
        if (r.Length < 2 || r[0] != 0x00) throw new StcProtocolException("校准应答不正确");
        var userTrim = ChooseRange(packet, r, targetUser);
        var progTrim = ChooseRange(packet, r, targetProg);
        if (userTrim == null || progTrim == null) throw new StcProtocolException("频率校准不成功（目标频率可能超出范围）");

        Log("频率校准（第 2 轮）…");
        var p2 = new List<byte> { 0x00, 12 };
        for (int i = userTrim.Value.Trim - 3; i < userTrim.Value.Trim + 3; i++) { p2.Add((byte)(i & 0xFF)); p2.Add((byte)userTrim.Value.Range); }
        for (int i = progTrim.Value.Trim - 3; i < progTrim.Value.Trim + 3; i++) { p2.Add((byte)(i & 0xFF)); p2.Add((byte)progTrim.Value.Range); }
        packet = p2.ToArray();
        WritePacket(packet);
        Pulse(0xFE, 1.0);
        r = ReadPacket();
        if (r.Length < 2 || r[0] != 0x00) throw new StcProtocolException("校准应答不正确");
        var (uTrim, uCount) = ChooseTrim(packet, r, targetUser);
        var (pTrim, _) = ChooseTrim(packet, r, targetProg);
        TrimValue = uTrim;
        TrimFrequency = (int)PyRound(uCount * (BaudHandshake / 2.0));
        Log($"校准后频率：{TrimFrequency / 1e6:0.000} MHz");

        Log($"切换到 {BaudTransfer} 波特率…");
        var sw = new List<byte> { 0x01, pTrim.Adj, pTrim.Range };
        if ((McuMagic >> 8) == 0xF2)
        {
            sw.AddRange(U16((int)(65536 - programSpeed / BaudTransfer)));
            sw.AddRange(U16((int)(65536 - programSpeed / 2 * 3 / BaudTransfer)));
        }
        else
        {
            sw.AddRange(U16((int)(65536 - programSpeed / (BaudTransfer * 4.0))));
            sw.Add(uTrim.Range); sw.Add(uTrim.Adj);
        }
        sw.Add((byte)GetIapDelay(programSpeed));
        WritePacket(sw.ToArray());
        Expect(0x01, "切换波特率");
        Ser.Sleep(100);
        Ser.BaudRate = BaudTransfer;
    }

    protected void SwitchBaudExt()
    {
        Log($"切换到 {BaudTransfer} 波特率（外部时钟）…");
        int bauds = (int)(65536 - McuClockHz / BaudTransfer / 4);
        if (bauds >= 65536 || bauds < 0) throw new StcProtocolException("波特率调整失败");
        var p = Concat(new byte[] { 0x01, (byte)FreqCount24, 0x40 }, U16(bauds), new byte[] { 0x00, 0x00, (byte)GetIapDelay(McuClockHz) });
        WritePacket(p);
        Expect(0x01, "切换波特率");
        Ser.Sleep(100);
        Ser.BaudRate = BaudTransfer;
        TrimValue = ((byte)FreqCount24, 0x40);
        TrimFrequency = 24000000;
    }

    public override void Handshake()
    {
        if (ExternalClock) SwitchBaudExt(); else Calibrate();
        var p = BslVersion >= 0x72 ? new byte[] { 0x05, 0x00, 0x00, 0x5A, 0xA5 } : new byte[] { 0x05 };
        WritePacket(p);
        var r = ReadPacket();
        if (r.Length == 1 && r[0] == 0x0F) throw new StcProtocolException("单片机已加密锁定");
        if (r.Length < 1 || r[0] != 0x05) throw new StcProtocolException("握手应答不正确");
    }

    public override void EraseFlash(int eraseSize, int flashSize)
    {
        Log("擦除 Flash…");
        var p = new List<byte> { 0x03, (byte)(eraseSize <= flashSize ? 0x00 : 0x01) };
        if (BslVersion >= 0x72) p.AddRange(new byte[] { 0x00, 0x5A, 0xA5 });
        WritePacket(p.ToArray());
        var r = Expect(0x03, "擦除");
        if (r.Length >= 8) Uid = r[1..8];
        if (Uid == null) throw new StcProtocolException("未收到芯片 UID");
    }

    public override void ProgramFlash(byte[] data)
    {
        int bs = ProgramBlockSize;
        for (int i = 0; i < data.Length; i += bs)
        {
            Check();
            var p = new List<byte> { (byte)(i == 0 ? 0x22 : 0x02) };
            p.AddRange(U16(i));
            if (BslVersion >= 0x72) p.AddRange(new byte[] { 0x5A, 0xA5 });
            int n = Math.Min(bs, data.Length - i);
            p.AddRange(data.AsSpan(i, n).ToArray());
            // 与 stcgal 一致：补齐到 PROGRAM_BLOCKSIZE + 3
            while (p.Count < bs + 3) p.Add(0x00);
            WritePacket(p.ToArray());
            var r = ReadPacket();
            if (r.Length < 2 || r[0] != 0x02 || r[1] != 0x54) throw new StcProtocolException($"地址 0x{i:X4} 写入失败");
            ReportProgress(Math.Min(i + bs, data.Length), data.Length);
        }
        if (BslVersion >= 0x72)
        {
            Log("结束写入…");
            WritePacket(new byte[] { 0x07, 0x00, 0x00, 0x5A, 0xA5 });
            var r = ReadPacket();
            if (r.Length < 2 || r[0] != 0x07 || r[1] != 0x54) throw new StcProtocolException("结束写入应答不正确");
        }
    }

    protected virtual byte[] BuildOptions()
    {
        var p = new List<byte>();
        p.AddRange(Enumerable.Repeat((byte)0xFF, 23));
        int f = TrimFrequency;
        p.AddRange(new[] { (byte)(f >> 24), (byte)0xFF, (byte)(f >> 16), (byte)0xFF, (byte)(f >> 8), (byte)0xFF, (byte)f, (byte)0xFF });
        p.Add(Msr[3]);
        p.AddRange(Enumerable.Repeat((byte)0xFF, 23));
        p.Add(Msr.Length > 4 ? Msr[4] : (byte)0xFF);
        p.AddRange(Enumerable.Repeat((byte)0xFF, 3));
        p.Add(TrimValue.Adj);
        p.Add((byte)(TrimValue.Range + 0x3F));
        p.AddRange(Msr[0..3]);
        return p.ToArray();
    }

    public override void ProgramOptions()
    {
        Log("写入选项字节（保持原值，写入校准频率）…");
        var p = new List<byte> { 0x04, 0x00, 0x00 };
        if (BslVersion >= 0x72) p.AddRange(new byte[] { 0x5A, 0xA5 });
        p.AddRange(BuildOptions());
        WritePacket(p.ToArray());
        var r = ReadPacket();
        if (r.Length < 2 || r[0] != 0x04 || r[1] != 0x54) throw new StcProtocolException("写选项应答不正确");
    }
}

// ───────────────────────────── STC8 ─────────────────────────────

public class Stc8Protocol : Stc15Protocol
{
    public Stc8Protocol(int hs, int baud, int trimHz) : base(hs, baud, trimHz) { }
    public override StcFamily Family => StcFamily.Stc8;
    protected int TrimDivider = 1;

    protected override void InitializeOptions(byte[] s)
    {
        if (s.Length < 17) throw new StcProtocolException("状态包中的选项无效");
        Msr = Concat(s[9..12], s[15..17]);
    }

    protected override void InitializeStatus(byte[] s)
    {
        if (s.Length < 39) throw new StcProtocolException("状态包无效");
        uint hz = (uint)((s[1] << 24) | (s[2] << 16) | (s[3] << 8) | s[4]);
        McuClockHz = hz == 0xFFFFFFFF ? 0 : hz;
        ExternalClock = false;
        WakeupFreq = GetU16(s, 23);
        int vref = GetU16(s, 35);
        McuBslVersion = BslText(s[17], s[18], s[22] & 0x0F);
        BslVersion = s[17];
        ExtraInfo.Add($"掉电唤醒定时器频率：{WakeupFreq / 1000.0:0.000} kHz");
        ExtraInfo.Add($"内部参考电压：{vref} mV");
        if (s.Length >= 40)
            ExtraInfo.Add($"生产日期：{2000 + Bcd(s[37]):0000}-{Bcd(s[38]):00}-{Bcd(s[39]):00}");
    }

    static int Bcd(byte b) => (b >> 4) * 10 + (b & 0x0F);

    protected override void Calibrate()
    {
        if (McuClockHz == 0 && TrimFrequency <= 0) throw new StcProtocolException("芯片未校准过频率，请手动填写目标频率");
        double userSpeed = TrimFrequency > 0 ? TrimFrequency : McuClockHz;
        int targetUser = (int)PyRound(userSpeed / (BaudHandshake / 2.0));

        Log("频率校准（第 1 轮）…");
        var packet = new byte[] { 0x00, 12,
            0x00, 0x00, 23 * 1, 0x00, 23 * 2, 0x00,
            23 * 3, 0x00, 23 * 4, 0x00, 23 * 5, 0x00,
            23 * 6, 0x00, 23 * 7, 0x00, 23 * 8, 0x00,
            23 * 9, 0x00, 23 * 10, 0x00, 255, 0x00 };
        WritePacket(packet);
        Pulse(0xFE, 1.0);
        var r = ReadPacket();
        if (r.Length < 2 || r[0] != 0x00) throw new StcProtocolException("校准应答不正确");
        (int Trim, int Range)? userTrim = null;
        for (int div = 1; div <= 5; div++)
        {
            userTrim = ChooseRange(packet, r, targetUser * div);
            if (userTrim != null) { TrimDivider = div; break; }
        }
        if (userTrim == null) throw new StcProtocolException("频率校准不成功（目标频率可能超出范围）");

        Log("频率校准（第 2 轮）…");
        var p2 = new List<byte> { 0x00, 12 };
        for (int range = 0; range < 4; range++)
            for (int i = userTrim.Value.Trim - 1; i < userTrim.Value.Trim + 2; i++) { p2.Add((byte)(i & 0xFF)); p2.Add((byte)range); }
        packet = p2.ToArray();
        WritePacket(packet);
        Pulse(0xFE, 1.0);
        r = ReadPacket();
        if (r.Length < 2 || r[0] != 0x00) throw new StcProtocolException("校准应答不正确");
        // 注意：stcgal 的 stc8 第 2 轮以未乘分频系数的目标值选择
        var (uTrim, uCount) = ChooseTrim(packet, r, targetUser);
        TrimValue = uTrim;
        TrimFrequency = (int)PyRound(uCount * (BaudHandshake / 2.0) / TrimDivider);
        Log($"校准后频率：{TrimFrequency / 1e6:0.000} MHz");
        SwitchTo24M(uTrim, GetIapDelay(24e6));
    }

    protected void SwitchTo24M((byte Adj, byte Range) uTrim, int iap)
    {
        Log($"切换到 {BaudTransfer} 波特率…");
        var p = new List<byte> { 0x01, 0x00, 0x00 };
        p.AddRange(U16((int)PyRound(65536 - 24e6 / (BaudTransfer * 4.0))));
        p.Add(uTrim.Range); p.Add(uTrim.Adj);
        p.Add((byte)iap);
        WritePacket(p.ToArray());
        Expect(0x01, "切换波特率");
        Ser.BaudRate = BaudTransfer;
    }

    protected override byte[] BuildOptions()
    {
        var p = Enumerable.Repeat((byte)0xFF, 40).ToArray();
        p[3] = 0; p[6] = 0; p[22] = 0;
        U32(TrimFrequency).CopyTo(p, 24);
        p[28] = TrimValue.Adj; p[29] = TrimValue.Range;
        p[30] = (byte)TrimDivider;
        p[32] = Msr[0];
        Array.Copy(Msr, 1, p, 36, 4);
        return p;
    }

    public override void Disconnect() => WritePacket(new byte[] { 0xFF });
}

public class Stc8dProtocol : Stc8Protocol
{
    public Stc8dProtocol(int hs, int baud, int trimHz) : base(hs, baud, trimHz) { }
    public override StcFamily Family => StcFamily.Stc8d;

    protected (int Trim, int Range)? ChooseRange8d(byte[] packet, byte[] response, int targetCount)
    {
        var challenge = packet[2..];
        var calib = response[2..];
        int calibLen = response[1];
        if (calib.Length < 2 * calibLen) throw new StcProtocolException("频率校准数据缺失");
        for (int i = 0; i < calibLen >> 1; i++)
        {
            int countA = GetU16(calib, 4 * i), countB = GetU16(calib, 4 * i + 2);
            int trimA = challenge[4 * i], trimB = challenge[4 * i + 2], trimRange = challenge[4 * i + 3];
            if (countA <= targetCount && countB >= targetCount && countB != countA)
            {
                long target = PyRound((double)(targetCount - countA) * (trimB - trimA) / (countB - countA) + trimA);
                if (target < 6 || target > 255 - 5) throw new StcProtocolException("频率校准失败");
                return ((int)target, trimRange);
            }
        }
        return null;
    }

    protected virtual (int Epi1, int Epi2) Epilogues => (0, 0);
    protected virtual byte[] Round1Packet => new byte[] { 0x00, 0x08,
        0x00, 0x00, 0xFF, 0x00, 0x00, 0x10, 0xFF, 0x10,
        0x00, 0x20, 0xFF, 0x20, 0x00, 0x30, 0xFF, 0x30 };

    protected override void Calibrate()
    {
        if (McuClockHz == 0 && TrimFrequency <= 0) throw new StcProtocolException("芯片未校准过频率，请手动填写目标频率");
        double userSpeed = TrimFrequency > 0 ? TrimFrequency : McuClockHz;
        int targetUser = (int)PyRound(userSpeed / BaudHandshake);

        Log("频率校准（第 1 轮）…");
        var packet = Round1Packet;
        WritePacket(packet, Epilogues.Epi1);
        Pulse(0xFE, 1.0);
        var r = ReadPacket();
        if (r.Length < 2 || r[0] != 0x00) throw new StcProtocolException("校准应答不正确");
        (int Trim, int Range)? userTrim = null;
        for (int div = 1; div <= 5; div++)
        {
            userTrim = ChooseRange8d(packet, r, targetUser * div);
            if (userTrim != null) { TrimDivider = div; break; }
        }
        if (userTrim == null) throw new StcProtocolException("频率校准不成功（目标频率可能超出范围）");

        Log("频率校准（第 2 轮）…");
        var p2 = new List<byte> { 0x00, 0x0C };
        for (int i = -6; i < 6; i++) { p2.Add((byte)(userTrim.Value.Trim + i)); p2.Add((byte)userTrim.Value.Range); }
        packet = p2.ToArray();
        WritePacket(packet, Epilogues.Epi2);
        Pulse(0xFE, 1.0);
        r = ReadPacket();
        if (r.Length < 2 || r[0] != 0x00) throw new StcProtocolException("校准应答不正确");
        var (uTrim, uCount) = ChooseTrim(packet, r, targetUser * TrimDivider);
        TrimValue = uTrim;
        TrimFrequency = (int)PyRound((double)uCount * BaudHandshake / TrimDivider);
        Log($"目标 {userSpeed / 1e6:0.000} MHz，校准后 {TrimFrequency / 1e6:0.000} MHz（{TrimFrequency * 100.0 / userSpeed - 100:+0.000;-0.000}%）");
        SwitchTo24M(uTrim, 0x98);
    }
}

public class Stc8gProtocol : Stc8dProtocol
{
    public Stc8gProtocol(int hs, int baud, int trimHz) : base(hs, baud, trimHz) { }
    public override StcFamily Family => StcFamily.Stc8g;
    protected override (int Epi1, int Epi2) Epilogues => (12, 19);
    protected override byte[] Round1Packet => new byte[] { 0x00, 0x05,
        0x00, 0x00, 0x80, 0x00, 0x00, 0x80, 0x80, 0x80, 0xFF, 0x00 };
}
