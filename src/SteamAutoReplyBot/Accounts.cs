namespace SteamAutoReplyBot;

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public List<AccountSettings> Accounts { get; set; } = [];
}

public sealed class AccountSettings
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = "";
    public bool Paused { get; set; }
    public ReplySettings Replies { get; set; } = new();

    public void Validate()
    {
        if (!Guid.TryParseExact(Id, "N", out _)) throw new ArgumentException("Invalid account ID.");
        Label = Label?.Trim() ?? "";
        if (Label.Length is < 1 or > 80) throw new ArgumentException("Use an account label of 1 to 80 characters.");
        if (Replies is null) throw new ArgumentException("Reply settings are required.");
        Replies.Validate();
    }
}

public sealed record ReplySettings
{
    public AfkSettings Afk { get; init; } = new();
    public GroupReplySettings GroupReplies { get; init; } = new();
    public AiReplySettings AiReplies { get; init; } = new();
    public AutoJoinSettings AutoJoinGroups { get; init; } = new();

    public void Validate()
    {
        if (Afk is null || GroupReplies is null || AiReplies is null || AutoJoinGroups is null)
            throw new ArgumentException("Reply settings are incomplete.");
        Afk.Validate();
        GroupReplies.Validate();
        AiReplies.Validate();
        if (AutoJoinGroups.DailyLimit is < 1 or > 25) throw new ArgumentException("Daily Steam group join limit must be 1–25.");
    }
}

public sealed class AccountView
{
    public string State { get; set; } = "signed_out";
    public string Detail { get; set; } = "Sign in to Steam to receive messages.";
    public bool LoggedIn { get; set; }
    public bool HasSavedSession { get; set; }
    public string? PersonaName { get; set; }
    public string? SteamId { get; set; }
    public DateTimeOffset? ConnectedSince { get; set; }
    public GroupJoinActivity[] GroupJoinActivity { get; set; } = [];
    public byte[]? QrPng { get; set; }
}

public sealed record AccountState(string Id, string Label, bool Paused, AccountView Session);
public sealed record GroqKeyRequest(string? Key);
public sealed record QwenKeyRequest(string? Mode, string? Key);
public sealed record PairRequest(string? Key);
