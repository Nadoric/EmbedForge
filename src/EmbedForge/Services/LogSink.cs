using System.Text;
using System.Windows.Controls;
using System.Windows.Threading;

namespace EmbedForge.Services;

/// <summary>线程安全的日志输出：后台线程写入，UI 定时批量刷新到 TextBox。</summary>
public sealed class LogSink
{
    readonly TextBox _box;
    readonly StringBuilder _pending = new();
    readonly object _lock = new();
    readonly DispatcherTimer _timer;

    public LogSink(TextBox box)
    {
        _box = box;
        _timer = new DispatcherTimer(DispatcherPriority.Background, box.Dispatcher) { Interval = TimeSpan.FromMilliseconds(60) };
        _timer.Tick += (_, _) => Flush();
        _timer.Start();
    }

    public void Write(string line)
    {
        lock (_lock) _pending.Append('[').Append(DateTime.Now.ToString("HH:mm:ss")).Append("] ").AppendLine(line);
    }

    public void Separator(string title)
    {
        lock (_lock) _pending.AppendLine().Append("──────── ").Append(title).AppendLine(" ────────");
    }

    public void Flush()
    {
        string s;
        lock (_lock)
        {
            if (_pending.Length == 0) return;
            s = _pending.ToString();
            _pending.Clear();
        }
        _box.AppendText(s);
        if (_box.Text.Length > 400_000) _box.Text = _box.Text[^300_000..];
        _box.ScrollToEnd();
    }

    public void Clear()
    {
        lock (_lock) _pending.Clear();
        _box.Clear();
    }
}
