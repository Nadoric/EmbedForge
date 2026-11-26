namespace EmbedForge.Core.Checksums;

/// <summary>Rocksoft 参数化 CRC 模型（宽度 1~32 位）。</summary>
public sealed record CrcAlgorithm(string Name, int Width, uint Poly, uint Init, bool RefIn, bool RefOut, uint XorOut, uint Check)
{
    uint Mask => Width == 32 ? 0xFFFFFFFFu : (1u << Width) - 1;

    public uint Compute(ReadOnlySpan<byte> data)
    {
        // 统一按“反射/非反射”两条路径逐位计算，数据量小，简单可靠
        uint crc = Init & Mask;
        if (RefIn)
        {
            uint poly = Reflect(Poly, Width);
            foreach (byte b in data)
            {
                crc ^= b;
                for (int i = 0; i < 8; i++)
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ poly : crc >> 1;
            }
            if (!RefOut) crc = Reflect(crc, Width);
        }
        else
        {
            uint top = 1u << (Width - 1);
            foreach (byte b in data)
            {
                if (Width >= 8) crc ^= (uint)b << (Width - 8);
                else crc ^= (uint)b >> (8 - Width); // 宽度小于 8 的少见情况，近似处理
                for (int i = 0; i < 8; i++)
                    crc = (crc & top) != 0 ? ((crc << 1) ^ Poly) & Mask : (crc << 1) & Mask;
            }
            if (RefOut) crc = Reflect(crc, Width);
        }
        return (crc ^ XorOut) & Mask;
    }

    public int ByteCount => (Width + 7) / 8;

    static uint Reflect(uint v, int width)
    {
        uint r = 0;
        for (int i = 0; i < width; i++)
            if ((v & (1u << i)) != 0) r |= 1u << (width - 1 - i);
        return r;
    }

    public override string ToString() => Name;
}

public static class CrcCatalog
{
    public static readonly CrcAlgorithm Crc8 = new("CRC-8", 8, 0x07, 0x00, false, false, 0x00, 0xF4);
    public static readonly CrcAlgorithm Crc8Itu = new("CRC-8/ITU", 8, 0x07, 0x00, false, false, 0x55, 0xA1);
    public static readonly CrcAlgorithm Crc8Maxim = new("CRC-8/MAXIM (DS18B20)", 8, 0x31, 0x00, true, true, 0x00, 0xA1);
    public static readonly CrcAlgorithm Crc8Rohc = new("CRC-8/ROHC", 8, 0x07, 0xFF, true, true, 0x00, 0xD0);
    public static readonly CrcAlgorithm Crc16Modbus = new("CRC-16/MODBUS", 16, 0x8005, 0xFFFF, true, true, 0x0000, 0x4B37);
    public static readonly CrcAlgorithm Crc16Ibm = new("CRC-16/IBM (ARC)", 16, 0x8005, 0x0000, true, true, 0x0000, 0xBB3D);
    public static readonly CrcAlgorithm Crc16Usb = new("CRC-16/USB", 16, 0x8005, 0xFFFF, true, true, 0xFFFF, 0xB4C8);
    public static readonly CrcAlgorithm Crc16Maxim = new("CRC-16/MAXIM", 16, 0x8005, 0x0000, true, true, 0xFFFF, 0x44C2);
    public static readonly CrcAlgorithm Crc16CcittFalse = new("CRC-16/CCITT-FALSE", 16, 0x1021, 0xFFFF, false, false, 0x0000, 0x29B1);
    public static readonly CrcAlgorithm Crc16Xmodem = new("CRC-16/XMODEM", 16, 0x1021, 0x0000, false, false, 0x0000, 0x31C3);
    public static readonly CrcAlgorithm Crc16Kermit = new("CRC-16/KERMIT (CCITT)", 16, 0x1021, 0x0000, true, true, 0x0000, 0x2189);
    public static readonly CrcAlgorithm Crc16X25 = new("CRC-16/X25", 16, 0x1021, 0xFFFF, true, true, 0xFFFF, 0x906E);
    public static readonly CrcAlgorithm Crc16Dnp = new("CRC-16/DNP", 16, 0x3D65, 0x0000, true, true, 0xFFFF, 0xEA82);
    public static readonly CrcAlgorithm Crc32 = new("CRC-32", 32, 0x04C11DB7, 0xFFFFFFFF, true, true, 0xFFFFFFFF, 0xCBF43926);
    public static readonly CrcAlgorithm Crc32Mpeg2 = new("CRC-32/MPEG-2", 32, 0x04C11DB7, 0xFFFFFFFF, false, false, 0x00000000, 0x0376E6E7);
    public static readonly CrcAlgorithm Crc32Bzip2 = new("CRC-32/BZIP2", 32, 0x04C11DB7, 0xFFFFFFFF, false, false, 0xFFFFFFFF, 0xFC891918);
    public static readonly CrcAlgorithm Crc32C = new("CRC-32C (Castagnoli)", 32, 0x1EDC6F41, 0xFFFFFFFF, true, true, 0xFFFFFFFF, 0xE3069283);

    public static IReadOnlyList<CrcAlgorithm> All { get; } = new[]
    {
        Crc8, Crc8Itu, Crc8Maxim, Crc8Rohc,
        Crc16Modbus, Crc16Ibm, Crc16Usb, Crc16Maxim, Crc16CcittFalse, Crc16Xmodem, Crc16Kermit, Crc16X25, Crc16Dnp,
        Crc32, Crc32Mpeg2, Crc32Bzip2, Crc32C,
    };
}

/// <summary>简单校验和。</summary>
public static class SimpleChecksum
{
    public static byte Sum8(ReadOnlySpan<byte> d) { uint s = 0; foreach (var b in d) s += b; return (byte)s; }
    public static ushort Sum16(ReadOnlySpan<byte> d) { uint s = 0; foreach (var b in d) s += b; return (ushort)s; }
    public static byte Xor8(ReadOnlySpan<byte> d) { byte x = 0; foreach (var b in d) x ^= b; return x; }
    /// <summary>补码和（Modbus ASCII 的 LRC）。</summary>
    public static byte Lrc(ReadOnlySpan<byte> d) => (byte)(-Sum8(d));
    /// <summary>反码和（~sum）。</summary>
    public static byte Sum8Inverted(ReadOnlySpan<byte> d) => (byte)~Sum8(d);
}

/// <summary>串口发送时可追加的校验类型。</summary>
public enum AppendChecksum
{
    None,
    Crc16ModbusLE,
    Crc16ModbusBE,
    Crc16CcittFalseBE,
    Crc8,
    Sum8,
    Sum16BE,
    Xor8,
    Crc32LE,
}

public static class ChecksumAppender
{
    public static readonly (AppendChecksum Kind, string Name)[] Choices =
    {
        (AppendChecksum.None, "不追加"),
        (AppendChecksum.Crc16ModbusLE, "CRC16 Modbus（低字节在前）"),
        (AppendChecksum.Crc16ModbusBE, "CRC16 Modbus（高字节在前）"),
        (AppendChecksum.Crc16CcittFalseBE, "CRC16 CCITT-FALSE（高在前）"),
        (AppendChecksum.Crc8, "CRC8"),
        (AppendChecksum.Sum8, "累加和 Sum8"),
        (AppendChecksum.Sum16BE, "累加和 Sum16（高在前）"),
        (AppendChecksum.Xor8, "异或 XOR8"),
        (AppendChecksum.Crc32LE, "CRC32（低字节在前）"),
    };

    public static byte[] Compute(AppendChecksum kind, ReadOnlySpan<byte> d)
    {
        switch (kind)
        {
            case AppendChecksum.Crc16ModbusLE: { var c = CrcCatalog.Crc16Modbus.Compute(d); return new[] { (byte)c, (byte)(c >> 8) }; }
            case AppendChecksum.Crc16ModbusBE: { var c = CrcCatalog.Crc16Modbus.Compute(d); return new[] { (byte)(c >> 8), (byte)c }; }
            case AppendChecksum.Crc16CcittFalseBE: { var c = CrcCatalog.Crc16CcittFalse.Compute(d); return new[] { (byte)(c >> 8), (byte)c }; }
            case AppendChecksum.Crc8: return new[] { (byte)CrcCatalog.Crc8.Compute(d) };
            case AppendChecksum.Sum8: return new[] { SimpleChecksum.Sum8(d) };
            case AppendChecksum.Sum16BE: { var s = SimpleChecksum.Sum16(d); return new[] { (byte)(s >> 8), (byte)s }; }
            case AppendChecksum.Xor8: return new[] { SimpleChecksum.Xor8(d) };
            case AppendChecksum.Crc32LE: { var c = CrcCatalog.Crc32.Compute(d); return BitConverter.GetBytes(c); }
            default: return Array.Empty<byte>();
        }
    }

    public static byte[] Append(AppendChecksum kind, byte[] d)
    {
        var c = Compute(kind, d);
        if (c.Length == 0) return d;
        var r = new byte[d.Length + c.Length];
        d.CopyTo(r, 0); c.CopyTo(r, d.Length);
        return r;
    }
}
