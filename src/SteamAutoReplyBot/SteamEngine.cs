using System.Collections.Concurrent;

namespace SteamAutoReplyBot;

public sealed class SteamEngine(DataStore store, SecretVault vault, EventLog events) : BackgroundService
{
    private readonly ConcurrentDictionary<string, SteamSession> sessions = new();
    private readonly SemaphoreSlim changes = new(1, 1);
    private bool stopping;

    public AccountState[] Snapshot() => store.Settings.Accounts.Select(config =>
        new AccountState(config.Id, config.Label, config.Paused, sessions.TryGetValue(config.Id, out var session)
            ? session.Snapshot() : new AccountView())).ToArray();

    public async Task LoginAsync(string id, LoginRequest request)
    {
        if (request.Method is not ("password" or "qr")) throw new ArgumentException("Choose password or QR sign-in.");
        if (request.Method == "password" && (string.IsNullOrWhiteSpace(request.LoginName) || string.IsNullOrEmpty(request.Password)))
            throw new ArgumentException("Enter the account login name and password.");
        if (request.Password?.Length > 512 || request.LoginName?.Length > 100) throw new ArgumentException("Sign-in input is too long.");

        await changes.WaitAsync();
        try
        {
            if (request.Method == "password" && store.Settings.Accounts.Any(profile =>
                profile.Id != id && string.Equals(vault.Get(profile.Id)?.LoginName, request.LoginName?.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("That Steam account is already signed in under another profile.");
            await ReplaceAsync(id, request);
        }
        finally { changes.Release(); }
    }

    private async Task ReplaceAsync(string id, LoginRequest? request = null)
    {
        if (stopping) return;
        if (store.Account(id) is null) throw new KeyNotFoundException("Steam profile not found.");
        if (sessions.TryRemove(id, out var old)) await old.DisposeAsync();
        var session = new SteamSession(id, store, vault, events, request);
        sessions[id] = session;
        session.Start();
    }

    public bool SubmitGuard(string id, string code) =>
        sessions.TryGetValue(id, out var session) && session.SubmitGuard(code);

    internal SteamSession GroupSession(string id)
    {
        if (store.Account(id) is null) throw new KeyNotFoundException("Steam profile not found.");
        return sessions.TryGetValue(id, out var session) ? session
            : throw new ArgumentException("Sign in to Steam to manage joined groups.");
    }

    public AccountSettings SetPaused(string id, bool paused)
    {
        var profile = store.Update(id, account => account.Paused = paused);
        if (sessions.TryGetValue(id, out var session)) session.SettingsChanged();
        return profile;
    }

    public AccountSettings SetReplies(string id, ReplySettings settings)
    {
        var profile = store.Update(id, account => account.Replies = settings);
        if (sessions.TryGetValue(id, out var session)) session.SettingsChanged();
        return profile;
    }

    public async Task ForgetAsync(string id, bool remove = false)
    {
        await changes.WaitAsync();
        try
        {
            if (store.Account(id) is null) throw new KeyNotFoundException("Steam profile not found.");
            if (sessions.TryRemove(id, out var session)) await session.DisposeAsync();
            vault.Forget(id);
            if (remove) store.Remove(id);
        }
        finally { changes.Release(); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            do
            {
                await changes.WaitAsync(stoppingToken);
                try
                {
                    foreach (var profile in store.Settings.Accounts)
                    {
                        try
                        {
                            if (!sessions.TryGetValue(profile.Id, out var session))
                            {
                                if (vault.Get(profile.Id) is not null) await ReplaceAsync(profile.Id);
                            }
                            else if (DateTimeOffset.UtcNow - session.LastPumpUtc > TimeSpan.FromMinutes(2)
                                && vault.Get(profile.Id) is not null && session.Snapshot().State != "auth_required")
                            {
                                events.Add("warning", profile.Id, "Restarting a stalled Steam connection.");
                                await ReplaceAsync(profile.Id);
                            }
                            else session.Tick(DateTimeOffset.UtcNow);
                        }
                        catch (Exception error) { events.Add("warning", profile.Id, "Steam worker check failed: " + error.GetType().Name); }
                    }
                }
                finally { changes.Release(); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            await changes.WaitAsync();
            try
            {
                stopping = true;
                foreach (var session in sessions.Values) await session.DisposeAsync();
                sessions.Clear();
            }
            finally { changes.Release(); }
        }
    }
}
