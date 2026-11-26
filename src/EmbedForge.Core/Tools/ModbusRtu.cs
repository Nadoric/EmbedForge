using System.Text;
using EmbedForge.Core.Checksums;

namespace EmbedForge.Core.Tools;

/// <summary>Modbus RTU 帧构造与解析。</summary>
public static class ModbusRtu
{
    public static readonly (byte Code, string Name)[] Functions =
    {
        (0x01, "01 读线圈"),
        (0x02, "02 读离散输入"),
        (0x03, "03 读保持寄存器"),
        (0x04, "04 读输入寄存器"),
        (0x05, "05 写单个线圈"),
        (0x06, "06 写单个寄存器"),
        (0x0F, "0F 写多个线圈"),
        (0x10, "10 写多个寄存器"),
    };

    public static string FunctionName(byte fc)
    {
        foreach (var f in Functions) if (f.Code == (fc & 0x7F)) return f.Name[3..];
        return $"功能码 {fc & 0x7F:X2}";
    }

    public static byte[] WithCrc(IEnumerable<byte> body)
    {
        var b = body.ToArray();
        ushort crc = (ushort)CrcCatalog.Crc16Modbus.Compute(b);
        return b.Concat(new[] { (byte)crc, (byte)(crc >> 8) }).ToArray();
    }

    /// <summary>读请求（01/02/03/04）。</summary>
    public static byte[] BuildRead(byte slave, byte fc, ushort start, ushort count)
    {
        if (fc is not (1 or 2 or 3 or 4)) throw new ArgumentException("不是读功能码");
        int max = fc is 1 or 2 ? 2000 : 125;
        if (count < 1 || count > max) throw new ArgumentException($"数量必须在 1~{max} 之间");
        return WithCrc(new[] { slave, fc, (byte)(start >> 8), (byte)start, (byte)(count >> 8), (byte)count });
    }

    public static byte[] BuildWriteCoil(byte slave, ushort addr, bool on) =>
        WithCrc(new byte[] { slave, 0x05, (byte)(addr >> 8), (byte)addr, (byte)(on ? 0xFF : 0x00), 0x00 });

    public static byte[] BuildWriteRegister(byte slave, ushort addr, ushort value) =>
        WithCrc(new[] { slave, (byte)0x06, (byte)(addr >> 8), (byte)addr, (byte)(value >> 8), (byte)value });

    public static byte[] BuildWriteCoils(byte slave, ushort start, IReadOnlyList<bool> coils)
    {
        if (coils.Count < 1 || coils.Count > 1968) throw new ArgumentException("线圈数量必须在 1~1968 之间");
        int nb = (coils.Count + 7) / 8;
        var body = new List<byte> { slave, 0x0F, (byte)(start >> 8), (byte)start, (byte)(coils.Count >> 8), (byte)coils.Count, (byte)nb };
        for (int i = 0; i < nb; i++)
        {
            byte v = 0;
            for (int j = 0; j < 8 && i * 8 + j < coils.Count; j++) if (coils[i * 8 + j]) v |= (byte)(1 << j);
            body.Add(v);
        }
        return WithCrc(body);
    }

    public static byte[] BuildWriteRegisters(byte slave, ushort start, IReadOnlyList<ushort> values)
    {
        if (values.Count < 1 || values.Count > 123) throw new ArgumentException("寄存器数量必须在 1~123 之间");
        var body = new List<byte> { slave, 0x10, (byte)(start >> 8), (byte)start, (byte)(values.Count >> 8), (byte)values.Count, (byte)(values.Count * 2) };
        foreach (var v in values) { body.Add((byte)(v >> 8)); body.Add((byte)v); }
        return WithCrc(body);
    }

    static readonly string[] ExceptionNames =
    {
        "", "非法功能码", "非法数据地址", "非法数据值", "从站设备故障", "确认（处理中）", "从站设备忙", "否定确认", "存储奇偶校验错误",
        "", "网关路径不可用", "网关目标设备无响应",
    };

    /// <summary>解析一帧（自动判断请求/响应），返回多行中文说明。</summary>
    public static string Parse(byte[] f, bool? isResponse = null)
    {
        var sb = new StringBuilder();
        if (f.Length < 4) return "帧太短：至少需要 地址 + 功能码 + CRC（4 字节）";
        ushort crcCalc = (ushort)CrcCatalog.Crc16Modbus.Compute(f.AsSpan(0, f.Length - 2));
        ushort crcFrame = (ushort)(f[^2] | (f[^1] << 8));
        bool crcOk = crcCalc == crcFrame;
        byte slave = f[0], fc = f[1];
        sb.AppendLine($"从站地址：{slave}（0x{slave:X2}）");
        sb.AppendLine($"功能码：0x{fc:X2} {FunctionName(fc)}{((fc & 0x80) != 0 ? "（异常响应）" : "")}");
        sb.AppendLine(crcOk ? $"CRC：{f[^2]:X2} {f[^1]:X2} ✓ 正确" : $"CRC：{f[^2]:X2} {f[^1]:X2} ✗ 错误（应为 {(byte)crcCalc:X2} {(byte)(crcCalc >> 8):X2}）");
        var d = f.AsSpan(2, f.Length - 4);
        if ((fc & 0x80) != 0)
        {
            if (d.Length >= 1)
            {
                int ec = d[0];
                sb.AppendLine($"异常码：{ec:X2} {(ec < ExceptionNames.Length ? ExceptionNames[ec] : "未知")}");
            }
            return sb.ToString();
        }
        ushort U16(ReadOnlySpan<byte> s, int i) => (ushort)((s[i] << 8) | s[i + 1]);
        switch (fc)
        {
            case 1: case 2: case 3: case 4:
                // 请求固定 4 字节数据；响应第一个字节是字节数
                // 长度为 4 时按请求解析（与 3 字节数据的响应长度相同，可通过 isResponse 强制）
                bool resp = isResponse ?? d.Length != 4;
                if (!resp && d.Length == 4)
                {
                    sb.AppendLine("类型：请求");
                    sb.AppendLine($"起始地址：{U16(d, 0)}（0x{U16(d, 0):X4}）");
                    sb.AppendLine($"数量：{U16(d, 2)}");
                }
                else if (d.Length >= 1 && d[0] == d.Length - 1)
                {
                    sb.AppendLine("类型：响应");
                    sb.AppendLine($"字节数：{d[0]}");
                    var data = d[1..];
                    if (fc is 3 or 4)
                    {
                        for (int i = 0; i + 1 < data.Length; i += 2)
                        {
                            ushort v = U16(data, i);
                            sb.AppendLine($"  寄存器[{i / 2}] = {v}（0x{v:X4}，有符号 {(short)v}）");
                        }
                    }
                    else
                    {
                        var bits = new StringBuilder();
                        for (int i = 0; i < data.Length * 8; i++) bits.Append((data[i / 8] >> (i % 8) & 1) != 0 ? '1' : '0');
                        sb.AppendLine($"  状态位（低位在前）：{bits}");
                    }
                }
                else sb.AppendLine("数据长度与功能码不匹配");
                break;
            case 5:
                if (d.Length == 4)
                {
                    sb.AppendLine($"线圈地址：{U16(d, 0)}");
                    sb.AppendLine($"写入值：{(U16(d, 2) == 0xFF00 ? "ON (FF00)" : U16(d, 2) == 0 ? "OFF (0000)" : $"非法值 {U16(d, 2):X4}")}");
                }
                break;
            case 6:
                if (d.Length == 4)
                {
                    sb.AppendLine($"寄存器地址：{U16(d, 0)}（0x{U16(d, 0):X4}）");
                    sb.AppendLine($"写入值：{U16(d, 2)}（0x{U16(d, 2):X4}）");
                }
                break;
            case 0x0F: case 0x10:
                if (d.Length == 4)
                {
                    sb.AppendLine("类型：响应");
                    sb.AppendLine($"起始地址：{U16(d, 0)}");
                    sb.AppendLine($"数量：{U16(d, 2)}");
                }
                else if (d.Length >= 5)
                {
                    sb.AppendLine("类型：请求");
                    sb.AppendLine($"起始地址：{U16(d, 0)}");
                    sb.AppendLine($"数量：{U16(d, 2)}");
                    sb.AppendLine($"字节数：{d[4]}");
                    if (fc == 0x10)
                        for (int i = 5; i + 1 < d.Length; i += 2)
                            sb.AppendLine($"  值[{(i - 5) / 2}] = {U16(d, i)}（0x{U16(d, i):X4}）");
                }
                break;
            default:
                sb.AppendLine($"数据：{HexCodec.Format(d)}");
                break;
        }
        return sb.ToString();
    }
}
