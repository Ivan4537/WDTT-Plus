namespace Tarvis.Core;

public sealed class HoldConfirmation
{
    private long? started;
    private bool completed;
    public double Progress { get; private set; }
    public int SecondsRemaining => Math.Max(0, (int)Math.Ceiling(3 * (1 - Progress)));
    public bool Update(bool pressed, bool ready, long milliseconds)
    {
        if (!pressed || !ready) { Reset(); return false; }
        if (completed) return false;
        started ??= milliseconds;
        Progress = Math.Clamp((milliseconds - started.Value) / 3000d, 0, 1);
        if (Progress < 1) return false;
        completed = true; return true;
    }
    public void Reset() { started = null; completed = false; Progress = 0; }
}
