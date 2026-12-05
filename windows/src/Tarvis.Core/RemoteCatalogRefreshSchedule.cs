namespace Tarvis.Core;

// A catalog read is independent of profile state and never executes an action.
public sealed class RemoteCatalogRefreshSchedule
{
    private bool reading;
    private int failures;
    public DateTimeOffset NextAttemptAt { get; private set; } = DateTimeOffset.MinValue;
    public bool TryBegin(DateTimeOffset now, bool force = false)
    {
        if (reading || !force && now < NextAttemptAt) return false;
        reading = true; return true;
    }
    public void Complete(DateTimeOffset now, bool success)
    {
        if (!reading) throw new InvalidOperationException();
        reading = false;
        failures = success ? 0 : Math.Min(failures + 1, 5);
        int seconds = success ? 300 : failures switch { 1 => 30, 2 => 60, 3 => 120, _ => 300 };
        NextAttemptAt = now.AddSeconds(seconds);
    }
}
