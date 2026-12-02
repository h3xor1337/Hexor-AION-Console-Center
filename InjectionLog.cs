using System.Collections.Concurrent;
using System.Text;

namespace Hexor;

public static class InjectionLog
{
    public sealed record Entry(DateTimeOffset Timestamp, string Message);

    static readonly object gate = new();
    static readonly List<Entry> entries = new(256);
    const int MaxEntries = 500;
    public static event Action? Changed;

    public static void Add(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var entry = new Entry(DateTimeOffset.Now, message.Trim());
        lock (gate)
        {
            entries.Add(entry);
            if (entries.Count > MaxEntries)
                entries.RemoveRange(0, entries.Count - MaxEntries);
        }
        try { Changed?.Invoke(); } catch { /* listeners must not break injection */ }
    }

    public static IReadOnlyList<Entry> Snapshot()
    {
        lock (gate) return entries.ToArray();
    }

    public static string RenderText()
    {
        var snap = Snapshot();
        if (snap.Count == 0) return "No injection logs recorded.";
        var sb = new StringBuilder(snap.Count * 96);
        foreach (var e in snap)
        {
            sb.Append('[').Append(e.Timestamp.ToLocalTime().ToString("HH:mm:ss")).Append("] ");
            sb.AppendLine(e.Message);
        }
        return sb.ToString().TrimEnd();
    }

    public static void Clear()
    {
        lock (gate) entries.Clear();
        try { Changed?.Invoke(); } catch { }
    }
}
