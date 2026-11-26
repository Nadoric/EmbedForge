using EmbedForge.Core.Transport;

namespace EmbedForge.Core.Stc;

public sealed class StcSettings
{
    public int HandshakeBaud { get; set; } = 2400;
    public int TransferBaud { get; set; } = 115200;
    public StcFamily Family { get; set; } = StcFamily.Auto;
    /// <summary>目标频率（kHz），0 表示沿用芯片当前频率（仅 STC15/STC8 有效）。</summary>
    public double TrimKHz { get; set; }
    public bool AutoReset { get; set; }
    public StcProbe.ResetPin ResetPin { get; set; } = StcProbe.ResetPin.Dtr;
    public int ConnectTimeoutSeconds { get; set; } = 60;
    public bool DumpPackets { get; set; }
}

public sealed record StcChipInfo(
    string ModelName, string Magic, bool ModelKnown, StcFamily Family, double ClockHz, string BslVersion,
    int CodeSize, int EepromSize, string? Uid, IReadOnlyList<string> Extra)
{
    public IEnumerable<(string Key, string Value)> Lines()
    {
        yield return ("型号", ModelName + (ModelKnown ? "" : "（数据库中未找到）"));
        yield return ("识别码", Magic);
        yield return ("协议", StcModelDb.FamilyName(Family));
        yield return ("工作频率", ClockHz > 0 ? $"{ClockHz / 1e6:0.000} MHz" : "未校准");
        yield return ("BSL 版本", BslVersion);
        yield return ("程序 Flash", $"{CodeSize / 1024.0:0.#} KB");
        yield return ("EEPROM", $"{EepromSize / 1024.0:0.#} KB");
        if (Uid != null) yield return ("UID", Uid);
        foreach (var e in Extra)
        {
            var i = e.IndexOf('：');
            if (i > 0) yield return (e[..i], e[(i + 1)..]);
        }
    }
}

/// <summary>
/// STC 烧录流程（对应 stcgal frontend：connect → initialize → handshake → erase → program → options → disconnect）。
/// 所有方法都是同步的，请在后台线程调用。
/// </summary>
public sealed class StcProgrammer
{
    readonly ISerialLink _link;
    readonly StcSettings _s;
    readonly StcCallbacks _cb;
    StcProtocolBase? _proto;

    public StcProgrammer(ISerialLink link, StcSettings settings, StcCallbacks cb)
    {
        _link = link; _s = settings; _cb = cb;
    }

    public StcProtocolBase? Protocol => _proto;

    public static StcProtocolBase Create(StcFamily f, StcSettings s)
    {
        int trim = (int)Math.Round(s.TrimKHz * 1000);
        return f switch
        {
            StcFamily.Stc89 => new Stc89Protocol(s.HandshakeBaud, s.TransferBaud),
            StcFamily.Stc89A => new Stc89AProtocol(s.HandshakeBaud, s.TransferBaud),
            StcFamily.Stc12A => new Stc12AProtocol(s.HandshakeBaud, s.TransferBaud),
            StcFamily.Stc12B => new Stc12BProtocol(s.HandshakeBaud, s.TransferBaud),
            StcFamily.Stc12 => new Stc12Protocol(s.HandshakeBaud, s.TransferBaud),
            StcFamily.Stc15 => new Stc15Protocol(s.HandshakeBaud, s.TransferBaud, trim),
            StcFamily.Stc8 => new Stc8Protocol(s.HandshakeBaud, s.TransferBaud, trim),
            StcFamily.Stc8d => new Stc8dProtocol(s.HandshakeBaud, s.TransferBaud, trim),
            // 与 stcgal 相同：STC8G 目标频率低于 27.36MHz 时使用 stc8d 的校准流程
            StcFamily.Stc8g => s.TrimKHz < 27360 ? new Stc8dProtocol(s.HandshakeBaud, s.TransferBaud, trim) : new Stc8gProtocol(s.HandshakeBaud, s.TransferBaud, trim),
            StcFamily.Stc15A => throw new StcProtocolException("早期 STC15x10x（stc15a 协议）暂不支持，请使用官方 STC-ISP"),
            _ => throw new StcProtocolException("无法识别芯片协议，请在“协议”中手动选择"),
        };
    }

    /// <summary>等待冷启动、读取状态包并初始化协议。</summary>
    public StcChipInfo Connect()
    {
        var probe = new StcProbe();
        probe.Connect(_link, _cb, _s.HandshakeBaud, _s.AutoReset, _s.ResetPin, TimeSpan.FromSeconds(_s.ConnectTimeoutSeconds));
        var fam = _s.Family == StcFamily.Auto ? probe.DetectedFamily : _s.Family;
        _cb.Log($"检测到单片机：{probe.Model.Name}（识别码 {probe.McuMagic:X4}），协议：{StcModelDb.FamilyName(fam)}");
        if (probe.Model.Mcs251) throw new StcProtocolException("STC32（MCS-251）系列暂不支持");
        _proto = Create(fam, _s);
        _proto.Initialize(probe, _link, _cb);
        return Info();
    }

    public StcChipInfo Info()
    {
        var p = _proto ?? throw new InvalidOperationException("尚未连接");
        return new StcChipInfo(p.Model.Name, p.McuMagic.ToString("X4"), StcModelDb.Find(p.McuMagic) != null, p.Family, p.McuClockHz,
            p.McuBslVersion, p.Model.Code, p.Model.Eeprom, p.Uid == null ? null : Tools.HexCodec.Format(p.Uid, ""), p.ExtraInfo.ToList());
    }

    /// <summary>准备写入的镜像：截断/补齐到 512 字节边界（与 stcgal 相同）。</summary>
    public static byte[] PrepareImage(byte[] code, StcModel model, Action<string> log)
    {
        var data = code;
        if (data.Length > model.Code) log("警告：程序大小超过 Flash 程序区，将覆盖到 EEPROM 区域");
        if (data.Length > model.Code + model.Eeprom)
        {
            log("警告：程序过大，已截断");
            data = data[..(model.Code + model.Eeprom)];
        }
        if (data.Length % 512 != 0)
        {
            var padded = new byte[(data.Length + 511) / 512 * 512];
            Array.Fill(padded, (byte)0xFF);
            data.CopyTo(padded, 0);
            data = padded;
        }
        return data;
    }

    public void Program(byte[] code)
    {
        var p = _proto ?? throw new InvalidOperationException("尚未连接");
        var data = PrepareImage(code, p.Model, _cb.Log);
        try
        {
            p.Handshake();
            p.EraseFlash(data.Length, p.Model.Code);
            _cb.Log($"写入 {data.Length} 字节…");
            p.ProgramFlash(data);
            p.ProgramOptions();
            if (p.Uid != null) _cb.Log("芯片 UID：" + Tools.HexCodec.Format(p.Uid, ""));
        }
        finally
        {
            SafeDisconnect();
        }
    }

    public void Erase()
    {
        var p = _proto ?? throw new InvalidOperationException("尚未连接");
        try
        {
            p.Handshake();
            p.EraseFlash(p.Model.Code, p.Model.Code);
        }
        finally { SafeDisconnect(); }
    }

    public void SafeDisconnect()
    {
        if (_proto == null) return;
        try { _proto.Disconnect(); _cb.Log("已断开，单片机开始运行用户程序"); }
        catch (Exception ex) { _cb.Log("断开时出错：" + ex.Message); }
    }
}
