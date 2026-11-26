using EmbedForge.Core.Transport;

namespace EmbedForge.Core.Stm32;

public enum Stm32EraseMode { Pages, Mass, None }

/// <summary>高层流程：擦除 → 写入 → 校验 → 运行。同步方法，请在后台线程调用。</summary>
public sealed class Stm32Flasher
{
    readonly Stm32Bootloader _bl;
    readonly Action<string> _log;
    readonly Action<long, long> _progress;
    readonly CancellationToken _ct;

    public Stm32Flasher(Stm32Bootloader bl, Action<string> log, Action<long, long> progress, CancellationToken ct)
    {
        _bl = bl; _log = log; _progress = progress; _ct = ct;
    }

    public Stm32Bootloader Bootloader => _bl;

    public void Erase(Stm32EraseMode mode, uint address, int length)
    {
        if (mode == Stm32EraseMode.None) return;
        var dev = _bl.Info.Device;
        if (mode == Stm32EraseMode.Mass || dev == null)
        {
            if (mode == Stm32EraseMode.Pages && dev == null) _log("未知型号无法计算页号，改为全片擦除");
            _log("全片擦除中（可能需要数十秒）…");
            _bl.MassErase();
            _log("擦除完成");
            return;
        }
        int first = dev.AddressToPage(address);
        int last = dev.AddressToPage(address + (uint)Math.Max(length, 1) - 1);
        _log($"按页擦除：第 {first}~{last} 页（共 {last - first + 1} 页，页大小 {dev.Layout.Name}）…");
        _bl.ErasePages(first, last - first + 1);
        _log("擦除完成");
    }

    public void Write(uint address, byte[] data)
    {
        _log($"写入 {data.Length} 字节到 0x{address:X8}…");
        for (int off = 0; off < data.Length; off += 256)
        {
            _ct.ThrowIfCancellationRequested();
            int n = Math.Min(256, data.Length - off);
            _bl.WriteMemory(address + (uint)off, data.AsSpan(off, n));
            _progress(off + n, data.Length);
        }
        _log("写入完成");
    }

    /// <summary>读回并逐字节比较，返回第一个不一致的地址（null 表示一致）。</summary>
    public uint? Verify(uint address, byte[] data)
    {
        _log("校验中…");
        for (int off = 0; off < data.Length; off += 256)
        {
            _ct.ThrowIfCancellationRequested();
            int n = Math.Min(256, data.Length - off);
            var rd = _bl.ReadMemory(address + (uint)off, n);
            for (int i = 0; i < n; i++)
            {
                // 写入时末尾按 4 字节补 0xFF，这里只比较原始数据
                if (rd[i] != data[off + i])
                {
                    uint bad = address + (uint)(off + i);
                    _log($"校验失败：地址 0x{bad:X8} 写入 {data[off + i]:X2}，读回 {rd[i]:X2}");
                    return bad;
                }
            }
            _progress(off + n, data.Length);
        }
        _log("校验通过");
        return null;
    }

    public byte[] Read(uint address, int length)
    {
        var buf = new byte[length];
        for (int off = 0; off < length; off += 256)
        {
            _ct.ThrowIfCancellationRequested();
            int n = Math.Min(256, length - off);
            _bl.ReadMemory(address + (uint)off, n).CopyTo(buf, off);
            _progress(off + n, length);
        }
        return buf;
    }
}
