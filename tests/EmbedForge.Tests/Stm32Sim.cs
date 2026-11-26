using System.IO.Ports;

namespace EmbedForge.Tests;

/// <summary>模拟 STM32F103（PID 0x410）系统自举程序（AN3155）。</summary>
sealed class Stm32Sim : SimLink
{
    public byte[] Flash = new byte[128 * 1024];
    public const uint Base = 0x08000000;
    public bool Synced;
    public uint? GoAddress;
    public string? Error;
    public bool UseExtendedErase = true;
    public int BusyBytesOnErase = 3;
    public bool ReadProtected;
    public List<string> Log = new();
    public int MassErases, PagesErased;
    readonly Queue<byte> _in = new();
    readonly IEnumerator<int> _machine;

    public Stm32Sim()
    {
        new Random(1).NextBytes(Flash);
        _machine = Machine().GetEnumerator();
        _machine.MoveNext();
    }

    void Ack() => Reply(new[] { (byte)0x79 }, BaudRate, Parity.Even);
    void Nack() => Reply(new[] { (byte)0x1F }, BaudRate, Parity.Even);
    void Out(params byte[] b) => Reply(b, BaudRate, Parity.Even);

    protected override void OnHostBytes(byte[] data)
    {
        if (Parity != Parity.Even) Error ??= "STM32 自举程序要求 8E1（偶校验）";
        foreach (var b in data) _in.Enqueue(b);
        while (_in.Count >= _machine.Current)
            if (!_machine.MoveNext()) break;
    }

    byte Take() => _in.Dequeue();
    byte[] Take(int n) { var r = new byte[n]; for (int i = 0; i < n; i++) r[i] = _in.Dequeue(); return r; }

    IEnumerable<int> Machine()
    {
        // 同步
        while (!Synced)
        {
            yield return 1;
            if (Take() == 0x7F) { Synced = true; Ack(); }
        }
        while (true)
        {
            yield return 2;
            var c = Take(2);
            if ((c[0] ^ c[1]) != 0xFF) { Nack(); Log.Add($"bad cmd {c[0]:X2}"); continue; }
            byte cmd = c[0];
            Log.Add($"cmd {cmd:X2}");
            var cmds = new List<byte> { 0x00, 0x01, 0x02, 0x11, 0x21, 0x31, UseExtendedErase ? (byte)0x44 : (byte)0x43, 0x63, 0x73, 0x82, 0x92 };
            switch (cmd)
            {
                case 0x00:
                    Ack(); Out((byte)cmds.Count); Out(0x22); Out(cmds.ToArray()); Ack();
                    break;
                case 0x01: Ack(); Out(0x22, 0x00, 0x00); Ack(); break;
                case 0x02: Ack(); Out(0x01, 0x04, 0x10); Ack(); break;
                case 0x11:
                    {
                        if (ReadProtected) { Nack(); break; }
                        Ack();
                        yield return 5;
                        var a = Take(5);
                        if ((a[0] ^ a[1] ^ a[2] ^ a[3]) != a[4]) { Nack(); break; }
                        uint addr = (uint)((a[0] << 24) | (a[1] << 16) | (a[2] << 8) | a[3]);
                        Ack();
                        yield return 2;
                        var n = Take(2);
                        if ((n[0] ^ n[1]) != 0xFF) { Nack(); break; }
                        Ack();
                        int len = n[0] + 1;
                        var data = new byte[len];
                        Array.Copy(Flash, addr - Base, data, 0, len);
                        Out(data);
                        break;
                    }
                case 0x31:
                    {
                        Ack();
                        yield return 5;
                        var a = Take(5);
                        if ((a[0] ^ a[1] ^ a[2] ^ a[3]) != a[4]) { Nack(); break; }
                        uint addr = (uint)((a[0] << 24) | (a[1] << 16) | (a[2] << 8) | a[3]);
                        if ((addr & 3) != 0) { Nack(); break; }
                        Ack();
                        yield return 1;
                        int len = _in.Peek() + 1;
                        yield return len + 2;
                        var buf = Take(len + 2);
                        byte cs = 0;
                        for (int i = 0; i < len + 1; i++) cs ^= buf[i];
                        if (cs != buf[^1]) { Nack(); Error ??= "WRITE 校验错误"; break; }
                        for (int i = 0; i < len; i++)
                        {
                            long o = addr - Base + i;
                            if (Flash[o] != 0xFF) Error ??= $"写入未擦除的地址 0x{addr + i:X8}";
                            Flash[o] &= buf[1 + i]; // NOR Flash 只能 1→0
                        }
                        Ack();
                        break;
                    }
                case 0x43:
                case 0x44:
                    {
                        Ack();
                        if (cmd == 0x43)
                        {
                            yield return 1;
                            int n = _in.Peek();
                            if (n == 0xFF) { yield return 2; Take(2); Array.Fill(Flash, (byte)0xFF); MassErases++; Ack(); break; }
                            yield return n + 3;
                            var pl = Take(n + 3);
                            foreach (var pg in pl[1..^1]) { Array.Fill(Flash, (byte)0xFF, pg * 1024, 1024); PagesErased++; }
                            Ack();
                            break;
                        }
                        yield return 2;
                        var hdr = Take(2);
                        if (hdr[0] == 0xFF && hdr[1] == 0xFF)
                        {
                            yield return 1;
                            if (Take() != 0x00) { Nack(); break; }
                            for (int i = 0; i < BusyBytesOnErase; i++) Out(0x76);
                            Array.Fill(Flash, (byte)0xFF); MassErases++;
                            Ack();
                            break;
                        }
                        int cnt = ((hdr[0] << 8) | hdr[1]) + 1;
                        yield return cnt * 2 + 1;
                        var body = Take(cnt * 2 + 1);
                        byte x = (byte)(hdr[0] ^ hdr[1]);
                        for (int i = 0; i < cnt * 2; i++) x ^= body[i];
                        if (x != body[^1]) { Nack(); Error ??= "扩展擦除校验错误"; break; }
                        for (int i = 0; i < cnt; i++)
                        {
                            int pg = (body[2 * i] << 8) | body[2 * i + 1];
                            Array.Fill(Flash, (byte)0xFF, pg * 1024, 1024);
                            PagesErased++;
                        }
                        for (int i = 0; i < BusyBytesOnErase; i++) Out(0x76);
                        Ack();
                        break;
                    }
                case 0x21:
                    {
                        Ack();
                        yield return 5;
                        var a = Take(5);
                        if ((a[0] ^ a[1] ^ a[2] ^ a[3]) != a[4]) { Nack(); break; }
                        GoAddress = (uint)((a[0] << 24) | (a[1] << 16) | (a[2] << 8) | a[3]);
                        Ack();
                        break;
                    }
                default: Nack(); break;
            }
        }
    }
}
