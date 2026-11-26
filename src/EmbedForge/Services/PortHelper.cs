using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;

namespace EmbedForge.Services;

public sealed record PortInfo(string Name, string Description)
{
    public string Display => string.IsNullOrEmpty(Description) ? Name : $"{Name}  ·  {Description}";
    public override string ToString() => Display;
}

public static class PortHelper
{
    /// <summary>枚举串口，并尽量从 WMI 读取设备描述（如 “USB-SERIAL CH340”）。</summary>
    public static List<PortInfo> List()
    {
        var names = SerialPort.GetPortNames().Distinct().ToList();
        var desc = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Caption FROM Win32_PnPEntity WHERE Caption LIKE '%(COM%'");
            foreach (ManagementObject o in searcher.Get())
            {
                var cap = o["Caption"]?.ToString() ?? "";
                var m = Regex.Match(cap, @"\((COM\d+)\)");
                if (m.Success) desc[m.Groups[1].Value] = cap.Replace(m.Value, "").Trim();
            }
        }
        catch { }
        return names
            .OrderBy(n => int.TryParse(Regex.Match(n, @"\d+").Value, out var k) ? k : 999)
            .Select(n => new PortInfo(n, desc.TryGetValue(n, out var d) ? d : ""))
            .ToList();
    }

    public static readonly int[] CommonBauds = { 300, 600, 1200, 2400, 4800, 9600, 14400, 19200, 38400, 57600, 115200, 128000, 230400, 256000, 460800, 500000, 921600, 1000000, 1500000, 2000000 };
}
