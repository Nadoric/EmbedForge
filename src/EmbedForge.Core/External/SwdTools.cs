using System.Diagnostics;
using System.Text;

namespace EmbedForge.Core.External;

public enum SwdToolKind { CubeProgrammer, OpenOcd, StFlash }

public sealed record SwdTool(SwdToolKind Kind, string Path)
{
    public string DisplayName => Kind switch
    {
        SwdToolKind.CubeProgrammer => "STM32CubeProgrammer CLI",
        SwdToolKind.OpenOcd => "OpenOCD",
        _ => "st-flash (stlink-tools)",
    };
}

/// <summary>可选的 ST-Link/SWD 烧录：调用外部命令行工具。</summary>
public static class SwdTools
{
    static readonly string[] CubeNames = { "STM32_Programmer_CLI.exe", "STM32_Programmer_CLI" };

    static IEnumerable<string> CandidateDirs()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var d in path.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) yield return d.Trim('"');
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var root in new[] { pf, pf86 }.Where(r => !string.IsNullOrEmpty(r)))
        {
            yield return System.IO.Path.Combine(root, "STMicroelectronics", "STM32Cube", "STM32CubeProgrammer", "bin");
            yield return System.IO.Path.Combine(root, "OpenOCD", "bin");
            yield return System.IO.Path.Combine(root, "stlink", "bin");
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
            yield return System.IO.Path.Combine(local, "Programs", "STM32CubeProgrammer", "bin");
        yield return @"C:\ST\STM32CubeIDE\STM32CubeIDE\plugins";
        yield return @"D:\openocd\bin";
        yield return @"C:\openocd\bin";
    }

    public static List<SwdTool> Detect(IEnumerable<string>? extraPaths = null)
    {
        var found = new List<SwdTool>();
        var dirs = CandidateDirs().Concat(extraPaths ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dirs)
        {
            try
            {
                if (!Directory.Exists(d)) continue;
                foreach (var n in CubeNames) Add(found, SwdToolKind.CubeProgrammer, System.IO.Path.Combine(d, n));
                Add(found, SwdToolKind.OpenOcd, System.IO.Path.Combine(d, OperatingSystem.IsWindows() ? "openocd.exe" : "openocd"));
                Add(found, SwdToolKind.StFlash, System.IO.Path.Combine(d, OperatingSystem.IsWindows() ? "st-flash.exe" : "st-flash"));
            }
            catch { }
        }
        return found;
    }

    static void Add(List<SwdTool> list, SwdToolKind k, string p)
    {
        if (File.Exists(p) && !list.Any(t => t.Kind == k)) list.Add(new SwdTool(k, p));
    }

    public static SwdTool FromPath(string path)
    {
        var n = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        var kind = n.Contains("programmer") ? SwdToolKind.CubeProgrammer : n.Contains("openocd") ? SwdToolKind.OpenOcd : SwdToolKind.StFlash;
        return new SwdTool(kind, path);
    }

    public const string InstallHint =
        "未找到 ST-Link 烧录工具。可任选其一安装：\n" +
        "  · STM32CubeProgrammer（ST 官方，推荐）：https://www.st.com/zh/development-tools/stm32cubeprog.html\n" +
        "  · OpenOCD（开源）：https://github.com/xpack-dev-tools/openocd-xpack/releases\n" +
        "  · stlink-tools（st-flash）：https://github.com/stlink-org/stlink/releases\n" +
        "安装后点击“重新检测”，或手动选择可执行文件。";

    public enum Action { Program, EraseAll, Reset, Info }

    /// <summary>OpenOCD 目标配置文件。</summary>
    public static readonly string[] OpenOcdTargets =
    {
        "stm32f0x", "stm32f1x", "stm32f2x", "stm32f3x", "stm32f4x", "stm32f7x", "stm32g0x", "stm32g4x",
        "stm32h7x", "stm32l0", "stm32l1", "stm32l4x", "stm32wbx",
    };

    static string Q(string s) => "\"" + s + "\"";
    static string OcdPath(string s) => s.Replace('\\', '/');

    /// <summary>构造命令行参数。</summary>
    public static string BuildArgs(SwdTool tool, Action action, string? file, uint address, bool verify, bool reset, string ocdTarget, int swdKHz = 4000)
    {
        bool isHex = file != null && Hex.FirmwareLoader.IsHexPath(file);
        switch (tool.Kind)
        {
            case SwdToolKind.CubeProgrammer:
                {
                    var sb = new StringBuilder($"-c port=SWD freq={swdKHz} reset=HWrst");
                    switch (action)
                    {
                        case Action.Program:
                            sb.Append(" -w ").Append(Q(file!));
                            if (!isHex) sb.Append($" 0x{address:X8}");
                            if (verify) sb.Append(" -v");
                            if (reset) sb.Append(" -rst");
                            break;
                        case Action.EraseAll: sb.Append(" -e all"); break;
                        case Action.Reset: sb.Append(" -rst"); break;
                        case Action.Info: break;
                    }
                    return sb.ToString();
                }
            case SwdToolKind.OpenOcd:
                {
                    var head = $"-f interface/stlink.cfg -c \"adapter speed {swdKHz}\" -f target/{ocdTarget}.cfg";
                    return action switch
                    {
                        Action.Program => head + $" -c \"program {Q(OcdPath(file!))}{(isHex ? "" : $" 0x{address:X8}")}{(verify ? " verify" : "")}{(reset ? " reset" : "")} exit\"",
                        Action.EraseAll => head + " -c \"init; reset halt; flash erase_sector 0 0 last; reset; exit\"",
                        Action.Reset => head + " -c \"init; reset run; exit\"",
                        _ => head + " -c \"init; reset halt; flash probe 0; flash info 0; reset run; exit\"",
                    };
                }
            default:
                return action switch
                {
                    Action.Program => isHex ? $"--format ihex{(reset ? " --reset" : "")} write {Q(file!)}" : $"{(reset ? "--reset " : "")}write {Q(file!)} 0x{address:X8}",
                    Action.EraseAll => "erase",
                    Action.Reset => "reset",
                    _ => "--probe",
                };
        }
    }

    /// <summary>运行外部工具，逐行回调输出，返回退出码。</summary>
    public static async Task<int> RunAsync(SwdTool tool, string args, Action<string> onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(tool.Path, args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = System.IO.Path.GetDirectoryName(tool.Path) ?? Environment.CurrentDirectory,
        };
        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using (ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } }))
            await p.WaitForExitAsync(CancellationToken.None);
        return p.ExitCode;
    }
}
