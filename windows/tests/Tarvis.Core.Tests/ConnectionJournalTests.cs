using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class ConnectionJournalTests
{
    [Fact]
    public void AlternatingWorkerChatterDoesNotEvictConnectionLifecycle()
    {
        var journal = new ConnectionJournal(); journal.Add("VPN готов", stateChange: true);
        for (int i = 0; i < 1000; i++) { journal.Add("Проверка пути подключения"); journal.Add("Рабочий канал подтверждён"); }
        var entries = journal.Snapshot();
        Assert.Equal(3, entries.Length); Assert.Equal("VPN готов", entries[0].Message);
        Assert.All(entries.Skip(1), entry => Assert.Equal(1000, entry.Repeats));
    }
    [Fact]
    public void RecoveryAndWarningBoundariesRemainInTheExportedSequence()
    {
        var journal = new ConnectionJournal();
        journal.Add("Проверка пути подключения"); journal.Add("Потеря сети", "warning");
        journal.Add("Проверка пути подключения"); journal.Add("VPN готов", stateChange: true);
        journal.Add("Проверка пути подключения");
        var raw = journal.Snapshot(); Assert.Equal(5, raw.Length);
        Assert.Equal("Потеря сети", raw[1].Message); Assert.Equal("VPN готов", raw[3].Message);
        var compact = ConnectionJournal.Compact(raw);
        Assert.Equal(3, compact.Count); Assert.Equal(3, compact.Single(x => x.Message == "Проверка пути подключения").Count);
        Assert.Single(ConnectionJournal.Compact(raw, "problems"));
    }
    [Fact]
    public void LevelsAreNotMergedAndCountersAreSummedWithoutIntegerOverflow()
    {
        var rows = ConnectionJournal.Compact([new(1, "warning", "Событие", int.MaxValue), new(2, "error", "Событие", 1), new(3, "warning", "Событие", int.MaxValue)]);
        Assert.Equal(2, rows.Count); Assert.Equal(2L * int.MaxValue, rows.Single(x => x.Level == "warning").Count);
        Assert.Single(ConnectionJournal.Compact([new(1, "warning", "А", 1), new(2, "info", "Б", 1)], "problems"));
    }
    [Fact]
    public void JournalRemainsBoundedAndDoesNotGroupUnrelatedLifecycleMessages()
    {
        var journal = new ConnectionJournal(); for (int i = 0; i < 200; i++) journal.Add("Состояние " + i, stateChange: true);
        Assert.Equal(50, journal.Snapshot().Length); Assert.Equal(200, journal.Snapshot()[^1].Sequence);
    }
}
