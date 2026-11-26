using System.IO;
using System.Text.Json;

namespace EmbedForge.Models;

public sealed class QuickSendItem
{
    public string Name { get; set; } = "";
    public string Content { get; set; } = "";
    public bool Hex { get; set; }
    public bool Selected { get; set; } = true;
}

public sealed class SerialPrefs
{
    public string Port { get; set; } = "";
    public int Baud { get; set; } = 115200;
    public int DataBits { get; set; } = 8;
    public string Parity { get; set; } = "None";
    public string StopBits { get; set; } = "One";
    public string Handshake { get; set; } = "None";
    public bool RxHex { get; set; }
    public bool Timestamp { get; set; } = true;
    public bool ShowTx { get; set; } = true;
    public string Encoding { get; set; } = "GBK";
    public int IdleMs { get; set; } = 30;
    public bool TxHex { get; set; }
    public bool TxEscapes { get; set; }
    public string Newline { get; set; } = "None";
    public string Checksum { get; set; } = "None";
    public int TimerMs { get; set; } = 1000;
    public int LoopMs { get; set; } = 500;
    public bool AutoScroll { get; set; } = true;
    public List<string> History { get; set; } = new();
    public List<QuickSendItem> QuickSends { get; set; } = new()
    {
        new() { Name = "AT 测试", Content = "AT\\r\\n", Selected = true },
        new() { Name = "查询版本", Content = "AT+GMR\\r\\n", Selected = false },
        new() { Name = "Modbus 读寄存器", Content = "01 03 00 00 00 0A C5 CD", Hex = true, Selected = false },
    };
}

public sealed class StcPrefs
{
    public string Port { get; set; } = "";
    public int HandshakeBaud { get; set; } = 2400;
    public int TransferBaud { get; set; } = 115200;
    public string Family { get; set; } = "Auto";
    public string TrimMHz { get; set; } = "";
    public bool AutoReset { get; set; }
    public string ResetPin { get; set; } = "Dtr";
    public string LastFile { get; set; } = "";
    public bool DumpPackets { get; set; }
}

public sealed class Stm32Prefs
{
    public string Port { get; set; } = "";
    public int Baud { get; set; } = 115200;
    public bool AutoBoot { get; set; } = true;
    public string ResetPin { get; set; } = "Dtr";
    public string Boot0Pin { get; set; } = "Rts";
    public bool ResetAsserted { get; set; } = true;
    public bool Boot0Asserted { get; set; } = false;
    public string LastFile { get; set; } = "";
    public string Address { get; set; } = "0x08000000";
    public string EraseMode { get; set; } = "Pages";
    public bool Verify { get; set; } = true;
    public bool RunAfter { get; set; } = true;
    public string ReadAddress { get; set; } = "0x08000000";
    public string ReadLength { get; set; } = "0x10000";
    public string SwdToolPath { get; set; } = "";
    public string OcdTarget { get; set; } = "stm32f1x";
}

public sealed class AppSettings
{
    public string Theme { get; set; } = "Dark";
    public int LastPage { get; set; }
    public SerialPrefs Serial { get; set; } = new();
    public StcPrefs Stc { get; set; } = new();
    public Stm32Prefs Stm32 { get; set; } = new();
    public double WindowWidth { get; set; } = 1320;
    public double WindowHeight { get; set; } = 840;
    public bool Maximized { get; set; }

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EmbedForge");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
        catch { }
    }
}
