namespace SteamAutoReplyBot;

internal sealed class ReplyLifetime : IDisposable
{
    private readonly object gate = new();
    private CancellationTokenSource? current = new();

    public CancellationToken Token
    {
        get { lock (gate) return current?.Token ?? new CancellationToken(true); }
    }

    public void Reset()
    {
        CancellationTokenSource? previous;
        lock (gate)
        {
            previous = current;
            if (previous is null) return;
            current = new();
        }
        previous.Cancel();
        previous.Dispose();
    }

    public void Dispose()
    {
        CancellationTokenSource? previous;
        lock (gate)
        {
            previous = current;
            current = null;
        }
        previous?.Cancel();
        previous?.Dispose();
    }
}
