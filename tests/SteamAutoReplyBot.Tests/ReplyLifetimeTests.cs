using Xunit;

namespace SteamAutoReplyBot.Tests;

public sealed class ReplyLifetimeTests
{
    [Fact]
    public async Task PausingAndResumingCancelsAnOldSendAndKeepsNewMessages()
    {
        using var lifetime = new ReplyLifetime();
        var old = lifetime.Token;
        var sent = false;
        var send = AutomaticReplyDelay.SendAsync(() => true, () =>
        {
            sent = true;
            return Task.CompletedTask;
        }, old);

        lifetime.Reset();
        lifetime.Reset();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.False(sent);
        Assert.False(lifetime.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task NewMessagesNeverJoinACancelledReplyQueue()
    {
        using var lifetime = new ReplyLifetime();
        var queue = new PrivateReplyQueue();
        var received = new List<string>();
        Task Record(string message, CancellationToken cancellation)
        {
            received.Add(message);
            return Task.CompletedTask;
        }

        var queued = queue.OfferAsync(1, "before pause", false, Record, lifetime.Token);
        lifetime.Reset();
        await queue.OfferAsync(1, "after resume", false, Record, lifetime.Token);
        await queued;

        Assert.Equal(["after resume"], received);
    }
}
