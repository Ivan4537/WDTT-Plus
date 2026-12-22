using System.Text;

namespace Tarvis.Admin;

public interface IProtectedDeploySession
{
    Task ArmOperationAsync(string staging, string attempt, CancellationToken token);
    Task FinishOperationAsync(string attempt, CancellationToken token, bool reconciled = false);
}

internal static class DeployOperation
{
    internal const string Runtime = "/var/lib/wdtt-server-installer/update-runtime/runtime";
    internal static byte[] RuntimeBytes()
    {
        using var source = typeof(DeployOperation).Assembly.GetManifestResourceStream("Tarvis.ServerOperation")!;
        using var memory = new MemoryStream(); source.CopyTo(memory); return memory.ToArray();
    }
    internal static string Step(string attempt, string command) => $"""
        set -euo pipefail
        umask 077
        step=$(mktemp /var/tmp/wdtt-operation-step.XXXXXX)
        trap 'rm -f -- "$step"' EXIT
        printf '%s\n' {DeployScripts.Quote(command)} > "$step"
        {DeployScripts.Quote(Runtime)} step {DeployScripts.Quote(attempt)} "$step"
        """;
    internal static byte[] Recovery(string attempt, DeployPaths? paths = null) => Encoding.UTF8.GetBytes(DeployScripts.Context(paths) + $"""

        [ -e "$BACKUP" ] || [ -L "$BACKUP" ] || exit 0
        regular "$BACKUP/attempt" && [ "$(cat "$BACKUP/attempt")" = {DeployScripts.Quote(attempt)} ] || exit 2
        case "$(cat "$BACKUP/state")" in
          committed)
        """ + "\n" + DeployScripts.Recovery(attempt, true, paths) + "\n;;\n*)\n" + DeployScripts.Recovery(attempt, false, paths) + "\n;;\nesac\n");
}
