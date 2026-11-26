using System.Text.RegularExpressions;

namespace EmbedForge.Core.Stc;

public sealed record StcModel(string Name, int Magic, int Total, int Code, int Eeprom, bool Iap, bool Calibrate, bool Mcs251)
{
    public string MagicHex => Magic.ToString("X4");
}

public enum StcFamily
{
    Auto,
    Stc89,
    Stc89A,
    Stc12A,
    Stc12B,
    Stc12,
    Stc15A,
    Stc15,
    Stc8,
    Stc8d,
    Stc8g,
}

public static partial class StcModelDb
{
    static Dictionary<int, StcModel>? _byMagic;

    public static int Count => All.Length;

    public static StcModel? Find(int magic)
    {
        _byMagic ??= All.GroupBy(m => m.Magic).ToDictionary(g => g.Key, g => g.First());
        return _byMagic.TryGetValue(magic, out var m) ? m : null;
    }

    public static IEnumerable<StcModel> Search(string keyword) =>
        All.Where(m => m.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    // 与 stcgal StcAutoProtocol 相同的匹配顺序
    static readonly (StcFamily Family, Regex Pattern)[] FamilyPatterns =
    {
        (StcFamily.Stc89, new Regex(@"^STC(89|90)(C|LE)\d")),
        (StcFamily.Stc12A, new Regex(@"^STC12(C|LE)\d052")),
        (StcFamily.Stc12B, new Regex(@"^STC12(C|LE)(52|56)")),
        (StcFamily.Stc12, new Regex(@"^(STC|IAP)(10|11|12)\D")),
        (StcFamily.Stc15A, new Regex(@"^(STC|IAP)15[FL][012]0\d(E|EA|)$")),
        (StcFamily.Stc15, new Regex(@"^(STC|IAP|IRC)15\D")),
        (StcFamily.Stc8g, new Regex(@"^STC8H1K\d\d$")),
        (StcFamily.Stc8g, new Regex(@"^STC8G")),
        (StcFamily.Stc8d, new Regex(@"^STC8H")),
        (StcFamily.Stc8d, new Regex(@"^STC32")),
        (StcFamily.Stc8d, new Regex(@"^STC8A8K\d\dD\d")),
        (StcFamily.Stc8, new Regex(@"^STC8\D")),
    };

    public static StcFamily DetectFamily(string modelName)
    {
        foreach (var (f, p) in FamilyPatterns)
            if (p.IsMatch(modelName)) return f;
        return StcFamily.Auto;
    }

    public static string FamilyName(StcFamily f) => f switch
    {
        StcFamily.Auto => "自动识别",
        StcFamily.Stc89 => "STC89/90（旧版 BSL）",
        StcFamily.Stc89A => "STC89/90（新版 BSL 7.x）",
        StcFamily.Stc12A => "STC12x052",
        StcFamily.Stc12B => "STC12x52/56",
        StcFamily.Stc12 => "STC10/11/12",
        StcFamily.Stc15A => "STC15x10x（早期）",
        StcFamily.Stc15 => "STC15",
        StcFamily.Stc8 => "STC8A/STC8F",
        StcFamily.Stc8d => "STC8H/STC8A8K..D4",
        StcFamily.Stc8g => "STC8G/STC8H1K",
        _ => f.ToString(),
    };
}
