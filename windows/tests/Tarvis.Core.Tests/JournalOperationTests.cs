using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class JournalOperationTests
{
    private static readonly DateTimeOffset at = DateTimeOffset.Parse("2026-11-25T14:00:00.1234567Z");

    [Fact]
    public void StoredFailureRetainsActionSectionProfileAndSeverityAfterRestart()
    {
        string saved = FailureDiagnostics.Format(new InvalidOperationException("private password"), FailureArea.Operation,
            "profile_validation", new("Сохранить профиль", "Параметры профиля", 1, "warning"), at);
        var entry = Assert.Single(SavedFailureHistory.Read(saved).Operations);
        Assert.Equal(1, entry.Slot);
        Assert.Equal("warning", entry.Level);
        Assert.Equal(at.UtcTicks, entry.Sequence);
        Assert.Contains("Параметры профиля · «Сохранить профиль»", entry.Message);
        Assert.DoesNotContain("private password", saved);
    }

    [Fact]
    public void SameFailureInDifferentActionsDoesNotMergeButRepeatedSameActionDoes()
    {
        string Saved(string action, DateTimeOffset time) => FailureDiagnostics.Format(new IOException(), FailureArea.Operation,
            "timeout", new(action, "Резервные копии", 0, "warning"), time);
        var entries = SavedFailureHistory.Read(Saved("Обновить список", at) + Saved("Удалить копию", at.AddSeconds(1)) +
            Saved("Обновить список", at.AddSeconds(2))).Operations;
        var rows = ConnectionJournal.Compact(entries);
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, rows.Single(x => x.Message.Contains("Обновить список")).Count);
        Assert.Equal(1, rows.Single(x => x.Message.Contains("Удалить копию")).Count);
    }

    [Fact]
    public void UnknownRemoteLabelsAndSectionsNeverBecomeDiagnosticMetadata()
    {
        string raw = FailureDiagnostics.Format(new Exception("password=private"), FailureArea.Operation, "timeout",
            new("Скачать https://private.invalid/?token=private", "C:\\Users\\private", 8, "private"), at);
        var entry = Assert.Single(SavedFailureHistory.Read(raw).Operations);
        Assert.Contains("Приложение · «Действие приложения»", entry.Message);
        Assert.Null(entry.Slot);
        Assert.Equal("error", entry.Level);
        Assert.DoesNotContain("private", raw);
        Assert.DoesNotContain("https://", raw);
    }

    [Fact]
    public void ExportRejectsForgedContextAndPreservesKnownContextOnly()
    {
        string input = FailureDiagnostics.Format(new IOException(), FailureArea.Operation, "timeout", at: at) +
            "Действие: secret-value\nРаздел: secret-path\nПрофиль: 99\nУровень: secret-level\n";
        string safe = SupportDiagnostics.SafeFailureLog(input);
        Assert.DoesNotContain("secret", safe);
        Assert.DoesNotContain("Профиль:", safe);
        var entry = Assert.Single(SavedFailureHistory.Read(input).Operations);
        Assert.Null(entry.Slot);
        Assert.Contains("Прежняя запись без названия действия", entry.Message);
    }

    [Fact]
    public void LegacyProfileValidationDoesNotInventActionOrTodaysProfile()
    {
        var entry = Assert.Single(SavedFailureHistory.Read(FailureDiagnostics.Format(new Exception(), FailureArea.Operation,
            "profile_validation", at: at)).Operations);
        Assert.Null(entry.Slot);
        Assert.Contains("без названия действия", entry.Message);
        Assert.DoesNotContain("Сохранить профиль", entry.Message);
    }

    [Fact]
    public void RotationDoesNotChangeStoredEventIdentityOrOverwriteOtherEvents()
    {
        string First(DateTimeOffset time) => FailureDiagnostics.Format(new IOException(), FailureArea.Operation, "timeout",
            new("Обновить список", "Клиенты сервера", 0, "warning"), time);
        var history = new JournalHistory(); var instance = Guid.NewGuid();
        history.Observe(instance, SavedFailureHistory.Read(First(at) + First(at.AddSeconds(1))).Operations);
        history.Observe(instance, SavedFailureHistory.Read(First(at.AddSeconds(1)) + First(at.AddSeconds(2))).Operations);
        Assert.Equal(3, history.ForSlot(0).Length);
    }

    [Fact]
    public void RestoringLongHistoryRetainsRecentActions()
    {
        var history = new JournalHistory();
        history.Observe(Guid.NewGuid(), Enumerable.Range(1, 200).Select(i => new LogEntry(i, "warning", "Событие " + i, 1, 0, i)));
        Assert.Equal(100, history.ForSlot(0).Length);
        Assert.Contains(history.ForSlot(0), x => x.Sequence == 200);
        Assert.DoesNotContain(history.ForSlot(0), x => x.Sequence == 1);
    }

    [Fact]
    public void UnknownFailureRemainsReadableAndKeepsTechnicalEvidence()
    {
        var saved = SavedFailureHistory.Read(FailureDiagnostics.Format(new IOException("secret"), FailureArea.Operation,
            "application_error", new("Сохранить журнал", "Журнал", null, "error"), at));
        Assert.Contains("Сохранить журнал", Assert.Single(saved.Operations).Message);
        Assert.Contains("System.IO.IOException", saved.Technical);
        Assert.DoesNotContain("secret", saved.Technical);
    }

    [Theory]
    [InlineData("Настройки")]
    [InlineData("Журнал")]
    [InlineData("Приложение и устройство")]
    public void HeaderConnectionFailureBelongsToItsProfileOnEveryPage(string page)
    {
        var operation = JournalOperation.Capture("Подключить", page, 2, "warning");
        Assert.Equal(2, operation.Slot);
        Assert.Equal("Подключение", operation.Section);
        Assert.Null(JournalOperation.Capture("Сохранить журнал", "Журнал", 2, "error").Slot);
    }

    [Fact]
    public void FileFailureRetainsReasonWithoutThePrivateFileNameAfterRestart()
    {
        var error = new FileNotFoundException("private explanation", "C:\\Users\\private\\file");
        var entry = Assert.Single(SavedFailureHistory.Read(FailureDiagnostics.Format(error, FailureArea.Operation,
            LocalOperationFailure.Code(error), new("Сохранить отчёт", "Приложение и устройство", null, "error"), at)).Operations);
        Assert.Contains("Сохранить отчёт", entry.Message);
        Assert.Contains("Файл или папка", entry.Message);
        Assert.DoesNotContain("private", entry.Message);
    }

    [Fact]
    public void ProfileValidationRetainsFieldReasonWithoutTheEnteredValueAfterRestart()
    {
        var error = new ProfileEditException("private.invalid", "profile_host");
        var entry = Assert.Single(SavedFailureHistory.Read(FailureDiagnostics.Format(error, FailureArea.Operation,
            error.Code, new("Сохранить профиль", "Параметры профиля", 0, "warning"), at)).Operations);
        Assert.Contains("адрес сервера", entry.Message);
        Assert.DoesNotContain("private.invalid", entry.Message);
        Assert.Equal("profile_host", entry.Code);
    }

    [Fact]
    public void CancellationStaysInformationalAfterRestart()
    {
        var entry = Assert.Single(SavedFailureHistory.Read(FailureDiagnostics.Format(new OperationCanceledException(), FailureArea.Operation,
            "cancelled", new("Подключить", "Подключение", 2, "info"), at)).Operations);
        Assert.Equal("info", entry.Level);
        Assert.Equal(2, entry.Slot);
        Assert.Contains("Запрос отменён", entry.Message);
    }
}
