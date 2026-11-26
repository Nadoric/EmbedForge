namespace EmbedForge.Core.Tools;

/// <summary>8051 系列串口波特率与定时器初值计算。</summary>
public static class Mcs51Calc
{
    public enum BaudMode
    {
        /// <summary>经典 8051：定时器1 方式2（8 位自动重装），12T。</summary>
        T1Mode2_12T,
        /// <summary>STC12/STC15：定时器1 方式2，1T（AUXR.T1x12=1）。</summary>
        T1Mode2_1T,
        /// <summary>8052：定时器2 波特率发生器（RCAP2H/L）。</summary>
        T2_8052,
        /// <summary>STC15/STC8：定时器1或2 16 位自动重装，1T。</summary>
        Stc16Bit_1T,
        /// <summary>STC15/STC8：定时器1或2 16 位自动重装，12T。</summary>
        Stc16Bit_12T,
    }

    public static readonly (BaudMode Mode, string Name)[] Modes =
    {
        (BaudMode.T1Mode2_12T, "定时器1 方式2 · 8位重装 · 12T（经典 89C51/89C52）"),
        (BaudMode.T1Mode2_1T, "定时器1 方式2 · 8位重装 · 1T（STC12/STC15 AUXR）"),
        (BaudMode.T2_8052, "定时器2 波特率发生器（8052 RCAP2）"),
        (BaudMode.Stc16Bit_1T, "16位自动重装 · 1T（STC15/STC8 定时器1/2）"),
        (BaudMode.Stc16Bit_12T, "16位自动重装 · 12T（STC15/STC8 定时器1/2）"),
    };

    public sealed record BaudResult(bool Ok, int Reload, int Bits, double ActualBaud, double ErrorPercent, string Message)
    {
        public string ReloadHex => Bits == 8 ? $"0x{Reload:X2}" : $"0x{Reload:X4}";
    }

    public static BaudResult Baud(double fosc, double baud, BaudMode mode, bool smod)
    {
        if (fosc <= 0 || baud <= 0) return new(false, 0, 8, 0, 0, "晶振频率和波特率必须大于 0");
        double div; int bits; int max;
        switch (mode)
        {
            case BaudMode.T1Mode2_12T: div = 384.0 / (smod ? 2 : 1); bits = 8; max = 256; break;
            case BaudMode.T1Mode2_1T: div = 32.0 / (smod ? 2 : 1); bits = 8; max = 256; break;
            case BaudMode.T2_8052: div = 32.0; bits = 16; max = 65536; break;
            case BaudMode.Stc16Bit_1T: div = 4.0; bits = 16; max = 65536; break;
            default: div = 48.0; bits = 16; max = 65536; break;
        }
        double counts = fosc / (div * baud);
        int n = (int)Math.Round(counts);
        if (n < 1 || n > max) return new(false, 0, bits, 0, 0, "该组合超出定时器计数范围，请换用其他模式或波特率");
        int reload = max - n;
        double actual = fosc / (div * n);
        double err = (actual - baud) / baud * 100.0;
        string msg = Math.Abs(err) <= 1.0 ? "误差很小，可靠通信" : Math.Abs(err) <= 2.5 ? "误差可接受" : "误差较大，可能出现乱码";
        return new(true, reload, bits, actual, err, msg);
    }

    public static string BaudCode(BaudResult r, BaudMode mode, bool smod, double fosc, double baud)
    {
        string h = $"/* {fosc / 1e6:0.######} MHz, {baud:0} bps, 实际 {r.ActualBaud:0.##} bps, 误差 {r.ErrorPercent:+0.00;-0.00}% */\n";
        switch (mode)
        {
            case BaudMode.T1Mode2_12T:
            case BaudMode.T1Mode2_1T:
                return h + "void UartInit(void)\n{\n" +
                       (smod ? "    PCON |= 0x80;      // SMOD=1 波特率加倍\n" : "    PCON &= 0x7F;      // SMOD=0\n") +
                       "    SCON = 0x50;       // 方式1，8位数据，允许接收\n" +
                       (mode == BaudMode.T1Mode2_1T ? "    AUXR |= 0x40;      // 定时器1 1T 模式\n" : "") +
                       "    TMOD &= 0x0F;\n    TMOD |= 0x20;      // 定时器1 方式2\n" +
                       $"    TH1 = {r.ReloadHex};\n    TL1 = {r.ReloadHex};\n    ET1 = 0;\n    TR1 = 1;\n}}\n";
            case BaudMode.T2_8052:
                return h + "void UartInit(void)\n{\n    SCON = 0x50;\n    T2CON = 0x34;      // RCLK=TCLK=1，启动定时器2\n" +
                       $"    RCAP2H = 0x{r.Reload >> 8:X2};\n    RCAP2L = 0x{r.Reload & 0xFF:X2};\n    TH2 = RCAP2H;\n    TL2 = RCAP2L;\n}}\n";
            default:
                bool t1 = mode == BaudMode.Stc16Bit_1T;
                return h + "void UartInit(void)   // 使用定时器2作为波特率发生器\n{\n    SCON = 0x50;\n    AUXR |= 0x01;      // 串口1选择定时器2\n" +
                       (t1 ? "    AUXR |= 0x04;      // 定时器2 1T 模式\n" : "    AUXR &= 0xFB;      // 定时器2 12T 模式\n") +
                       $"    T2L = 0x{r.Reload & 0xFF:X2};\n    T2H = 0x{r.Reload >> 8:X2};\n    AUXR |= 0x10;      // 启动定时器2\n}}\n";
        }
    }

    public sealed record TimerResult(bool Ok, int Reload, double ActualUs, string Message);

    /// <summary>定时器方式1（16 位）定时初值：给定定时时长（微秒）。</summary>
    public static TimerResult Timer16(double fosc, double us, bool oneT)
    {
        double tick = (oneT ? 1.0 : 12.0) / fosc * 1e6; // 每个计数的微秒数
        double counts = us / tick;
        int n = (int)Math.Round(counts);
        if (n < 1 || n > 65536) return new(false, 0, 0, $"超出范围：最长 {65536 * tick / 1000:0.###} ms");
        return new(true, 65536 - n, n * tick, "");
    }

    /// <summary>定时器方式2（8 位自动重装）。</summary>
    public static TimerResult Timer8(double fosc, double us, bool oneT)
    {
        double tick = (oneT ? 1.0 : 12.0) / fosc * 1e6;
        int n = (int)Math.Round(us / tick);
        if (n < 1 || n > 256) return new(false, 0, 0, $"超出范围：最长 {256 * tick:0.###} µs");
        return new(true, 256 - n, n * tick, "");
    }

    public static readonly double[] CommonCrystals = { 6e6, 11.0592e6, 12e6, 18.432e6, 22.1184e6, 24e6, 27e6, 30e6, 33.1776e6, 35e6 };
    public static readonly int[] CommonBauds = { 1200, 2400, 4800, 9600, 14400, 19200, 38400, 57600, 115200 };
}
