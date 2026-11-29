using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteamAutoReplyBot;

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;
}

public sealed class ScheduleSettings
{
    public bool Enabled { get; set; }
    public string TimeZone { get; set; } = TimeZoneInfo.Local.Id;
    public string Start { get; set; } = "00:00";
    public string End { get; set; } = "00:00";
    public List<DayOfWeek> Days { get; set; } = Enum.GetValues<DayOfWeek>().ToList();
    public void Validate()
    {
        if (Days is null || TimeZone is null) throw new ArgumentException("Schedule settings are incomplete.");
        if (!TimeOnly.TryParseExact(Start, "HH:mm", out _) || !TimeOnly.TryParseExact(End, "HH:mm", out _)) throw new ArgumentException("Schedule times must use HH:mm.");
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(TimeZone); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { throw new ArgumentException("Unknown schedule time zone."); }
        if (Days.Any(x => !Enum.IsDefined(x))) throw new ArgumentException("Invalid day.");
    }
}

public sealed class AiReplySettings
{
    public bool PrivateMessages { get; set; }
    public bool Groups { get; set; }
    public string Instructions { get; set; } = "Use casual, friendly language. Keep replies to one or two short sentences. Say you are an automated assistant replying while the account owner is away. Do not invent facts about the owner.";
    public string? QwenInstructions { get; set; }
    public int DailyLimit { get; set; } = 100;
    public int CooldownSeconds { get; set; } = 15;
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Instructions) || Instructions.Length > 2000) throw new ArgumentException("AI instructions must be 1–2000 characters.");
        if (QwenInstructions is not null && (string.IsNullOrWhiteSpace(QwenInstructions) || QwenInstructions.Length > 2000))
            throw new ArgumentException("Qwen instructions must be 1–2000 characters.");
        if (DailyLimit is < 1 or > 500) throw new ArgumentException("AI daily limit must be 1–500 requests per model per account.");
        if (CooldownSeconds is < 2 or > 3600) throw new ArgumentException("AI cooldown must be 2–3600 seconds.");
    }
}

public sealed class GroupReplySettings
{
    public bool Enabled { get; set; }
    public bool AutoLeaveReadOnlyGroups { get; set; }
    public List<string> Messages { get; set; } = ["", "", ""];
    public int CooldownSeconds { get; set; } = 5;
    public List<string> ExcludedGroupIds { get; set; } = [];

    internal bool AllowsGroup(ulong id) => Enabled && id != 0 &&
        !ExcludedGroupIds.Contains(id.ToString(CultureInfo.InvariantCulture));

    public void Validate()
    {
        if (Messages is null || Messages.Count != 3 || Messages.Any(x => x is null || x.Length > 500 || (Enabled && string.IsNullOrWhiteSpace(x))))
            throw new ArgumentException("Enter three group replies of 1–500 characters before enabling.");
        if (CooldownSeconds is < 1 or > 3600) throw new ArgumentException("Group reply cooldown must be 1–3600 seconds.");
        if (ExcludedGroupIds is null || ExcludedGroupIds.Count > 4096 || ExcludedGroupIds.Any(value =>
            !ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0 ||
            value != id.ToString(CultureInfo.InvariantCulture)))
            throw new ArgumentException("Excluded Steam chat group IDs are invalid.");
        ExcludedGroupIds = [.. ExcludedGroupIds.Distinct()];
    }
}

public sealed class AfkSettings
{
    public bool Enabled { get; set; }
    public string Message { get; set; } = "I am AFK right now and will respond later.";
    public int CooldownMinutes { get; set; } = 10;
    public List<string> ExcludedFriends { get; set; } = [];
    public ScheduleSettings QuietHours { get; set; } = new() { Start = "23:00", End = "07:00" };
    public void Validate()
    {
        if (QuietHours is null || ExcludedFriends is null) throw new ArgumentException("Invalid AFK settings or excluded friend IDs.");
        if (string.IsNullOrWhiteSpace(Message) || Message.Length > 500) throw new ArgumentException("AFK reply must be 1–500 characters.");
        if (CooldownMinutes is < 1 or > 1440) throw new ArgumentException("AFK cooldown must be 1–1440 minutes.");
        var normalized = new HashSet<string>();
        foreach (var value in ExcludedFriends)
        {
            if (!ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
                throw new ArgumentException("Enter valid excluded SteamID64 values.");
            normalized.Add(id.ToString(CultureInfo.InvariantCulture));
        }
        ExcludedFriends = [.. normalized];
        QuietHours.Validate();
    }
}

public sealed record LogEntry(DateTimeOffset At, string Level, string? AccountId, string Message);
public sealed record SessionSecret(string LoginName, string RefreshToken, string? GuardData);
public sealed record LoginRequest(string Method, string? LoginName, string? Password);
public sealed record GuardRequest(string Code);
public sealed record CreateAccountRequest(string Label);
