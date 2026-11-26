namespace EmbedForge.Core.Stm32;

/// <summary>
/// 芯片参数表。主体来自 stm32flash 的 dev_table.c（GPL-2.0，此处只引用数据事实：PID、Flash 范围、页大小），
/// 并补充了较新的 G0/G4/F0/L4 等常见型号。
/// </summary>
public sealed record Stm32Device(int Pid, string Name, uint FlashStart, uint FlashEnd, int PagesPerSector, PageLayout Layout, uint OptStart, uint MemStart)
{
    public uint FlashSize => FlashEnd - FlashStart;

    /// <summary>根据地址计算页号（用于按页擦除）。</summary>
    public int AddressToPage(uint addr)
    {
        if (addr < FlashStart) return 0;
        uint off = addr - FlashStart;
        var sizes = Layout.Sizes;
        int page = 0; uint acc = 0;
        while (true)
        {
            uint sz = sizes[Math.Min(page, sizes.Length - 1)];
            if (off < acc + sz) return page;
            acc += sz; page++;
        }
    }

    public uint PageStart(int page)
    {
        uint acc = FlashStart;
        for (int i = 0; i < page; i++) acc += Layout.Sizes[Math.Min(i, Layout.Sizes.Length - 1)];
        return acc;
    }
}

/// <summary>页（扇区）大小序列，最后一个值重复使用。</summary>
public sealed record PageLayout(string Name, uint[] Sizes)
{
    public static readonly PageLayout P128 = new("128B", new uint[] { 128 });
    public static readonly PageLayout P256 = new("256B", new uint[] { 256 });
    public static readonly PageLayout P1K = new("1KB", new uint[] { 1024 });
    public static readonly PageLayout P2K = new("2KB", new uint[] { 2048 });
    public static readonly PageLayout P4K = new("4KB", new uint[] { 4096 });
    public static readonly PageLayout P128K = new("128KB", new uint[] { 128 * 1024 });
    public static readonly PageLayout F2F4 = new("F2/F4 扇区", new uint[] { 16384, 16384, 16384, 16384, 65536, 131072 });
    public static readonly PageLayout F7 = new("F7 扇区", new uint[] { 32768, 32768, 32768, 32768, 131072, 262144 });
}

public static class Stm32DeviceDb
{
    static Stm32Device D(int pid, string name, uint fs, uint fe, int pps, PageLayout l, uint opt, uint mem) => new(pid, name, fs, fe, pps, l, opt, mem);
    const uint F = 0x08000000;

    public static readonly Stm32Device[] All =
    {
        // F0
        D(0x440, "STM32F030x8/F05xxx", F, 0x08010000, 4, PageLayout.P1K, 0x1FFFF800, 0x1FFFEC00),
        D(0x444, "STM32F03xx4/6", F, 0x08008000, 4, PageLayout.P1K, 0x1FFFF800, 0x1FFFEC00),
        D(0x442, "STM32F030xC/F09xxx", F, 0x08040000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFD800),
        D(0x445, "STM32F04xxx/F070x6", F, 0x08008000, 4, PageLayout.P1K, 0x1FFFF800, 0x1FFFC400),
        D(0x448, "STM32F070xB/F071xx/F72xx", F, 0x08020000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFC800),
        // F1
        D(0x412, "STM32F10xxx 小容量", F, 0x08008000, 4, PageLayout.P1K, 0x1FFFF800, 0x1FFFF000),
        D(0x410, "STM32F10xxx 中容量（如 F103C8/CB）", F, 0x08020000, 4, PageLayout.P1K, 0x1FFFF800, 0x1FFFF000),
        D(0x414, "STM32F10xxx 大容量（如 F103RC/ZE）", F, 0x08080000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFF000),
        D(0x420, "STM32F10xxx 中容量 VL", F, 0x08020000, 4, PageLayout.P1K, 0x1FFFF800, 0x1FFFF000),
        D(0x428, "STM32F10xxx 大容量 VL", F, 0x08080000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFF000),
        D(0x418, "STM32F105xx/F107xx 互联型", F, 0x08040000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFB000),
        D(0x430, "STM32F10xxx 超大容量 XL", F, 0x08100000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFE000),
        // F2
        D(0x411, "STM32F2xxxx", F, 0x08100000, 1, PageLayout.F2F4, 0x1FFFC000, 0x1FFF0000),
        // F3
        D(0x432, "STM32F373xx/F378xx", F, 0x08040000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFD800),
        D(0x422, "STM32F302xB(C)/F303xB(C)/F358xx", F, 0x08040000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFD800),
        D(0x439, "STM32F301xx/F302x4(6/8)/F318xx", F, 0x08010000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFD800),
        D(0x438, "STM32F303x4(6/8)/F334xx/F328xx", F, 0x08010000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFD800),
        D(0x446, "STM32F302xD(E)/F303xD(E)/F398xx", F, 0x08080000, 2, PageLayout.P2K, 0x1FFFF800, 0x1FFFD800),
        // F4
        D(0x413, "STM32F40xxx/41xxx", F, 0x08100000, 1, PageLayout.F2F4, 0x1FFFC000, 0x1FFF0000),
        D(0x419, "STM32F42xxx/43xxx", F, 0x08200000, 1, PageLayout.F2F4, 0x1FFEC000, 0x1FFF0000),
        D(0x423, "STM32F401xB(C)", F, 0x08040000, 1, PageLayout.F2F4, 0x1FFFC000, 0x1FFF0000),
        D(0x433, "STM32F401xD(E)", F, 0x08080000, 1, PageLayout.F2F4, 0x1FFFC000, 0x1FFF0000),
        D(0x458, "STM32F410xx", F, 0x08020000, 1, PageLayout.F2F4, 0x1FFFC000, 0x1FFF0000),
        D(0x431, "STM32F411xx", F, 0x08080000, 1, PageLayout.F2F4, 0x1FFFC000, 0x1FFF0000),
        D(0x441, "STM32F412xx", F, 0x08100000, 1, PageLayout.F2F4, 0x1FFFC000, 0x1FFF0000),
        D(0x421, "STM32F446xx", F, 0x08080000, 1, PageLayout.F2F4, 0x1FFFC000, 0x1FFF0000),
        D(0x434, "STM32F469xx/479xx", F, 0x08200000, 1, PageLayout.F2F4, 0x1FFEC000, 0x1FFF0000),
        D(0x463, "STM32F413xx/423xx", F, 0x08180000, 1, PageLayout.F2F4, 0x1FFFC000, 0x1FFF0000),
        // F7
        D(0x452, "STM32F72xxx/73xxx", F, 0x08080000, 1, PageLayout.F2F4, 0x1FFF0000, 0x1FF00000),
        D(0x449, "STM32F74xxx/75xxx", F, 0x08100000, 1, PageLayout.F7, 0x1FFF0000, 0x1FF00000),
        D(0x451, "STM32F76xxx/77xxx", F, 0x08200000, 1, PageLayout.F7, 0x1FFF0000, 0x1FF00000),
        // H7
        D(0x450, "STM32H74xxx/75xxx", F, 0x08200000, 1, PageLayout.P128K, 0, 0x1FF00000),
        // G0 / G4（补充）
        D(0x466, "STM32G03xxx/G04xxx", F, 0x08010000, 1, PageLayout.P2K, 0x1FFF7800, 0x1FFF0000),
        D(0x460, "STM32G07xxx/G08xxx", F, 0x08020000, 1, PageLayout.P2K, 0x1FFF7800, 0x1FFF0000),
        D(0x467, "STM32G0B1xx/G0C1xx", F, 0x08080000, 1, PageLayout.P2K, 0x1FFF7800, 0x1FFF0000),
        D(0x456, "STM32G05xxx/G061xx", F, 0x08010000, 1, PageLayout.P2K, 0x1FFF7800, 0x1FFF0000),
        D(0x468, "STM32G431xx/G441xx", F, 0x08020000, 1, PageLayout.P2K, 0x1FFF7800, 0x1FFF0000),
        D(0x469, "STM32G47xxx/G48xxx", F, 0x08080000, 1, PageLayout.P4K, 0x1FFF7800, 0x1FFF0000),
        D(0x479, "STM32G491xx/G4A1xx", F, 0x08080000, 1, PageLayout.P2K, 0x1FFF7800, 0x1FFF0000),
        // L0 / L1 / L4
        D(0x457, "STM32L01xxx/02xxx", F, 0x08004000, 32, PageLayout.P128, 0x1FF80000, 0x1FF00000),
        D(0x425, "STM32L031xx/041xx", F, 0x08008000, 32, PageLayout.P128, 0x1FF80000, 0x1FF00000),
        D(0x417, "STM32L05xxx/06xxx", F, 0x08010000, 32, PageLayout.P128, 0x1FF80000, 0x1FF00000),
        D(0x447, "STM32L07xxx/08xxx", F, 0x08030000, 32, PageLayout.P128, 0x1FF80000, 0x1FF00000),
        D(0x416, "STM32L1xxx6(8/B)", F, 0x08020000, 16, PageLayout.P256, 0x1FF80000, 0x1FF00000),
        D(0x429, "STM32L1xxx6(8/B)A", F, 0x08020000, 16, PageLayout.P256, 0x1FF80000, 0x1FF00000),
        D(0x427, "STM32L1xxxC", F, 0x08040000, 16, PageLayout.P256, 0x1FF80000, 0x1FF00000),
        D(0x436, "STM32L1xxxD", F, 0x08060000, 16, PageLayout.P256, 0x1FF80000, 0x1FF00000),
        D(0x437, "STM32L1xxxE", F, 0x08080000, 16, PageLayout.P256, 0x1FF80000, 0x1FF00000),
        D(0x435, "STM32L43xxx/44xxx", F, 0x08040000, 1, PageLayout.P2K, 0x1FFF7800, 0x1FFF0000),
        D(0x462, "STM32L45xxx/46xxx", F, 0x08080000, 1, PageLayout.P2K, 0x1FFF7800, 0x1FFF0000),
        D(0x415, "STM32L47xxx/48xxx", F, 0x08100000, 1, PageLayout.P2K, 0x1FFF7800, 0x1FFF0000),
        D(0x461, "STM32L496xx/4A6xx", F, 0x08100000, 1, PageLayout.P2K, 0x1FFF7800, 0x1FFF0000),
        // 国产兼容型号常与 F103 共用 0x410（如 GD32F103、APM32F103），按 F1 中容量处理
    };

    public static Stm32Device? Find(int pid) => All.FirstOrDefault(d => d.Pid == pid);
}
