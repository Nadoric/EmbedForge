namespace EmbedForge.Tests;

static class T
{
    public static int Passed, Failed;
    static string _group = "";
    public static void Group(string g) { _group = g; Console.WriteLine($"── {g}"); }

    public static void Ok(bool cond, string name)
    {
        if (cond) { Passed++; }
        else { Failed++; Console.WriteLine($"  ✗ [{_group}] {name}"); }
    }

    public static void Eq<TV>(TV expected, TV actual, string name)
    {
        bool ok = EqualityComparer<TV>.Default.Equals(expected, actual);
        if (ok) Passed++;
        else { Failed++; Console.WriteLine($"  ✗ [{_group}] {name}：期望 {expected}，实际 {actual}"); }
    }

    public static void Bytes(byte[] expected, byte[] actual, string name)
    {
        bool ok = expected.AsSpan().SequenceEqual(actual);
        if (ok) Passed++;
        else { Failed++; Console.WriteLine($"  ✗ [{_group}] {name}：期望 {Core.Tools.HexCodec.Format(expected)}，实际 {Core.Tools.HexCodec.Format(actual)}"); }
    }

    public static void Throws<TE>(Action a, string name) where TE : Exception
    {
        try { a(); Failed++; Console.WriteLine($"  ✗ [{_group}] {name}：未抛出 {typeof(TE).Name}"); }
        catch (TE) { Passed++; }
        catch (Exception ex) { Failed++; Console.WriteLine($"  ✗ [{_group}] {name}：抛出了 {ex.GetType().Name}: {ex.Message}"); }
    }

    public static void Run(string name, Action a)
    {
        try { a(); }
        catch (Exception ex) { Failed++; Console.WriteLine($"  ✗ [{_group}] {name} 异常：{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}"); }
    }
}
