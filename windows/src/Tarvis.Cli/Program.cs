using Tarvis.Core;
using Tarvis.Platform;
using Tarvis.Admin;
using System.Text;

// Одинаковый UTF-8 для терминала, перенаправления и автоматизации на Windows.
// Иначе OEM-кодировка повреждает русские названия и секреты из stdin.
Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);

using var lifetime = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; lifetime.Cancel(); };
if ((args.FirstOrDefault() == "set-secret" || args.Contains("--password-stdin") || args.Contains("--stdin")) && !Console.IsInputRedirected)
{
    Console.Error.WriteLine("Для секретов нужен перенаправленный stdin. Не вводите пароль аргументом командной строки.");
    return 2;
}
var client = new PipeClient();
var vault = new UserVault();
using var gateway = new RemoteGateway();
var managed = new ManagedProfiles(vault, gateway);
if (args.FirstOrDefault() == "managed")
    return await new ManagedCommands(vault, managed, Console.In, Console.Out, Console.Error, (launch, token) => {
        token.ThrowIfCancellationRequested();
        if (!Tarvis.Protocol.RemoteDocuments.ExternalUrl(launch.Url) || launch.Fallback.Length > 0 && !Tarvis.Protocol.RemoteDocuments.ExternalUrl(launch.Fallback)) return Task.FromResult(false);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(launch.Url) { UseShellExecute = true }); return Task.FromResult(true); }
        catch {
            if (launch.Fallback.Length == 0) return Task.FromResult(false);
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(launch.Fallback) { UseShellExecute = true }); return Task.FromResult(true); }
            catch { return Task.FromResult(false); }
        }
    }, (payload, token) => { token.ThrowIfCancellationRequested(); return Task.FromResult(PrivateClipboard.Copy(payload)); }).RunAsync(args, lifetime.Token);
if (args.FirstOrDefault() is "server" or "server-config" or "server-forget")
    return await new AdminCommands(new UserVault(), new AdminClient(new SshAdminTransport()), Console.In, Console.Out, Console.Error).RunAsync(args, lifetime.Token);
return await new HeadlessCommands(vault, client.CallAsync, Console.In, Console.Out, Console.Error, managed).RunAsync(args, lifetime.Token);
