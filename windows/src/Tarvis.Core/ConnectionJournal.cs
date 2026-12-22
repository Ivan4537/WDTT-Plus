using Tarvis.Protocol;
using System.Text.Json;

namespace Tarvis.Core;

public sealed record JournalRow(long First, long Last, string Level, string Message, long Count, int? Slot = null, long Timestamp = 0);

// Called under the runtime's state lock. Routine worker chatter must not evict
// lifecycle changes. Warnings and state changes end the routine grouping phase.
public sealed class ConnectionJournal
{
    private readonly List<LogEntry> entries = [];
    private readonly Dictionary<(int? Slot, string Message), long> routine = [];
    private long sequence;
    public void Add(string message, string level = "info", bool stateChange = false, int? slot = null, string code = "")
    {
        if (slot is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(slot));
        message = new Redactor([]).Clean(message);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool grouped = level == "info" && !stateChange && IsRoutine(message);
        if (!grouped) routine.Clear();
        long key = grouped ? routine.GetValueOrDefault((slot, message)) : 0;
        int index = key == 0 ? -1 : entries.FindIndex(x => x.Sequence == key);
        if (index < 0 && entries.LastOrDefault() is { } last && last.Slot == slot && last.Level == level && last.Message == message && last.Code == code && !stateChange)
            index = entries.Count - 1;
        if (index >= 0) entries[index] = entries[index] with { Repeats = (int)Math.Min(int.MaxValue, (long)entries[index].Repeats + 1), Timestamp = now };
        else
        {
            entries.Add(new(++sequence, level, message, 1, slot, now) { Code = code });
            if (grouped) routine[(slot, message)] = sequence;
            if (entries.Count(x => x.Slot == slot) > 100) entries.RemoveAt(entries.FindIndex(x => x.Slot == slot));
        }
    }
    private static bool IsRoutine(string message) => message.StartsWith("Проверка пути подключения", StringComparison.Ordinal) ||
        message.StartsWith("Рабочий канал подтверждён", StringComparison.Ordinal);
    // Retain each profile independently, while keeping IPC within its existing
    // bounded envelope. Polling clients merge these windows by instance/sequence.
    public LogEntry[] Snapshot(LogEntry? pinned = null)
    {
        var groups = entries.GroupBy(x => x.Slot).ToArray();
        int count = groups.Length == 0 ? 50 : 50 / groups.Length;
        var windows = groups.Select(x => x.TakeLast(count).Reverse().ToArray()).ToArray();
        var result = new List<LogEntry>(); int bytes = 0;
        // One current-operation summary may outlive ordinary journal churn.
        // It shares the existing count/byte budget, not an extra IPC field.
        if (pinned != null)
        {
            int size = JsonSerializer.SerializeToUtf8Bytes(pinned, PipeProtocol.Json).Length + 1;
            if (size <= 40 * 1024) { result.Add(pinned); bytes = size; }
        }
        for (int index = 0; index < count; index++)
            foreach (var window in windows)
                if (index < window.Length)
                {
                    if (result.Count >= 50 || result.Any(entry => entry.Sequence == window[index].Sequence)) continue;
                    int size = JsonSerializer.SerializeToUtf8Bytes(window[index], PipeProtocol.Json).Length + 1;
                    if (bytes + size > 40 * 1024) continue;
                    bytes += size; result.Add(window[index]);
                }
        return result.OrderBy(x => x.Sequence).ToArray();
    }

    public static IReadOnlyList<JournalRow> Compact(IEnumerable<LogEntry> source, string filter = "all")
    {
        // Projection only: errors can share a visual row while the exported
        // source keeps their positions relative to recovery and state changes.
        return source.TakeLast(400).Where(x => filter == "all" || filter == "problems" && x.Level is "error" or "warning" || x.Level == filter)
            .GroupBy(x => (x.Slot, Level: x.Level is "error" or "warning" ? x.Level : "info", Message: new Redactor([]).Clean(x.Message)))
            .Select(group => new JournalRow(group.Min(x => x.Sequence), group.Max(x => x.Sequence), group.Key.Level, group.Key.Message,
                group.Sum(x => Math.Max(1L, x.Repeats)), group.Key.Slot, group.Max(x => x.Timestamp)))
            .OrderByDescending(x => x.Timestamp).ThenByDescending(x => x.Last).ToArray();
    }
}
