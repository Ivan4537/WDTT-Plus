using System.Globalization;

namespace Tarvis.Installation;

internal static class InstallerExitEvent
{
    internal static string Name(int processId, long started) =>
        string.Format(CultureInfo.InvariantCulture, @"Global\Tarvis.InstallerExit.v1.{0}.{1}", processId, started);
}
