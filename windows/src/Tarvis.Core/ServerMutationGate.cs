namespace Tarvis.Core;

// A user-requested disconnect/exit waits for the bounded server operation.
// It must not tear down the VPN while that operation or its recovery uses SSH.
public sealed class ServerMutationGate
{
    private TaskCompletionSource? pending;
    public Task? Completion => Volatile.Read(ref pending)?.Task;
    public async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref pending, completion, null) != null)
            throw new InvalidOperationException("A server mutation is already running.");
        try { return await action(); }
        finally
        {
            Interlocked.CompareExchange(ref pending, null, completion);
            completion.SetResult();
        }
    }
}
