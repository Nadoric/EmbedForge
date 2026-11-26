using System.Numerics;
using System.Text;
using EmbedForge.Core.Checksums;
using EmbedForge.Core.External;
using EmbedForge.Core.Hex;
using EmbedForge.Core.Serial;
using EmbedForge.Core.Stc;
using EmbedForge.Core.Stm32;
using EmbedForge.Core.Tools;
using EmbedForge.Tests;

Console.OutputEncoding = Encoding.UTF8;
TextEncodings.EnsureRegistered();

T.Group("CRC / 校验和");
var check = Encoding.ASCII.GetBytes("123456789");
foreach (var alg in CrcCatalog.All)
    T.Eq(alg.Check, alg.Compute(check), $"{alg.Name} 校验值");
T.Eq((byte)0xDD, SimpleChecksum.Sum8(check), "Sum8");
T.Eq((ushort)0x01DD, SimpleChecksum.Sum16(check), "Sum16");
T.Eq((byte)0x31, SimpleChecksum.Xor8(check), "XOR8");
T.Eq((byte)0x23, SimpleChecksum.Lrc(check), "LRC");
T.Bytes(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0xC5, 0xCD }, ChecksumAppender.Append(AppendChecksum.Crc16ModbusLE, new byte[] { 1, 3, 0, 0, 0, 0x0A }), "Modbus CRC 追加（低字节在前）");
T.Bytes(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0xCD, 0xC5 }, ChecksumAppender.Append(AppendChecksum.Crc16ModbusBE, new byte[] { 1, 3, 0, 0, 0, 0x0A }), "Modbus CRC 追加（高字节在前）");
T.Bytes(new byte[] { 0x26, 0x39, 0xF4, 0xCB }, ChecksumAppender.Compute(AppendChecksum.Crc32LE, check), "CRC32 追加");

T.Group("HEX 字符串");
T.Bytes(new byte[] { 0xA1, 0xB2, 0x0C, 0xFF }, HexCodec.Parse("a1 B2,0x0C ffh"), "宽松解析");
T.Bytes(new byte[] { 0x12, 0x34, 0x56 }, HexCodec.Parse("123456"), "连续写法");
T.Bytes(new byte[] { 0x01, 0x02 }, HexCodec.Parse("1 2"), "单个半字节");
T.Ok(!HexCodec.TryParse("12 G4", out _, out var herr) && herr.Contains("G4"), "非法字符报错");
T.Eq("01 AB FF", HexCodec.Format(new byte[] { 1, 0xAB, 0xFF }), "格式化");
T.Eq("A\r\nB\x01\\", HexCodec.Unescape("A\\r\\nB\\x01\\\\"), "转义");
T.Ok(HexCodec.Dump(Encoding.ASCII.GetBytes("Hello, EmbedForge!"), 0x100).StartsWith("00000100  48 65 6C 6C"), "十六进制查看");

T.Group("Intel HEX");
T.Run("解析与往返", () =>
{
    var data = new byte[300];
    for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 7);
    var text = IntelHex.FromBinary(data, 0x0800FFF0, 16, 0x08000101);
    T.Ok(text.Contains(":020000040800F2"), "04 扩展线性地址记录");
    T.Ok(text.Contains(":020000040801F1"), "跨 64K 边界切换");
    var img = IntelHex.Parse(text);
    T.Eq(1, img.Segments.Count, "合并为 1 段");
    T.Eq(0x0800FFF0u, img.MinAddress, "最低地址");
    T.Eq((uint?)0x08000101, img.StartAddress, "05 起始地址");
    T.Bytes(data, img.ToBinary(), "数据一致");
});
T.Run("8051 典型 HEX", () =>
{
    string hex = ":03000000020800F3\r\n:0C080000787FE4F6D8FD75810702000047\r\n:00000001FF\r\n";
    var img = IntelHex.Parse(hex);
    T.Eq(2, img.Segments.Count, "两段");
    var bin = img.ToBinary(0);
    T.Eq(0x080C, bin.Length, "镜像长度");
    T.Eq((byte)0x02, bin[0], "LJMP");
    T.Eq((byte)0xFF, bin[0x100], "空隙填充 0xFF");
    T.Eq((byte)0x78, bin[0x800], "第二段");
});
T.Throws<InvalidDataException>(() => IntelHex.Parse(":03000000020800F4\r\n"), "校验和错误");
T.Throws<InvalidDataException>(() => IntelHex.Parse("03000000020800F3"), "缺冒号");
T.Run("02 段地址记录", () =>
{
    var img = IntelHex.Parse(":020000021000EC\r\n:0100000055AA\r\n:00000001FF\r\n");
    T.Eq(0x10000u, img.MinAddress, "段地址 0x1000*16");
});

T.Group("进制 / 浮点 / ASCII");
T.Ok(NumberBase.TryParse("0xFF", 10, out var v1) && v1 == 255, "0x 前缀");
T.Ok(NumberBase.TryParse("1010_1010", 2, out var v2) && v2 == 0xAA, "二进制+下划线");
T.Ok(NumberBase.TryParse("7Fh", 10, out var v3) && v3 == 127, "h 后缀");
T.Ok(!NumberBase.TryParse("19", 8, out _), "八进制非法位");
T.Eq("FFFFFF85", NumberBase.ToRadix(NumberBase.ToUnsigned(-123, 32), 16), "负数补码");
T.Eq(new BigInteger(-123), NumberBase.ToSigned(0xFFFFFF85, 32), "补码转有符号");
T.Eq("1 0101 0101", NumberBase.GroupBinary("101010101"), "二进制分组");
T.Bytes(new byte[] { 0x3F, 0x80, 0x00, 0x00 }, Ieee754.FloatToBytes(1.0f, Ieee754.ByteOrder.ABCD), "1.0f 大端");
T.Bytes(new byte[] { 0x00, 0x00, 0x80, 0x3F }, Ieee754.FloatToBytes(1.0f, Ieee754.ByteOrder.DCBA), "1.0f 小端");
T.Bytes(new byte[] { 0x00, 0x00, 0x3F, 0x80 }, Ieee754.FloatToBytes(1.0f, Ieee754.ByteOrder.CDAB), "1.0f CDAB");
T.Bytes(new byte[] { 0x80, 0x3F, 0x00, 0x00 }, Ieee754.FloatToBytes(1.0f, Ieee754.ByteOrder.BADC), "1.0f BADC");
T.Eq(3.14159f, Ieee754.BytesToFloat(Ieee754.FloatToBytes(3.14159f, Ieee754.ByteOrder.CDAB), Ieee754.ByteOrder.CDAB), "CDAB 往返");
T.Eq(-2.5, Ieee754.BytesToDouble(HexCodec.Parse("C004000000000000"), Ieee754.ByteOrder.ABCD), "双精度");
T.Bytes(HexCodec.Parse("00 00 00 00 00 00 04 C0"), Ieee754.DoubleToBytes(-2.5, Ieee754.ByteOrder.DCBA), "双精度小端");
T.Eq(128, AsciiTable.Rows.Count, "ASCII 128 行");
T.Eq("A", AsciiTable.Rows[65].Char, "A");
T.Eq("CR", AsciiTable.Rows[13].Char, "CR");

T.Group("8051 波特率 / 定时器");
var r1 = Mcs51Calc.Baud(11.0592e6, 9600, Mcs51Calc.BaudMode.T1Mode2_12T, false);
T.Eq(0xFD, r1.Reload, "11.0592MHz 9600 TH1=FD");
T.Ok(Math.Abs(r1.ErrorPercent) < 1e-9, "零误差");
var r2 = Mcs51Calc.Baud(12e6, 9600, Mcs51Calc.BaudMode.T1Mode2_12T, true);
T.Eq(0xF9, r2.Reload, "12MHz 9600 SMOD=1 TH1=F9");
T.Ok(Math.Abs(r2.ErrorPercent + 6.99) < 0.01, "12MHz 误差约 -6.99%");
var r3 = Mcs51Calc.Baud(11.0592e6, 115200, Mcs51Calc.BaudMode.Stc16Bit_1T, false);
T.Eq(0xFFE8, r3.Reload, "STC15 1T 115200 = FFE8");
var r4 = Mcs51Calc.Baud(11.0592e6, 9600, Mcs51Calc.BaudMode.T2_8052, false);
T.Eq(0xFFDC, r4.Reload, "8052 T2 9600 = FFDC");
T.Ok(Mcs51Calc.BaudCode(r1, Mcs51Calc.BaudMode.T1Mode2_12T, false, 11.0592e6, 9600).Contains("TH1 = 0xFD"), "生成代码");
var t1 = Mcs51Calc.Timer16(12e6, 1000, false);
T.Eq(0xFC18, t1.Reload, "12MHz 12T 1ms = FC18");
var t2 = Mcs51Calc.Timer16(11.0592e6, 1000, true);
T.Eq(65536 - 11059, t2.Reload, "11.0592MHz 1T 1ms");
T.Ok(!Mcs51Calc.Timer16(12e6, 100000, false).Ok, "超出范围");

T.Group("电阻 / LED");
var c = Electronics.Colors;
var (ohm, tol) = Electronics.Resistor(new[] { c[1], c[0] }, c[2], c[10]);
T.Eq(1000.0, ohm, "棕黑红 = 1kΩ");
T.Eq((double?)5, tol, "金 = ±5%");
T.Eq("4.7 kΩ", Electronics.FormatOhms(Electronics.Resistor(new[] { c[4], c[7] }, c[2], null).Ohms), "黄紫红 = 4.7kΩ");
var led = Electronics.Led(5, 2, 20);
T.Eq(150.0, Math.Round(led.Ohms, 6), "5V/2V/20mA = 150Ω");
T.Eq(150.0, led.E24Ohms, "E24 = 150Ω");
T.Eq(330.0, Electronics.NextE24(310), "E24 向上取 330");
T.Ok(!Electronics.Led(3.3, 3.2, 20, 2).Ok, "电压不足");

T.Group("Modbus RTU");
T.Bytes(HexCodec.Parse("01 03 00 00 00 0A C5 CD"), ModbusRtu.BuildRead(1, 3, 0, 10), "03 读保持寄存器");
T.Bytes(HexCodec.Parse("01 05 00 00 FF 00 8C 3A"), ModbusRtu.BuildWriteCoil(1, 0, true), "05 写线圈");
T.Bytes(HexCodec.Parse("01 06 00 01 00 03 98 0B"), ModbusRtu.BuildWriteRegister(1, 1, 3), "06 写寄存器");
var mreg = ModbusRtu.BuildWriteRegisters(1, 1, new ushort[] { 0x000A, 0x0102 });
T.Bytes(HexCodec.Parse("01 10 00 01 00 02 04 00 0A 01 02 92 30"), mreg, "10 写多个寄存器");
var mcoil = ModbusRtu.BuildWriteCoils(1, 0x13, new[] { true, false, true, true, false, false, true, true, true, false });
T.Bytes(HexCodec.Parse("01 0F 00 13 00 0A 02 CD 01"), mcoil[..^2], "0F 写多个线圈");
var parsed = ModbusRtu.Parse(HexCodec.Parse("01 03 04 00 0A 01 02 " + CrcHex("01 03 04 00 0A 01 02")));
T.Ok(parsed.Contains("响应") && parsed.Contains("寄存器[1] = 258"), "解析 03 响应");
T.Ok(ModbusRtu.Parse(HexCodec.Parse("01 03 00 00 00 0A C5 CD")).Contains("请求"), "解析 03 请求");
T.Ok(ModbusRtu.Parse(HexCodec.Parse("01 03 00 00 00 0A C5 CE")).Contains("错误"), "CRC 错误识别");
T.Ok(ModbusRtu.Parse(HexCodec.Parse("01 83 02 C0 F1")).Contains("非法数据地址"), "异常响应");
T.Throws<ArgumentException>(() => ModbusRtu.BuildRead(1, 3, 0, 200), "数量超限");

T.Group("串口收发编码");
T.Bytes(new byte[] { 0x41, 0x42, 0x0D, 0x0A }, SendBuilder.Build("AB", false, Encoding.ASCII, false, AppendChecksum.None, NewlineMode.CrLf), "文本+CRLF");
T.Bytes(HexCodec.Parse("01 03 00 00 00 0A C5 CD"), SendBuilder.Build("01 03 00 00 00 0A", true, Encoding.ASCII, false, AppendChecksum.Crc16ModbusLE, NewlineMode.None), "HEX+Modbus CRC");
T.Bytes(new byte[] { 0xC4, 0xE3, 0xBA, 0xC3 }, SendBuilder.Build("你好", false, TextEncodings.Get("GBK"), false, AppendChecksum.None, NewlineMode.None), "GBK 编码");
T.Bytes(new byte[] { 0xE4, 0xBD, 0xA0 }, SendBuilder.Build("你", false, TextEncodings.Get("UTF-8"), false, AppendChecksum.None, NewlineMode.None), "UTF-8 编码");
T.Bytes(new byte[] { 0x41, 0xFF, 0x0A }, SendBuilder.Build("A\\xFF\\n", false, TextEncodings.Get("GBK"), true, AppendChecksum.None, NewlineMode.None), "转义原始字节");
T.Run("分帧器", () =>
{
    var fr = new RxFramer { TextMode = true, IdleMs = 30 };
    var t0 = new DateTime(2026, 1, 1, 0, 0, 0);
    var f = fr.Feed(Encoding.ASCII.GetBytes("hello\r\nwor"), t0).ToList();
    T.Eq(1, f.Count, "遇换行出一行");
    T.Eq("hello", RxFormatter.Format(f[0].Data, false, Encoding.ASCII), "去行尾");
    T.Ok(fr.Poll(t0.AddMilliseconds(10)) == null, "未空闲不输出");
    var p = fr.Poll(t0.AddMilliseconds(50));
    T.Eq("wor", p == null ? "" : Encoding.ASCII.GetString(p.Data), "空闲超时输出");
    var hx = new RxFramer { TextMode = false, IdleMs = 20 };
    T.Eq(0, hx.Feed(new byte[] { 1, 2, 0x0A }, t0).Count(), "HEX 模式不按换行分");
    T.Eq(1, hx.Feed(new byte[] { 3 }, t0.AddMilliseconds(25)).Count(), "间隔超过阈值分包");
    T.Eq("01 02 0A", RxFormatter.Format(new byte[] { 1, 2, 0x0A }, true, Encoding.ASCII), "HEX 显示");
    T.Eq("A·B", RxFormatter.Format(new byte[] { 0x41, 0x01, 0x42 }, false, Encoding.ASCII), "控制字符可见化");
});

T.Group("STC 型号库");
T.Ok(StcModelDb.Count > 1000, $"型号数量 {StcModelDb.Count}");
T.Eq("STC89C52", StcModelDb.Find(0xF051)?.Name, "STC89C52");
T.Eq(StcFamily.Stc89, StcModelDb.DetectFamily("STC89C52RC"), "89 协议");
T.Eq(StcFamily.Stc12, StcModelDb.DetectFamily("STC12C5A60S2"), "12 协议");
T.Eq(StcFamily.Stc12A, StcModelDb.DetectFamily("STC12C2052"), "12A 协议");
T.Eq(StcFamily.Stc15, StcModelDb.DetectFamily("IAP15W4K58S4"), "15 协议");
T.Eq(StcFamily.Stc15A, StcModelDb.DetectFamily("STC15F104E"), "15A 协议");
T.Eq(StcFamily.Stc8d, StcModelDb.DetectFamily("STC8H8K64U"), "8H → stc8d");
T.Eq(StcFamily.Stc8g, StcModelDb.DetectFamily("STC8G1K08"), "8G");
T.Eq(StcFamily.Stc8g, StcModelDb.DetectFamily("STC8H1K08"), "8H1K → stc8g");
T.Eq(StcFamily.Stc8, StcModelDb.DetectFamily("STC8A8K64S4A12"), "8A");

static byte[] Image(int n, int seed)
{
    var r = new Random(seed);
    var b = new byte[n];
    r.NextBytes(b);
    return b;
}

static void RunStc(string name, StcSim sim, StcSettings s, byte[] image, StcFamily expectFamily, Action<StcSim, StcProgrammer, StcChipInfo>? extra = null)
{
    T.Run(name, () =>
    {
        var logs = new List<string>();
        int lastProgress = 0;
        var cb = new StcCallbacks { Log = logs.Add, Progress = (cur, tot) => lastProgress = cur };
        var prog = new StcProgrammer(sim, s, cb);
        var info = prog.Connect();
        T.Eq(expectFamily, info.Family, $"{name}：协议识别");
        prog.Program(image);
        T.Eq((string?)null, sim.Error, $"{name}：模拟器无协议错误");
        T.Eq(0, sim.GarbageReads, $"{name}：无波特率错位读取");
        T.Ok(sim.Erased, $"{name}：已擦除");
        T.Ok(sim.Flash.AsSpan(0, image.Length).SequenceEqual(image), $"{name}：Flash 内容一致");
        int padded = (image.Length + 511) / 512 * 512;
        T.Ok(sim.Flash.AsSpan(image.Length, padded - image.Length).ToArray().All(b => b == 0xFF), $"{name}：512 字节对齐填充 0xFF");
        T.Eq(padded, lastProgress, $"{name}：进度到 100%");
        T.Ok(sim.OptionsPacket != null, $"{name}：写入了选项");
        T.Ok(sim.Disconnected, $"{name}：发送了断开/复位命令");
        T.Eq(s.TransferBaud, sim.BaudRate, $"{name}：最终处于烧录波特率");
        extra?.Invoke(sim, prog, info);
    });
}

T.Group("STC 协议（模拟单片机）");
RunStc("STC89C52 @11.0592MHz", new StcSim(SimFamily.Stc89, 2400, 19200, 0xF051, 11.0592e6, 0x44, 16384),
    new StcSettings { HandshakeBaud = 2400, TransferBaud = 19200 }, Image(3000, 1), StcFamily.Stc89, (sim, p, info) =>
    {
        T.Ok(Math.Abs(info.ClockHz - 11.0592e6) < 5e3, "STC89：频率换算");
        T.Eq("4.4C", info.BslVersion, "STC89：BSL 版本");
        T.Eq((byte)0xFD, sim.OptionsPacket![1], "STC89：选项字节原样写回");
        T.Eq(4, sim.HostPackets.Count(x => x[0] == 0x80), "STC89：4 次通信测试");
    });

RunStc("STC12C5A60S2 @22.1184MHz", new StcSim(SimFamily.Stc12, 2400, 57600, 0xD17E, 22.1184e6, 0x62, 65536),
    new StcSettings { HandshakeBaud = 2400, TransferBaud = 57600 }, Image(10000, 2), StcFamily.Stc12, (sim, p, info) =>
    {
        var o = sim.OptionsPacket!;
        T.Bytes(new byte[] { 0x8D, 0xF7, 0xFB, 0xFF, 0xFE }, o[..5], "STC12：选项字节原样写回");
        T.Eq("0D0123456789AB", p.Info().Uid, "STC12：UID");
        T.Ok(sim.HostPackets.Any(x => x[0] == 0x69), "STC12：发送结束写入包");
    });

RunStc("IAP15W4K58S4 内部 IRC 11.0592MHz", new StcSim(SimFamily.Stc15, 2400, 115200, 0xF569, 11.0592e6, 0x73, 60416) { SendReAckFirst = true },
    new StcSettings { HandshakeBaud = 2400, TransferBaud = 115200 }, Image(5000, 3), StcFamily.Stc15, (sim, p, info) =>
    {
        var o = sim.OptionsPacket!;
        // [04 00 00 5A A5] + 64 字节选项
        T.Eq(5 + 64, o.Length, "STC15：选项包长度");
        var opt = o[5..];
        int f = (opt[23] << 24) | (opt[25] << 16) | (opt[27] << 8) | opt[29];
        T.Ok(Math.Abs(f - 11.0592e6) < 30e3, $"STC15：校准频率写入选项（{f}）");
        T.Bytes(new byte[] { 0xA1, 0xB2, 0xC3 | 0x01 }, opt[^3..], "STC15：MSR0..2 原样");
        T.Eq((byte)0xD4, opt[31], "STC15：MSR3 原样");
        T.Eq((byte)0xE5, opt[55], "STC15：MSR4 原样");
        T.Ok(sim.LastSwitchUserTrim != null && Math.Abs(sim.FreqOf(sim.LastSwitchUserTrim.Value.Adj, sim.LastSwitchUserTrim.Value.Range) - 11.0592e6) < 30e3, "STC15：用户频率微调值");
        T.Eq(65536 - (int)(22118400 / (115200 * 4.0)), sim.LastSwitchReload, "STC15：编程波特率重装值");
        T.Ok(sim.HostPackets.Any(x => x[0] == 0x07), "STC15 BSL7.2+：结束写入包");
    });

RunStc("IAP15W4K58S4 指定 24MHz", new StcSim(SimFamily.Stc15, 2400, 115200, 0xF569, 11.0592e6, 0x73, 60416),
    new StcSettings { HandshakeBaud = 2400, TransferBaud = 115200, TrimKHz = 24000 }, Image(1024, 4), StcFamily.Stc15, (sim, p, info) =>
    {
        var opt = sim.OptionsPacket![5..];
        int f = (opt[23] << 24) | (opt[25] << 16) | (opt[27] << 8) | opt[29];
        T.Ok(Math.Abs(f - 24e6) < 30e3, $"STC15：按指定频率校准（{f}）");
    });

RunStc("STC8H8K64U 24MHz", new StcSim(SimFamily.Stc8d, 2400, 115200, 0xF784, 24e6, 0x72, 65536),
    new StcSettings { HandshakeBaud = 2400, TransferBaud = 115200 }, Image(20000, 5), StcFamily.Stc8d, (sim, p, info) =>
    {
        var opt = sim.OptionsPacket![5..];
        T.Eq(40, opt.Length, "STC8：选项 40 字节");
        int f = (opt[24] << 24) | (opt[25] << 16) | (opt[26] << 8) | opt[27];
        T.Ok(Math.Abs(f - 24e6) < 30e3, $"STC8：校准频率（{f}）");
        T.Eq((byte)1, opt[30], "STC8：分频系数");
        T.Eq((byte)0x11, opt[32], "STC8：MSR0");
        T.Bytes(new byte[] { 0x22, 0x33, 0x44, 0x55 }, opt[36..40], "STC8：MSR1..4");
        T.Ok(info.Extra.Any(e => e.Contains("1234 mV")), "STC8：参考电压");
        T.Ok(info.Extra.Any(e => e.Contains("2021-09-18")), "STC8：生产日期");
        T.Eq((byte)0xFF, sim.HostPackets[^1][0], "STC8：断开命令 0xFF");
    });

T.Run("STC 冷启动超时", () =>
{
    var sim = new StcSim(SimFamily.Stc89, 2400, 19200, 0xF051, 11.0592e6, 0x44, 16384) { PulsesBeforeStatus = int.MaxValue };
    var prog = new StcProgrammer(sim, new StcSettings { ConnectTimeoutSeconds = 0 }, new StcCallbacks());
    T.Throws<TimeoutException>(() => prog.Connect(), "无响应时超时");
});
T.Run("STC 取消", () =>
{
    var sim = new StcSim(SimFamily.Stc89, 2400, 19200, 0xF051, 11.0592e6, 0x44, 16384) { PulsesBeforeStatus = int.MaxValue };
    var cts = new CancellationTokenSource();
    cts.Cancel();
    var prog = new StcProgrammer(sim, new StcSettings(), new StcCallbacks { Cancel = cts.Token });
    T.Throws<OperationCanceledException>(() => prog.Connect(), "取消");
});
T.Run("STC 自动断电重启", () =>
{
    var sim = new StcSim(SimFamily.Stc89, 2400, 19200, 0xF051, 11.0592e6, 0x44, 16384);
    var prog = new StcProgrammer(sim, new StcSettings { AutoReset = true, ResetPin = StcProbe.ResetPin.Rts }, new StcCallbacks());
    prog.Connect();
    T.Ok(!sim.Rts, "RTS 最终释放");
});
T.Run("STC 镜像对齐", () =>
{
    var m = StcModelDb.Find(0xF051)!;
    T.Eq(512, StcProgrammer.PrepareImage(new byte[1], m, _ => { }).Length, "1 字节 → 512");
    T.Eq(m.Code + m.Eeprom, StcProgrammer.PrepareImage(new byte[100000], m, _ => { }).Length, "超长截断");
});

T.Group("STM32 自举协议（模拟 F103）");
T.Run("连接/擦除/写入/校验/读出/运行", () =>
{
    var sim = new Stm32Sim();
    var bl = new Stm32Bootloader(sim);
    bl.Sync();
    var info = bl.Connect();
    T.Eq(0x410, info.Pid, "PID");
    T.Eq("2.2", info.VersionText, "自举程序版本");
    T.Ok(info.Device != null && info.Device.Name.Contains("中容量"), "型号识别");
    T.Eq((byte)0x44, info.EraseCommand, "使用扩展擦除");
    long last = 0;
    var fl = new Stm32Flasher(bl, _ => { }, (a, b) => last = a, default);
    var fw = Image(5000, 9);
    fl.Erase(Stm32EraseMode.Pages, 0x08000000, fw.Length);
    T.Eq(5, sim.PagesErased, "按页擦除 5 页（1KB/页）");
    fl.Write(0x08000000, fw);
    T.Eq((long)fw.Length, last, "写入进度");
    T.Eq((uint?)null, fl.Verify(0x08000000, fw), "校验通过");
    T.Bytes(fw[..1000], fl.Read(0x08000000, 1000), "读出");
    sim.Flash[100] ^= 0xFF;
    T.Eq((uint?)0x08000064, fl.Verify(0x08000000, fw), "校验发现差异");
    bl.Go(0x08000000);
    T.Eq((uint?)0x08000000, sim.GoAddress, "GO 地址");
    T.Eq((string?)null, sim.Error, "模拟器无错误");
});
T.Run("全片擦除 + 非 4 字节对齐长度", () =>
{
    var sim = new Stm32Sim();
    var bl = new Stm32Bootloader(sim);
    bl.Sync(); bl.Connect();
    var fl = new Stm32Flasher(bl, _ => { }, (_, _) => { }, default);
    fl.Erase(Stm32EraseMode.Mass, 0x08000000, 0);
    T.Eq(1, sim.MassErases, "全片擦除（容忍 BUSY 字节）");
    var fw = Image(1023, 10);
    fl.Write(0x08000000, fw);
    T.Eq((uint?)null, fl.Verify(0x08000000, fw), "校验通过");
    T.Eq((byte)0xFF, sim.Flash[1023], "末尾补 0xFF");
    T.Eq((string?)null, sim.Error, "模拟器无错误");
});
T.Run("旧版擦除命令 0x43", () =>
{
    var sim = new Stm32Sim { UseExtendedErase = false };
    var bl = new Stm32Bootloader(sim);
    bl.Sync(); bl.Connect();
    T.Eq((byte)0x43, bl.Info.EraseCommand, "识别 0x43");
    var fl = new Stm32Flasher(bl, _ => { }, (_, _) => { }, default);
    fl.Erase(Stm32EraseMode.Pages, 0x08000400, 2048);
    T.Eq(2, sim.PagesErased, "按页擦除 2 页");
    fl.Erase(Stm32EraseMode.Mass, 0, 0);
    T.Eq(1, sim.MassErases, "0x43 全片擦除");
});
T.Run("读保护时 NACK", () =>
{
    var sim = new Stm32Sim { ReadProtected = true };
    var bl = new Stm32Bootloader(sim);
    bl.Sync(); bl.Connect();
    T.Throws<Stm32Exception>(() => bl.ReadMemory(0x08000000, 16), "读保护拒绝读取");
});
T.Run("不同步时报错", () =>
{
    var sim = new SilentLink();
    var bl = new Stm32Bootloader(sim);
    T.Throws<Stm32Exception>(() => bl.Sync(2), "无应答");
});
T.Run("DTR/RTS 自动进入 Bootloader", () =>
{
    var sim = new Stm32Sim();
    var ab = new Stm32AutoBoot { ResetPin = Stm32AutoBoot.Pin.Dtr, Boot0Pin = Stm32AutoBoot.Pin.Rts, ResetActiveWhenAsserted = true, Boot0ActiveWhenAsserted = false };
    ab.EnterBootloader(sim);
    T.Ok(!sim.Rts, "BOOT0 有效（RTS 低有效配置下为 false）");
    T.Ok(!sim.Dtr, "复位已释放");
    ab.RunApplication(sim);
    T.Ok(sim.Rts, "运行时 BOOT0 释放");
});
T.Run("页号计算", () =>
{
    var f4 = Stm32DeviceDb.Find(0x413)!;
    T.Eq(0, f4.AddressToPage(0x08000000), "F4 扇区0");
    T.Eq(4, f4.AddressToPage(0x08010000), "F4 扇区4 (64K)");
    T.Eq(5, f4.AddressToPage(0x08020000), "F4 扇区5");
    T.Eq(6, f4.AddressToPage(0x08040000), "F4 扇区6");
    T.Eq(0x08040000u, f4.PageStart(6), "F4 扇区6 起始");
    var f1 = Stm32DeviceDb.Find(0x414)!;
    T.Eq(3, f1.AddressToPage(0x08001800), "F1 大容量 2K 页");
});

T.Group("ST-Link 外部工具命令行");
var cube = new SwdTool(SwdToolKind.CubeProgrammer, "STM32_Programmer_CLI.exe");
T.Eq("-c port=SWD freq=4000 reset=HWrst -w \"a.hex\" -v -rst", SwdTools.BuildArgs(cube, SwdTools.Action.Program, "a.hex", 0x08000000, true, true, "stm32f1x"), "CubeProgrammer hex");
T.Eq("-c port=SWD freq=4000 reset=HWrst -w \"a.bin\" 0x08000000 -v", SwdTools.BuildArgs(cube, SwdTools.Action.Program, "a.bin", 0x08000000, true, false, "stm32f1x"), "CubeProgrammer bin");
var ocd = new SwdTool(SwdToolKind.OpenOcd, "openocd.exe");
T.Ok(SwdTools.BuildArgs(ocd, SwdTools.Action.Program, @"C:\fw\a.bin", 0x08000000, true, true, "stm32f1x").EndsWith("-c \"program \"C:/fw/a.bin\" 0x08000000 verify reset exit\""), "OpenOCD bin");
var stf = new SwdTool(SwdToolKind.StFlash, "st-flash.exe");
T.Eq("--format ihex --reset write \"a.hex\"", SwdTools.BuildArgs(stf, SwdTools.Action.Program, "a.hex", 0, false, true, ""), "st-flash hex");
T.Eq("write \"a.bin\" 0x08000000", SwdTools.BuildArgs(stf, SwdTools.Action.Program, "a.bin", 0x08000000, false, false, ""), "st-flash bin");

Console.WriteLine();
Console.WriteLine($"结果：{T.Passed} 通过，{T.Failed} 失败");
return T.Failed == 0 ? 0 : 1;

static string CrcHex(string body)
{
    var b = HexCodec.Parse(body);
    var c = CrcCatalog.Crc16Modbus.Compute(b);
    return $"{(byte)c:X2} {(byte)(c >> 8):X2}";
}

sealed class SilentLink : EmbedForge.Core.Transport.ISerialLink
{
    public int BaudRate { get; set; }
    public System.IO.Ports.Parity Parity { get; set; }
    public bool Dtr { get; set; }
    public bool Rts { get; set; }
    public int ReadTimeout { get; set; }
    public int BytesToRead => 0;
    public void Write(byte[] data, int offset, int count) { }
    public void ReadExact(byte[] buffer, int offset, int count) => throw new TimeoutException();
    public void DiscardInBuffer() { }
    public void Sleep(int ms) { }
    public void Dispose() { }
}
