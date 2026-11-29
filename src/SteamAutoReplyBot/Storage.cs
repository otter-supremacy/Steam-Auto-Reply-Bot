using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SteamAutoReplyBot;

public sealed class DataStore
{
    public string Root { get; }
    private readonly object gate = new();
    private AppSettings settings;

    public DataStore(string root)
    {
        Root = Path.GetFullPath(root);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Root);
        else Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        settings = Read<AppSettings>("settings.json") ?? new();
        if (settings.SchemaVersion != 1 || settings.Accounts is null)
            throw new ArgumentException("This data directory has an unsupported settings format.");
        foreach (var account in settings.Accounts) account.Validate();
    }

    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamAutoReplyBot");

    public AppSettings Settings { get { lock (gate) return JsonDefaults.Clone(settings); } }

    public AccountSettings? Account(string id)
    {
        lock (gate)
        {
            var account = settings.Accounts.Find(profile => profile.Id == id);
            return account is null ? null : JsonDefaults.Clone(account);
        }
    }

    public AccountSettings Add(string label)
    {
        var account = new AccountSettings { Label = label };
        lock (gate)
        {
            var next = JsonDefaults.Clone(settings);
            next.Accounts.Add(account);
            Commit(next, account);
            return JsonDefaults.Clone(account);
        }
    }

    public AccountSettings Update(string id, Action<AccountSettings> update)
    {
        lock (gate)
        {
            var next = JsonDefaults.Clone(settings);
            var account = next.Accounts.Find(profile => profile.Id == id) ?? throw new KeyNotFoundException("Steam profile not found.");
            update(account);
            Commit(next, account);
            return JsonDefaults.Clone(account);
        }
    }

    public void Remove(string id)
    {
        lock (gate)
        {
            var next = JsonDefaults.Clone(settings);
            if (next.Accounts.RemoveAll(profile => profile.Id == id) == 0) throw new KeyNotFoundException("Steam profile not found.");
            Commit(next);
            foreach (var file in new[] { $"group-fallbacks-{id}.json", $"group-regulars-{id}.json",
                $"group-auto-join-{id}.json", GroupMembershipHistory.FileName(id) })
                File.Delete(Resolve(file));
        }
    }

    private void Commit(AppSettings next, AccountSettings? changed = null)
    {
        changed?.Validate();
        Write("settings.json", next);
        settings = next;
    }

    public T? Read<T>(string name)
    {
        lock (gate)
        {
            var path = Resolve(name);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonDefaults.Options) : default;
        }
    }

    public void Write<T>(string name, T value)
    {
        lock (gate) WriteAtomic(Resolve(name), stream => JsonSerializer.Serialize(stream, value, JsonDefaults.Options));
    }

    public string Resolve(string name)
    {
        if (name.Length == 0 || name is "." or ".." || name != Path.GetFileName(name)) throw new ArgumentException("Invalid data file name.");
        return Path.Combine(Root, name);
    }

    internal static void WriteAtomic(string path, Action<Stream> write)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                write(stream);
                stream.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
}

public sealed class SecretVault(DataStore store)
{
    private readonly object gate = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SteamAutoReplyBot.sessions.v1");

    public void Save(string id, SessionSecret secret)
    {
        lock (gate)
        {
            var raw = JsonSerializer.SerializeToUtf8Bytes(secret, JsonDefaults.Options);
            try
            {
                var bytes = OperatingSystem.IsWindows() ? ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser) : raw;
                DataStore.WriteAtomic(store.Resolve($"session-{id}.secret"), stream => stream.Write(bytes));
            }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
    }

    public SessionSecret? Get(string id)
    {
        lock (gate)
        {
            var path = store.Resolve($"session-{id}.secret");
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            try
            {
                var raw = OperatingSystem.IsWindows() ? ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser) : bytes;
                try { return JsonSerializer.Deserialize<SessionSecret>(raw, JsonDefaults.Options); }
                finally { CryptographicOperations.ZeroMemory(raw); }
            }
            catch (Exception error) when (error is CryptographicException or JsonException) { return null; }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
    }

    public void Forget(string id) { lock (gate) File.Delete(store.Resolve($"session-{id}.secret")); }
}

public sealed class EventLog(DataStore store)
{
    private readonly Queue<LogEntry> entries = new((store.Read<LogEntry[]>("events.json") ?? []).TakeLast(200));

    public void Add(string level, string? accountId, string message)
    {
        // Callers supply fixed messages and result codes. Chat text and authentication payloads stay out of the log.
        lock (entries)
        {
            entries.Enqueue(new(DateTimeOffset.UtcNow, level, accountId, message));
            while (entries.Count > 200) entries.Dequeue();
            try { store.Write("events.json", entries.ToArray()); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    public LogEntry[] Entries(string id)
    {
        lock (entries) return entries.Where(entry => entry.AccountId == id).Reverse().Take(30).ToArray();
    }
}
