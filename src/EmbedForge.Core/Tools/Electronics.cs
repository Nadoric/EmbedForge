namespace EmbedForge.Core.Tools;

/// <summary>色环电阻与 LED 限流电阻计算。</summary>
public static class Electronics
{
    public sealed record ColorBand(string Name, string Hex, int? Digit, double? Multiplier, double? Tolerance, int? TempCo);

    public static readonly ColorBand[] Colors =
    {
        new("黑", "#1A1A1A", 0, 1, null, 250),
        new("棕", "#7B4A21", 1, 10, 1, 100),
        new("红", "#D7262D", 2, 100, 2, 50),
        new("橙", "#F28A1E", 3, 1e3, 0.05, 15),
        new("黄", "#F5D60B", 4, 1e4, 0.02, 25),
        new("绿", "#2E9E48", 5, 1e5, 0.5, 20),
        new("蓝", "#2563EB", 6, 1e6, 0.25, 10),
        new("紫", "#8B3FD9", 7, 1e7, 0.1, 5),
        new("灰", "#8A8F98", 8, 1e8, 0.01, 1),
        new("白", "#F4F4F4", 9, 1e9, null, null),
        new("金", "#C8A23C", null, 0.1, 5, null),
        new("银", "#BFC5CC", null, 0.01, 10, null),
    };

    /// <summary>根据色环计算阻值。digits 为 2（四环）或 3（五/六环）个有效数字色环。</summary>
    public static (double Ohms, double? Tolerance) Resistor(IReadOnlyList<ColorBand> digits, ColorBand multiplier, ColorBand? tolerance)
    {
        double v = 0;
        foreach (var d in digits)
        {
            if (d.Digit is not int x) throw new ArgumentException($"{d.Name}色不能作为有效数字环");
            v = v * 10 + x;
        }
        if (multiplier.Multiplier is not double m) throw new ArgumentException("无效的倍率环");
        return (v * m, tolerance?.Tolerance);
    }

    public static string FormatOhms(double ohms)
    {
        if (ohms >= 1e9) return $"{ohms / 1e9:0.###} GΩ";
        if (ohms >= 1e6) return $"{ohms / 1e6:0.###} MΩ";
        if (ohms >= 1e3) return $"{ohms / 1e3:0.###} kΩ";
        return $"{ohms:0.###} Ω";
    }

    static readonly double[] E24 = { 1.0, 1.1, 1.2, 1.3, 1.5, 1.6, 1.8, 2.0, 2.2, 2.4, 2.7, 3.0, 3.3, 3.6, 3.9, 4.3, 4.7, 5.1, 5.6, 6.2, 6.8, 7.5, 8.2, 9.1 };

    /// <summary>不小于给定值的 E24 标准阻值（保证电流不超标）。</summary>
    public static double NextE24(double ohms)
    {
        if (ohms <= 0) return 0;
        double dec = Math.Pow(10, Math.Floor(Math.Log10(ohms)));
        foreach (var e in E24)
            if (e * dec >= ohms * 0.9999) return Math.Round(e * dec, 6);
        return 10 * dec;
    }

    public sealed record LedResult(bool Ok, double Ohms, double E24Ohms, double ActualMa, double PowerW, string Message);

    public static LedResult Led(double supplyV, double ledVf, double currentMa, int seriesCount = 1)
    {
        double drop = supplyV - ledVf * seriesCount;
        if (currentMa <= 0) return new(false, 0, 0, 0, 0, "电流必须大于 0");
        if (drop <= 0) return new(false, 0, 0, 0, 0, "电源电压不足以点亮串联的 LED");
        double r = drop / (currentMa / 1000.0);
        double e = NextE24(r);
        double actual = drop / e * 1000.0;
        double p = drop * actual / 1000.0;
        string tip = p > 0.25 ? "功耗超过 1/4W，建议选 1/2W 或更大功率的电阻" : p > 0.125 ? "建议选用 1/4W 电阻" : "1/8W 或 0603 贴片即可";
        return new(true, r, e, actual, p, tip);
    }
}
