namespace Tarvis.Core;

public sealed class VkAccountPowerWarning
{
    private double? start;
    public void Change(double before) => start ??= before;
    public void Reset() => start = null;
    public bool Finish(double after)
    {
        bool warn = start is <= 18 && after > 18;
        Reset(); return warn;
    }
}
