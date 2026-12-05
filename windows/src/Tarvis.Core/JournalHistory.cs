using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed class JournalHistory
{
    private readonly Dictionary<(Guid Instance, long Sequence), LogEntry> entries = [];
    private long actionSequence;
    public void Observe(Guid instance, IEnumerable<LogEntry> source)
    {
        foreach (var item in source.TakeLast(100))
        {
            if (item.Slot is < 0 or > 2 || item.Sequence < 0 || item.Timestamp is < 0 or > 253402300799999) continue;
            var key = (instance, item.Sequence);
            if (entries.TryGetValue(key, out var before) && (item.Timestamp < before.Timestamp || item.Repeats < before.Repeats)) continue;
            entries[key] = item with { Message = new Redactor([]).Clean(item.Message), Code = FailureDiagnostics.KnownCode(item.Code) ? item.Code : "" };
        }
        Trim();
    }
    public void AddAction(int? slot, string level, string message, string code = "")
    {
        if (slot is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(slot));
        long sequence = ++actionSequence;
        entries[(Guid.Empty, -sequence)] = new(sequence, level, new Redactor([]).Clean(message), 1, slot, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            { Code = FailureDiagnostics.KnownCode(code) ? code : "" };
        Trim();
    }
    public LogEntry[] All() => entries.Values.OrderBy(x => x.Timestamp).ThenBy(x => x.Sequence).ToArray();
    public LogEntry[] ForSlot(int? slot) => All().Where(x => x.Slot == slot).ToArray();
    public LogEntry[] ForConnection(int slot)
    {
        if (slot is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(slot));
        return All().Where(x => x.Slot == null || x.Slot == slot).ToArray();
    }
    public bool HasSlot(int slot) => entries.Values.Any(x => x.Slot == slot);
    private void Trim()
    {
        foreach (var group in entries.GroupBy(x => x.Value.Slot).ToArray())
            foreach (var old in group.OrderByDescending(x => x.Value.Timestamp).ThenByDescending(x => x.Value.Sequence).Skip(100))
                entries.Remove(old.Key);
    }
}
