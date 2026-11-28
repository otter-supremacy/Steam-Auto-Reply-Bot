using SteamAutoReplyBot;
using Xunit;

namespace SteamAutoReplyBot.Tests;

public sealed class ReplyRulesTests
{
    private static ScheduleSettings Overnight() => new() { Enabled = true, TimeZone = "UTC", Start = "22:00", End = "03:00", Days = [DayOfWeek.Friday] };
    [Theory]
    [InlineData("2026-10-23T23:00:00Z", true)]
    [InlineData("2026-10-24T02:59:00Z", true)]
    [InlineData("2026-10-24T03:00:00Z", false)]
    [InlineData("2026-10-24T23:00:00Z", false)]
    public void OvernightSchedulesBelongToStartingDay(string now, bool expected) => Assert.Equal(expected, ScheduleRule.Allows(Overnight(), DateTimeOffset.Parse(now)));
    [Fact]
    public void ScheduleHonorsDaylightSavingTransition()
    {
        var schedule = new ScheduleSettings { Enabled = true, TimeZone = "America/New_York", Start = "01:00", End = "02:00", Days = [DayOfWeek.Sunday] };
        Assert.True(ScheduleRule.Allows(schedule, DateTimeOffset.Parse("2026-11-01T05:30:00Z")));
        Assert.True(ScheduleRule.Allows(schedule, DateTimeOffset.Parse("2026-11-01T06:30:00Z")));
        Assert.False(ScheduleRule.Allows(schedule, DateTimeOffset.Parse("2026-11-01T07:00:00Z")));
    }

    [Fact]
    public void RepliesDoNotLoopAndCooldownIsPerFriend()
    {
        var settings = new AfkSettings { Enabled = true }; var gate = new ReplyGate(); var now = DateTimeOffset.UtcNow;
        Assert.False(gate.TryReserve(1, 1, true, false, settings, now));
        Assert.False(gate.TryReserve(2, 1, true, true, settings, now));
        Assert.False(gate.TryReserve(2, 1, false, false, settings, now));
        Assert.True(gate.TryReserve(2, 1, true, false, settings, now));
        gate.Complete(2, delivered: true);
        Assert.False(gate.TryReserve(2, 1, true, false, settings, now.AddMinutes(9)));
        Assert.True(gate.TryReserve(3, 1, true, false, settings, now.AddMinutes(1)));
        Assert.True(gate.TryReserve(2, 1, true, false, settings, now.AddMinutes(10)));
    }

    [Fact]
    public void PrivateAiFollowUpsUseSecondsAndPresetRepliesUseMinutes()
    {
        var settings = new AfkSettings { Enabled = true, CooldownMinutes = 10 };
        var ai = new ReplyGate();
        var preset = new ReplyGate();
        var now = DateTimeOffset.UtcNow;
        Assert.True(ai.TryReserve(2, 1, true, false, settings, now, aiCooldownSeconds: 2));
        Assert.False(ai.TryReserve(2, 1, true, false, settings, now.AddSeconds(3), aiCooldownSeconds: 2));
        ai.Complete(2, delivered: true);
        Assert.False(ai.TryReserve(2, 1, true, false, settings, now.AddSeconds(1), aiCooldownSeconds: 2));
        Assert.True(ai.TryReserve(2, 1, true, false, settings, now.AddSeconds(3), aiCooldownSeconds: 2));
        Assert.True(preset.TryReserve(2, 1, true, false, settings, now.AddSeconds(3)));
        ai.Complete(2, delivered: true);
        preset.Complete(2, delivered: true);
        Assert.False(preset.TryReserve(2, 1, true, false, settings, now.AddSeconds(6)));
        Assert.True(ai.TryReserve(2, 1, true, false, settings, now.AddSeconds(6), aiCooldownSeconds: 2));
        ai.Complete(2, delivered: false);
        Assert.True(ai.TryReserve(2, 1, true, false, settings, now.AddSeconds(7), aiCooldownSeconds: 2));
    }
    [Fact]
    public void QuietHoursAndExcludedFriendsBlockReplies()
    {
        var settings = new AfkSettings { Enabled = true, ExcludedFriends = ["76561198000000001"], QuietHours = Overnight() };
        var gate = new ReplyGate();
        Assert.False(gate.TryReserve(2, 1, true, false, settings, DateTimeOffset.Parse("2026-10-23T23:00:00Z")));
        Assert.False(gate.TryReserve(76561198000000001, 1, true, false, settings, DateTimeOffset.Parse("2026-10-24T12:00:00Z")));
    }
}
