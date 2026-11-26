using System.IO.Ports;

namespace EmbedForge.Tests;

public enum SimFamily { Stc89, Stc12, Stc15, Stc8d }

/// <summary>
/// 模拟 STC 单片机的 ISP 引导程序。按 stcgal 的协议描述实现应答，
/// 并记录烧录结果（Flash 内容、选项字节、波特率切换），供测试断言。
/// </summary>
sealed class StcSim : SimLink
{
    public SimFamily Family { get; }
    public int HsBaud { get; }
    public int TransferBaud { get; }
    public int Magic { get; }
    public double ClockHz { get; }
    public byte Bsl { get; set; }
    public byte[] Flash { get; }
    public List<byte[]> HostPackets { get; } = new();
    public byte[]? OptionsPacket;
    public bool Disconnected;
    public bool Erased;
    public int CurBaud;
    public int PulsesBeforeStatus { get; set; } = 5;
    public bool SendReAckFirst { get; set; }
    public readonly byte[] Uid = { 0x0D, 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB };
    public string? Error;
    readonly List<byte> _buf = new();
    int _pulses;
    bool _statusSent, _reAckDone;
    byte[]? _pendingCalib;
    public int WrittenBytes;

    public StcSim(SimFamily fam, int hs, int transfer, int magic, double clockHz, byte bsl, int flashSize)
    {
        Family = fam; HsBaud = hs; TransferBaud = transfer; Magic = magic; ClockHz = clockHz; Bsl = bsl;
        Flash = Enumerable.Repeat((byte)0x5A, flashSize).ToArray(); // 未擦除的旧数据
        CurBaud = hs;
    }

    int CsumBytes => Family == SimFamily.Stc89 ? 1 : 2;
    bool NeedEven => Family != SimFamily.Stc89;

    // ── 帧 ──
    byte[] Frame(byte[] payload)
    {
        var head = new List<byte> { 0x46, 0xB9, 0x68 };
        int len = payload.Length + 4 + CsumBytes;
        head.Add((byte)(len >> 8)); head.Add((byte)len);
        head.AddRange(payload);
        int sum = 0;
        for (int i = 2; i < head.Count; i++) sum += head[i];
        if (CsumBytes == 1) head.Add((byte)sum);
        else { head.Add((byte)(sum >> 8)); head.Add((byte)sum); }
        head.Add(0x16);
        return head.ToArray();
    }

    void Send(byte[] payload, int? baud = null) => Reply(Frame(payload), baud ?? CurBaud, NeedEven ? Parity.Even : Parity.None);

    // ── 频率模型（用于校准）──
    public double FreqOf(int adj, int range)
    {
        if (Family == SimFamily.Stc15)
        {
            int rank = range switch { 0xC0 => 0, 0x80 => 1, 0x40 => 2, _ => 3 };
            return 4e6 + rank * 10.2e6 + adj * 40e3;
        }
        // STC8H：range 0x00/0x10/0x20/0x30 → 0..3；第2轮用 0..3
        int r = range >= 0x10 ? range >> 4 : range;
        return 16e6 + r * 10.2e6 + adj * 40e3;
    }

    int CountOf(int adj, int range) => Family == SimFamily.Stc15
        ? (int)Math.Round(FreqOf(adj, range) / (HsBaud / 2.0))
        : (int)Math.Round(FreqOf(adj, range) / HsBaud);

    byte[] StatusPayload()
    {
        var s = new byte[Family switch { SimFamily.Stc89 => 23, SimFamily.Stc12 => 31, _ => 48 }];
        switch (Family)
        {
            case SimFamily.Stc89:
            case SimFamily.Stc12:
                {
                    s[0] = Family == SimFamily.Stc89 ? (byte)0x00 : (byte)0x50;
                    int counter = (int)Math.Round(ClockHz * 7 / (HsBaud * 12.0));
                    for (int i = 0; i < 8; i++) { s[1 + 2 * i] = (byte)(counter >> 8); s[2 + 2 * i] = (byte)counter; }
                    s[17] = Bsl; s[18] = (byte)'C';
                    s[19] = 0xFD; // bit0=1 → 12T
                    if (Family == SimFamily.Stc12) { s[23] = 0xF7; s[24] = 0xFB; s[25] = 0xFF; s[27] = 0xFE; }
                    break;
                }
            case SimFamily.Stc15:
                {
                    s[0] = 0x50;
                    s[1] = 0x90; s[2] = 0x2E;                // 唤醒频率
                    s[4] = 0x7B;                             // 24MHz 预校准值
                    s[5] = 0xA1; s[6] = 0xB2; s[7] = 0xC3 | 0x01; // msr0..2，bit0=1 内部时钟
                    uint hz = (uint)ClockHz;
                    s[8] = (byte)(hz >> 24); s[9] = (byte)(hz >> 16); s[10] = (byte)(hz >> 8); s[11] = (byte)hz;
                    s[12] = 0xD4;                            // msr3
                    s[17] = Bsl; s[18] = (byte)'S'; s[22] = 0x01;
                    s[37] = 0xE5;                            // msr4
                    break;
                }
            case SimFamily.Stc8d:
                {
                    s[0] = 0x50;
                    uint hz = (uint)ClockHz;
                    s[1] = (byte)(hz >> 24); s[2] = (byte)(hz >> 16); s[3] = (byte)(hz >> 8); s[4] = (byte)hz;
                    s[9] = 0x11; s[10] = 0x22; s[11] = 0x33; s[15] = 0x44; s[16] = 0x55;
                    s[17] = Bsl; s[18] = (byte)'U'; s[22] = 0x02;
                    s[23] = 0x8C; s[24] = 0xA0;              // 唤醒频率
                    s[35] = 0x04; s[36] = 0xD2;              // 1234 mV
                    s[37] = 0x21; s[38] = 0x09; s[39] = 0x18;
                    break;
                }
        }
        s[20] = (byte)(Magic >> 8); s[21] = (byte)Magic;
        return s;
    }

    protected override void OnHostBytes(byte[] data)
    {
        foreach (var b in data) _buf.Add(b);
        while (true)
        {
            // 丢弃帧外的同步字节
            while (_buf.Count > 0 && _buf[0] != 0x46)
            {
                byte b = _buf[0];
                _buf.RemoveAt(0);
                if (b == 0x7F) OnSync();
                else if (b == 0xFE && _pendingCalib != null) { Send(_pendingCalib); _pendingCalib = null; }
            }
            if (_buf.Count < 5) return;
            if (_buf[1] != 0xB9 || _buf[2] != 0x6A) { Error ??= "上位机帧头错误"; _buf.RemoveAt(0); continue; }
            int len = (_buf[3] << 8) | _buf[4];
            if (_buf.Count < len + 2) return;
            var pkt = _buf.GetRange(0, len + 2).ToArray();
            _buf.RemoveRange(0, len + 2);
            // 跳过 STC8G 的 0x66 尾巴
            while (_buf.Count > 0 && _buf[0] == 0x66) _buf.RemoveAt(0);
            if (pkt[^1] != 0x16) { Error ??= "上位机帧尾错误"; continue; }
            int sum = 0;
            for (int i = 2; i < pkt.Length - 1 - CsumBytes; i++) sum += pkt[i];
            bool ok = CsumBytes == 1 ? pkt[^2] == (byte)sum : ((pkt[^3] << 8) | pkt[^2]) == (sum & 0xFFFF);
            if (!ok) { Error ??= "上位机校验和错误"; continue; }
            if (BaudRate != CurBaud) { Error ??= $"上位机以 {BaudRate} 发送，但单片机处于 {CurBaud}"; continue; }
            if (_statusSent && NeedEven && Parity != Parity.Even && !(pkt[5] == 0x80 && pkt.Length == 9))
            { Error ??= "上位机未使用偶校验"; continue; }
            var payload = pkt[5..^(1 + CsumBytes)];
            HostPackets.Add(payload);
            Handle(payload);
        }
    }

    void OnSync()
    {
        _pulses++;
        if (!_statusSent && _pulses >= PulsesBeforeStatus)
        {
            if (SendReAckFirst && !_reAckDone) { Send(new byte[] { 0x80, 0x00 }); _reAckDone = true; _pulses = 0; PulsesBeforeStatus = 1; return; }
            _statusSent = true;
            Send(StatusPayload());
        }
    }

    void Handle(byte[] p)
    {
        byte cmd = p[0];
        switch (Family)
        {
            case SimFamily.Stc89: Handle89(p); break;
            case SimFamily.Stc12: Handle12(p); break;
            default: Handle15(p); break;
        }
        _ = cmd;
    }

    void Store(int addr, byte[] data)
    {
        for (int i = 0; i < data.Length && addr + i < Flash.Length; i++)
        {
            if (!Erased) { Error ??= "未擦除就写入"; }
            Flash[addr + i] = data[i];
        }
        WrittenBytes += data.Length;
    }

    void Handle89(byte[] p)
    {
        switch (p[0])
        {
            case 0x8F:
                {
                    int brt = (p[1] << 8) | p[2];
                    int expect = 65536 - (int)Math.Round(ClockHz / (TransferBaud * 32.0), MidpointRounding.ToEven);
                    if (brt != expect) Error ??= $"STC89 BRT 错误 {brt:X4} != {expect:X4}";
                    Send(new byte[] { 0x8F }, TransferBaud); // 以新波特率回应测试包
                    break;
                }
            case 0x8E: CurBaud = TransferBaud; Send(new byte[] { 0x8E }); break;
            case 0x80: Send(new byte[] { 0x80 }); break;
            case 0x84: Erased = true; Array.Fill(Flash, (byte)0xFF); Send(new byte[] { 0x80 }); break;
            case 0x00:
                {
                    int addr = (p[3] << 8) | p[4];
                    int size = (p[5] << 8) | p[6];
                    var data = p[7..(7 + size)];
                    Store(addr, data);
                    int cs = 0; foreach (var b in data) cs += b;
                    Send(new byte[] { 0x80, (byte)cs });
                    break;
                }
            case 0x8D: OptionsPacket = p; Send(new byte[] { 0x8D }); break;
            case 0x82: Disconnected = true; break;
            default: Error ??= $"STC89：未知命令 {p[0]:X2}"; break;
        }
    }

    void Handle12(byte[] p)
    {
        switch (p[0])
        {
            case 0x50: Send(new byte[] { 0x8F }); break;
            case 0x8F:
                {
                    int brt = p[2];
                    int expect = 256 - (int)Math.Round(ClockHz / (TransferBaud * 16.0), MidpointRounding.ToEven);
                    if (brt != expect) Error ??= $"STC12 BRT 错误 {brt:X2} != {expect:X2}";
                    Send(new byte[] { 0x8F }, TransferBaud);
                    break;
                }
            case 0x8E: CurBaud = TransferBaud; Send(new byte[] { 0x84 }); break;
            case 0x84:
                Erased = true; Array.Fill(Flash, (byte)0xFF);
                Send(new byte[] { 0x00 }.Concat(Uid).ToArray());
                break;
            case 0x00:
                {
                    int addr = (p[3] << 8) | p[4];
                    int size = (p[5] << 8) | p[6];
                    Store(addr, p[7..(7 + size)]);
                    Send(new byte[] { 0x00 });
                    break;
                }
            case 0x69: Send(new byte[] { 0x8D }); break;
            case 0x8D: OptionsPacket = p; Send(new byte[] { 0x50 }.Concat(new byte[30]).ToArray()); break;
            case 0x82: Disconnected = true; break;
            default: Error ??= $"STC12：未知命令 {p[0]:X2}"; break;
        }
    }

    public (int Adj, int Range)? LastSwitchUserTrim;
    public int LastSwitchReload;

    void Handle15(byte[] p)
    {
        bool ext = Bsl >= 0x72;
        switch (p[0])
        {
            case 0x00: // 频率校准挑战
                {
                    int n = p[1];
                    var resp = new List<byte> { 0x00, (byte)n };
                    for (int i = 0; i < n; i++)
                    {
                        int c = CountOf(p[2 + 2 * i], p[3 + 2 * i]);
                        resp.Add((byte)(c >> 8)); resp.Add((byte)c);
                    }
                    _pendingCalib = resp.ToArray(); // 收到 0xFE 后才回应
                    break;
                }
            case 0x01:
                {
                    if (Family == SimFamily.Stc15)
                    {
                        // [01, prog_adj, prog_range, reload(2), user_range, user_adj, iap]
                        double progFreq = FreqOf(p[1], p[2]);
                        if (Math.Abs(progFreq - 22118400) > 200e3) Error ??= $"STC15 编程频率偏差过大：{progFreq}";
                        LastSwitchReload = (p[3] << 8) | p[4];
                        LastSwitchUserTrim = (p[6], p[5]);
                    }
                    else
                    {
                        // [01 00 00 reload(2) range adj iap]
                        LastSwitchReload = (p[3] << 8) | p[4];
                        LastSwitchUserTrim = (p[6], p[5]);
                        if (p[7] != 0x98) Error ??= "STC8D IAP 等待值应为 0x98";
                    }
                    Send(new byte[] { 0x01 });
                    CurBaud = TransferBaud;
                    break;
                }
            case 0x05:
                if (ext && !(p.Length == 5 && p[3] == 0x5A && p[4] == 0xA5)) Error ??= "0x05 缺少 5A A5";
                Send(new byte[] { 0x05 });
                break;
            case 0x03:
                Erased = true; Array.Fill(Flash, (byte)0xFF);
                Send(new byte[] { 0x03 }.Concat(Uid).ToArray());
                break;
            case 0x22:
            case 0x02:
                {
                    int addr = (p[1] << 8) | p[2];
                    int off = ext ? 5 : 3;
                    if (ext && (p[3] != 0x5A || p[4] != 0xA5)) Error ??= "写入包缺少 5A A5";
                    if ((p[0] == 0x22) != (addr == 0)) Error ??= "首包命令应为 0x22";
                    Store(addr, p[off..(off + 64)]);
                    Send(new byte[] { 0x02, 0x54 });
                    break;
                }
            case 0x07: Send(new byte[] { 0x07, 0x54 }); break;
            case 0x04: OptionsPacket = p; Send(new byte[] { 0x04, 0x54 }); break;
            case 0x80 when !_statusSent: break; // 再次应答包
            case 0x82:
            case 0xFF: Disconnected = true; break;
            default: Error ??= $"STC15/8：未知命令 {p[0]:X2}"; break;
        }
    }
}
