using System.Threading.Channels;

namespace Tarvis.Core;

// Состояние транспорта меняется только в последовательном обработчике службы.
// Отключение пользователя очищает запрос подключения вне этого автомата.
public sealed class NetworkLifecycle
{
    public bool Sleeping { get; private set; }
    public bool Online { get; private set; } = true;
    public bool Available => Online && !Sleeping;

    public IReadOnlyList<string> Update(bool sleeping, bool online, bool networkChanged = false)
    {
        var commands = new List<string>();
        bool available = Available;
        if (networkChanged) commands.Add("CONNECTION_NETWORK");
        if (online != Online || networkChanged && online) commands.Add(online ? "CONNECTION_ONLINE" : "CONNECTION_OFFLINE");
        if (sleeping != Sleeping) commands.Add(sleeping ? "DEVICE_SLEEP" : "DEVICE_WAKE");
        Sleeping = sleeping; Online = online;
        if (Available != available) commands.Add(Available ? "RESUME" : "PAUSE");
        return commands;
    }
}

// Уведомления ОС не создают неограниченную очередь задач. Последнее состояние
// питания сохраняется отдельно, поэтому переполненная очередь не теряет resume.
public sealed class NetworkNotificationPump : IAsyncDisposable
{
    private readonly Channel<byte> notifications = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
    private readonly CancellationTokenSource stopping = new();
    private readonly Task worker, poller;
    private int sleeping, disposed;

    public NetworkNotificationPump(Func<bool, CancellationToken, Task> observe, TimeSpan? pollInterval = null)
    {
        ArgumentNullException.ThrowIfNull(observe);
        var interval = pollInterval ?? TimeSpan.FromSeconds(2);
        if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pollInterval));
        worker = RunAsync(observe, stopping.Token);
        poller = PollAsync(interval, stopping.Token);
    }
    public void Notify(bool? suspended = null)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        if (suspended.HasValue) Interlocked.Exchange(ref sleeping, suspended.Value ? 1 : 0);
        notifications.Writer.TryWrite(0);
    }
    private async Task RunAsync(Func<bool, CancellationToken, Task> observe, CancellationToken token)
    {
        try
        {
            while (await notifications.Reader.WaitToReadAsync(token))
            {
                while (notifications.Reader.TryRead(out _)) { }
                await observe(Volatile.Read(ref sleeping) != 0, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    private async Task PollAsync(TimeSpan interval, CancellationToken token)
    {
        using var timer = new PeriodicTimer(interval);
        try { while (await timer.WaitForNextTickAsync(token)) Notify(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    public async ValueTask DisposeAsync()
    {
        bool first = Interlocked.Exchange(ref disposed, 1) == 0;
        if (first)
        { stopping.Cancel(); notifications.Writer.TryComplete(); }
        await Task.WhenAll(worker, poller);
        if (first) stopping.Dispose();
    }
}
