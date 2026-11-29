using System.Collections.Concurrent;
using SteamKit2;
using SteamKit2.Internal;
using EChatRoomMemberStateChange = SteamKit2.Internal.EChatRoomMemberStateChange;

namespace SteamAutoReplyBot;

internal sealed partial class SteamSession
{
    private readonly GroupRegulars groupRegulars;
    private readonly GroupAutoJoin autoJoin;
    private readonly GroupMembershipHistory groupMembership;
    private readonly SteamGroupJoin groupTransport;
    private readonly GroupLeaveBatch groupLeaveBatch = new();
    private readonly GroupAutoLeave groupAutoLeave = new();
    private readonly GroupReplyQueue groupReplyQueue = new();
    private readonly SemaphoreSlim groupDeparture = new(1, 1);
    private readonly ConcurrentDictionary<(ulong Group, ulong Room), uint> groupMessageTimes = new();
    private volatile (ulong Group, ulong Room, uint Updated)[] groupRoomActivity = [];
    private volatile RegularGroup[] regularGroups = [];
    private readonly HashSet<ulong> pendingClans = [];
    private volatile bool clanMembershipReady;
    private DateTimeOffset nextPostingCheck;
    private DateTimeOffset? chatMembershipSession;
    private DateTimeOffset nextPendingClanSweep;

    private void RegisterGroupCallbacks()
    {
        callbacks.SubscribeServiceNotification<ChatRoomClient, CChatRoom_IncomingChatMessage_Notification>(
            notification => _ = DispatchGroupReplyAsync(notification.Body));
        callbacks.SubscribeServiceNotification<ChatRoomClient, ChatRoomClient_NotifyChatGroupUserStateChanged_Notification>(notification =>
        {
            var change = notification.Body;
            var group = change.group_summary is { } summary && summary.chat_group_id == change.chat_group_id
                ? SteamGroupIdentity.Chat(summary) : new(ChatId: change.chat_group_id);
            ObserveGroupChange(group, change.user_action);
        });
        callbacks.SubscribeServiceNotification<ChatRoomClient, CChatRoom_MemberStateChange_Notification>(notification =>
        {
            var change = notification.Body;
            if (client.SteamID is not { } self || change.chat_group_id == 0 || change.member?.accountid != self.AccountID) return;
            if (change.change == EChatRoomMemberStateChange.k_EChatRoomMemberStateChange_Invited)
            {
                var owner = self.ConvertToUInt64().ToString();
                if (GroupAutoJoin.Allows(JoinSettings(owner), JoinSource.Direct))
                    autoJoin.Submit(owner, JoinSource.Direct, new(GroupKind.ChatInvite, change.chat_group_id.ToString()));
            }
            else ObserveGroupChange(new(ChatId: change.chat_group_id), change.change);
        });
        callbacks.Subscribe<SteamFriends.FriendsListCallback>(ObserveClanMembership);
    }

    private void ObserveClanMembership(SteamFriends.FriendsListCallback callback)
    {
        if (disposed || client.SteamID is not { } self) return;
        var owner = self.ConvertToUInt64().ToString();
        var memberships = new Dictionary<ulong, bool>();
        ulong[] invites;
        lock (gate)
        {
            if (!callback.Incremental) pendingClans.Clear();
            foreach (var entry in callback.FriendList)
            {
                var clan = entry.SteamID.ConvertToUInt64();
                if (!GroupInvitation.IsClan(clan)) continue;
                var relationship = (EClanRelationship)entry.Relationship;
                memberships[clan] = relationship == EClanRelationship.Member;
                if (relationship == EClanRelationship.Invited) pendingClans.Add(clan);
                else pendingClans.Remove(clan);
            }
            invites = pendingClans.ToArray();
        }
        try
        {
            groupMembership.ObserveClans(owner, memberships, callback.Incremental);
            if (!callback.Incremental) clanMembershipReady = true;
            QueueClanInvites(owner, invites);
        }
        catch (Exception error) when (IsMembershipStorageError(error))
        {
            clanMembershipReady = false;
            events.Add("warning", id, "Could not save Steam Community group membership history.");
        }
    }

    private void ResetGroupConnection()
    {
        clanMembershipReady = false;
        lock (gate)
        {
            pendingClans.Clear();
            nextPendingClanSweep = default;
        }
        regularGroups = [];
        groupRoomActivity = [];
        groupMessageTimes.Clear();
    }

    private void CheckPendingClanInvites(DateTimeOffset now)
    {
        if (!clanMembershipReady || client.SteamID is not { } self) return;
        ulong[] invites;
        lock (gate)
        {
            if (now < nextPendingClanSweep || pendingClans.Count == 0) return;
            nextPendingClanSweep = now.AddMinutes(10);
            invites = pendingClans.ToArray();
        }
        QueueClanInvites(self.ConvertToUInt64().ToString(), invites);
    }

    private void QueueClanInvites(string owner, IEnumerable<ulong> invites)
    {
        if (!GroupAutoJoin.Allows(JoinSettings(owner), JoinSource.Direct)) return;
        foreach (var clan in invites)
            autoJoin.Submit(owner, JoinSource.Direct, new(GroupKind.ClanInvite, clan.ToString()));
    }

    private void RequestGroupSync()
    {
        lock (connection) nextGroupSync = DateTimeOffset.MinValue;
    }

    private bool IsGroupOwnerConnected(string owner) =>
        IsLoggedIn && !stop.IsCancellationRequested && client.SteamID?.ConvertToUInt64().ToString() == owner;

    private AutoJoinSettings? JoinSettings(string owner) =>
        !groupLeaveBatch.Running && IsGroupOwnerConnected(owner) && store.Account(id) is { Paused: false } account
            ? account.Replies.AutoJoinGroups : null;

    private static bool IsMembershipStorageError(Exception error) =>
        error is IOException or System.Text.Json.JsonException or UnauthorizedAccessException;

    private void ObserveGroupChange(SteamGroupIdentity group, EChatRoomMemberStateChange action)
    {
        if (stop.IsCancellationRequested || client.SteamID is not { } self || group.ChatId == 0 || action is not
            (EChatRoomMemberStateChange.k_EChatRoomMemberStateChange_Joined or EChatRoomMemberStateChange.k_EChatRoomMemberStateChange_Parted)) return;
        try { groupMembership.ObserveChatChange(self.ConvertToUInt64().ToString(), group, action); }
        catch (Exception error) when (IsMembershipStorageError(error))
        { events.Add("warning", id, "Could not save Steam chat group membership history."); }
        RequestGroupSync();
    }

    private async Task SyncGroupChatsAsync()
    {
        if (!await groupSync.WaitAsync(0)) return;
        var token = replies.Token;
        try
        {
            var config = store.Account(id);
            var state = Snapshot();
            var owner = state.SteamId;
            if (owner is null || !IsLoggedIn) return;
            var selected = config is { Paused: false } ? groupRegulars.SelectedGroups(owner, DateTimeOffset.UtcNow) : [];
            var replyEnabled = config is { Paused: false, Replies.GroupReplies.Enabled: true };
            var joinFromGroup = config is { Paused: false } && GroupAutoJoin.Allows(config.Replies.AutoJoinGroups, JoinSource.GroupChat);
            var enabled = replyEnabled || joinFromGroup || selected.Length > 0;
            var checkPosting = config is { Paused: false, Replies.GroupReplies.CheckPostingOnJoin: true } && state.ConnectedSince.HasValue;
            groupAutoLeave.Configure(checkPosting, state.ConnectedSince, DateTimeOffset.UtcNow);
            var seedMembership = state.ConnectedSince.HasValue && chatMembershipSession != state.ConnectedSince;
            if (!enabled && !groupsActive && !checkPosting && !seedMembership) return;
            var request = new CChatRoom_SetSessionActiveChatRoomGroups_Request();
            if (enabled || checkPosting || seedMembership)
            {
                GroupPostingCheck[] postingChecks = [];
                var joined = await GetRegularGroupsAsync(token, checkPosting ? groups =>
                    postingChecks = groupAutoLeave.NewJoins(groups, DateTimeOffset.UtcNow).ToArray() : null, owner);
                chatMembershipSession = state.ConnectedSince;
                if (enabled)
                    request.chat_group_ids.AddRange(joined.Where(group => replyEnabled || joinFromGroup || selected.Contains(group.Id))
                        .Select(group => ulong.Parse(group.Id, System.Globalization.CultureInfo.InvariantCulture)));
                if (postingChecks.Length > 0)
                    _ = CheckNewGroupPostingAsync(state, postingChecks, token);
            }
            if (!enabled && !groupsActive) return;
            token.ThrowIfCancellationRequested();
            var active = await groupChat.SetSessionActiveChatRoomGroups(request).ToTask().WaitAsync(TimeSpan.FromSeconds(12), token);
            if (active.Result != EResult.OK) throw new InvalidOperationException();
            groupsActive = enabled;
            if (lastGroupCount != request.chat_group_ids.Count)
            {
                lastGroupCount = request.chat_group_ids.Count;
                events.Add("info", id, $"Subscribed to {lastGroupCount} joined Steam chat group(s).");
            }
            if (replyEnabled) await RecoverGroupMessagesAsync(token);
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested) events.Add("warning", id, "Steam group sync could not be completed. HourBoostr will retry.");
        }
        finally { groupSync.Release(); }
    }
    private async Task CheckNewGroupPostingAsync(AccountView state, GroupPostingCheck[] checks, CancellationToken token)
    {
        if (groupLeaveBatch.Running || !await groupDeparture.WaitAsync(0)) return;
        try
        {
            bool CanCheck()
            {
                if (token.IsCancellationRequested || groupLeaveBatch.Running || !IsGroupOwnerConnected(state.SteamId!)) return false;
                lock (gate) if (view.ConnectedSince != state.ConnectedSince) return false;
                return store.Account(id) is { Paused: false, Replies.GroupReplies.CheckPostingOnJoin: true };
            }

            if (!CanCheck() || DateTimeOffset.UtcNow < nextPostingCheck) return;
            var owner = state.SteamId!;
            var check = checks.FirstOrDefault(item => groupMembership.ClaimPostingCheck(owner, item.Group, item.JoinedAt));
            if (check is null) return;
            nextPostingCheck = DateTimeOffset.UtcNow.AddSeconds(20);
            var result = await GroupAutoLeave.CheckAsync(check, async (room, message, cancellation) =>
            {
                var response = await groupChat.SendChatMessage(new CChatRoom_SendChatMessage_Request
                {
                    chat_group_id = check.Group, chat_id = room, message = message, echo_to_sender = false
                }).ToTask().WaitAsync(TimeSpan.FromSeconds(5), cancellation);
                return response.Result;
            }, CanCheck, token);

            if (result == GroupPostingResult.Denied && CanCheck())
            {
                var latest = await GetChatGroupPairsAsync(owner, token);
                if (CanCheck() && GroupAutoLeave.IsSameJoin(check, latest) &&
                    await LeaveSteamChatAsync(owner, check.Group, token) == EResult.OK)
                {
                    events.Add("info", id, $"Automatically left Steam chat group {check.Group} after Steam denied posting.");
                    RequestGroupSync();
                    return;
                }
            }

            if (!token.IsCancellationRequested)
                events.Add("info", id, result == GroupPostingResult.Sent
                    ? $"Steam accepted the greeting in new chat group {check.Group}. Membership kept."
                    : $"No group departure was confirmed for chat group {check.Group}.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested) events.Add("warning", id, "The new group posting check could not be completed.");
        }
        finally { groupDeparture.Release(); }
    }

    private async Task<EResult> LeaveSteamChatAsync(string owner, ulong group, CancellationToken token)
    {
        var result = await groupChat.LeaveChatRoomGroup(new CChatRoom_LeaveChatRoomGroup_Request { chat_group_id = group })
            .ToTask().WaitAsync(TimeSpan.FromSeconds(8), token);
        if (result.Result != EResult.OK) return result.Result;
        groupMembership.ObserveChatChange(owner, new(ChatId: group), EChatRoomMemberStateChange.k_EChatRoomMemberStateChange_Parted);
        groupRoomActivity = groupRoomActivity.Where(room => room.Group != group).ToArray();
        regularGroups = regularGroups.Where(joined => joined.Id != group.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return EResult.OK;
    }

    internal GroupLeaveProgress? GroupLeaveProgress => groupLeaveBatch.Current;

    private AccountView RequireGroupAccount()
    {
        var state = Snapshot();
        if (state.SteamId is null || state.ConnectedSince is null || !IsGroupOwnerConnected(state.SteamId))
            throw new ArgumentException("Sign in to this Steam account to manage its groups.");
        if (!clanMembershipReady) throw new ArgumentException("Steam group memberships are still loading. Try Refresh.");
        return state;
    }

    internal async Task<ManagedSteamGroup[]> ReadManagedGroupsAsync(CancellationToken token)
    {
        try { return await ReadManagedGroupsAsync(RequireGroupAccount(), token); }
        catch (GroupJoinException error) { throw new ArgumentException(error.Message); }
        catch (Exception error) when (error is HttpRequestException or TimeoutException)
        { throw new ArgumentException("Steam did not return the joined groups. Try Refresh."); }
    }

    private async Task<ManagedSteamGroup[]> ReadManagedGroupsAsync(AccountView state, CancellationToken token)
    {
        var pairs = await GetChatGroupPairsAsync(state.SteamId, token);
        RequireSameGroupConnection(state);
        var groups = pairs.Where(group => group.user_chat_group_state is { time_joined: > 0 } &&
            group.group_summary is { chat_group_id: > 0 })
            .Select(group => new ManagedSteamGroup("chat", group.group_summary.chat_group_id.ToString(),
                group.group_summary.chat_group_name ?? "Steam group chat")).ToList();
        var clanCount = friends.GetClanCount();
        for (var index = 0; index < clanCount; index++)
        {
            var clan = friends.GetClanByIndex(index);
            if (clan is null || !GroupInvitation.IsClan(clan.ConvertToUInt64()) || friends.GetClanRelationship(clan) != EClanRelationship.Member)
                continue;
            var name = friends.GetClanName(clan);
            groups.Add(new("community", clan.ConvertToUInt64().ToString(), string.IsNullOrWhiteSpace(name) ? "Steam Community group" : name));
        }
        return groups.DistinctBy(group => (group.Kind, group.Id))
            .OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase).ThenBy(group => group.Id, StringComparer.Ordinal).ToArray();
    }

    internal GroupLeaveProgress StartGroupLeave(GroupLeaveRequest request)
    {
        var state = RequireGroupAccount();
        return groupLeaveBatch.Start(request, (targets, record) => RunGroupLeaveAsync(state, targets, record));
    }

    private void RequireSameGroupConnection(AccountView state)
    {
        if (!IsGroupOwnerConnected(state.SteamId!) || !clanMembershipReady || Snapshot().ConnectedSince != state.ConnectedSince)
            throw new GroupJoinException("Steam reconnected during the group request. Refresh before retrying.");
    }

    private async Task RunGroupLeaveAsync(AccountView state, GroupLeaveTarget[] targets, Action<GroupLeaveResult> record)
    {
        await groupDeparture.WaitAsync(stop.Token);
        try
        {
            RequireSameGroupConnection(state);
            var joined = (await ReadManagedGroupsAsync(state, stop.Token)).ToDictionary(group => new GroupLeaveTarget(group.Kind, group.Id));
            var selected = new List<ManagedSteamGroup>();
            foreach (var target in targets)
            {
                if (joined.TryGetValue(target, out var group)) selected.Add(group);
                else record(new(target.Kind, target.Id, "", "not_joined"));
            }

            foreach (var group in selected.Where(group => group.Kind == "chat"))
            {
                RequireSameGroupConnection(state);
                var outcome = await LeaveSteamChatAsync(state.SteamId!, ulong.Parse(group.Id), stop.Token);
                if (outcome is EResult.RateLimitExceeded or EResult.LimitExceeded)
                    throw new GroupJoinException("Steam is rate limiting group requests. Refresh before trying the remaining groups.");
                record(new(group.Kind, group.Id, group.Name, outcome == EResult.OK ? "left" : "failed"));
                await Task.Delay(350, stop.Token);
            }
            foreach (var chunk in selected.Where(group => group.Kind == "community").Chunk(20))
            {
                RequireSameGroupConnection(state);
                var confirmed = await groupTransport.LeaveCommunityGroups(state.SteamId!, chunk.Select(group => ulong.Parse(group.Id)).ToArray(), stop.Token);
                groupMembership.ObserveClans(state.SteamId!, confirmed.ToDictionary(clan => clan, _ => false), incremental: true);
                foreach (var group in chunk)
                    record(new(group.Kind, group.Id, group.Name, confirmed.Contains(ulong.Parse(group.Id)) ? "left" : "unconfirmed"));
                await Task.Delay(500, stop.Token);
            }
        }
        finally
        {
            RequestGroupSync();
            groupDeparture.Release();
        }
    }

    private async Task<IReadOnlyList<CChatRoomSummaryPair>> GetChatGroupPairsAsync(string? owner, CancellationToken token)
    {
        var revision = owner is null ? 0 : groupMembership.ChatRevision;
        async Task<SteamUnifiedMessages.ServiceMethodResponse<CChatRoom_GetMyChatRoomGroups_Response>> Query()
            => await groupChat.GetMyChatRoomGroups(new CChatRoom_GetMyChatRoomGroups_Request());
        var result = await Query().WaitAsync(TimeSpan.FromSeconds(12), token);
        if (result.Result != EResult.OK) throw new HttpRequestException("Steam did not return the joined groups.");
        if (owner is not null)
        {
            if (!client.IsConnected || client.SteamID?.ConvertToUInt64().ToString() != owner)
                throw new HttpRequestException("Steam connection changed while reading joined groups.");
            groupMembership.ObserveChats(owner, result.Body.chat_room_groups, revision);
        }
        return result.Body.chat_room_groups;
    }

    private async Task<RegularGroup[]> GetRegularGroupsAsync(CancellationToken token,
        Action<IEnumerable<CChatRoomSummaryPair>>? inspect = null, string? owner = null)
    {
        var groups = await GetChatGroupPairsAsync(owner, token);
        inspect?.Invoke(groups);
        var joined = groups.Where(group => group.user_chat_group_state is { time_joined: > 0 } &&
            group.group_summary is { chat_group_id: > 0 }).ToArray();
        groupRoomActivity = joined
            .SelectMany(group => group.group_summary.chat_rooms.Select(room =>
                (group.group_summary.chat_group_id, room.chat_id, room.time_last_message))).ToArray();
        return regularGroups = joined
            .Select(group => new RegularGroup(group.group_summary.chat_group_id.ToString(), group.group_summary.chat_group_name ?? "Steam group"))
            .DistinctBy(group => group.Id).OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async Task RecoverGroupMessagesAsync(CancellationToken token)
    {
        var owner = client.SteamID;
        if (owner is null) return;
        var oldest = Math.Max((Snapshot().ConnectedSince ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds(), DateTimeOffset.UtcNow.AddSeconds(-45).ToUnixTimeSeconds());
        var rooms = groupRoomActivity.Where(room => room.Updated >= oldest &&
            room.Updated > groupMessageTimes.GetValueOrDefault((room.Group, room.Room)))
            .OrderByDescending(room => room.Updated).Take(4);
        foreach (var room in rooms)
        {
            var history = await groupChat.GetMessageHistory(new CChatRoom_GetMessageHistory_Request
            {
                chat_group_id = room.Group, chat_id = room.Room, max_count = 3
            }).ToTask().WaitAsync(TimeSpan.FromSeconds(4), token);
            if (history.Result != EResult.OK || !client.IsConnected || client.SteamID?.ConvertToUInt64() != owner.ConvertToUInt64())
                continue;
            var latest = history.Body.messages.OrderByDescending(message => message.server_timestamp)
                .ThenByDescending(message => message.ordinal).FirstOrDefault();
            if (latest is null || latest.server_timestamp < room.Updated) continue;
            var key = (room.Group, room.Room);
            var previous = groupMessageTimes.GetValueOrDefault(key);
            if (latest.server_timestamp <= previous) continue;
            NoteGroupMessageTime(key, latest.server_timestamp);
            if (latest.deleted || latest.server_message is not null || latest.sender == 0 || latest.sender == owner.AccountID ||
                string.IsNullOrWhiteSpace(latest.message)) continue;
            var sender = new SteamID(latest.sender, owner.AccountUniverse, EAccountType.Individual);
            _ = DispatchGroupReplyAsync(new CChatRoom_IncomingChatMessage_Notification
            {
                chat_group_id = room.Group, chat_id = room.Room, ordinal = latest.ordinal,
                timestamp = latest.server_timestamp, steamid_sender = sender.ConvertToUInt64(), message = latest.message
            });
        }
    }

    private void NoteGroupMessageTime((ulong Group, ulong Room) room, uint timestamp)
    {
        if (groupMessageTimes.Count < 4096 || groupMessageTimes.ContainsKey(room))
            groupMessageTimes.AddOrUpdate(room, timestamp, (_, seen) => Math.Max(seen, timestamp));
    }

    private string RegularsOwner()
    {
        var snapshot = Snapshot();
        if (!snapshot.LoggedIn || !client.IsConnected || snapshot.SteamId is null || store.Account(id) is null)
            throw new ArgumentException("Connect this Steam account to use Group Regulars.");
        return snapshot.SteamId;
    }

    private bool CanSuggestFriend(ulong steamId)
    {
        var target = new SteamID(steamId);
        return clanMembershipReady && target.IsValid && target.AccountType == EAccountType.Individual
            && !LocalAccounts.ContainsKey(steamId) && friends.GetFriendRelationship(target) == EFriendRelationship.None;
    }

    internal async Task<object> ReadRegularsAsync(CancellationToken token)
    {
        var owner = RegularsOwner();
        var groups = await GetRegularGroupsAsync(token);
        if (RegularsOwner() != owner) throw new ArgumentException("The Steam account changed. Refresh Group Regulars.");
        var joined = groups.Select(group => group.Id).ToHashSet(StringComparer.Ordinal);
        var suggestions = groupRegulars.Suggestions(owner, joined, DateTimeOffset.UtcNow)
            .Where(person => CanSuggestFriend(ulong.Parse(person.SteamId))).Take(15);
        return new { groups, groupIds = groupRegulars.SelectedGroups(owner), suggestions = suggestions.ToArray(), consentCommand = $"!addme {owner}" };
    }

    internal void ConfigureRegulars(RegularSettings request)
    {
        var owner = RegularsOwner();
        if (request.GroupIds is null || request.GroupIds.Length > 5 || request.GroupIds.Distinct().Count() != request.GroupIds.Length
            || request.GroupIds.Any(id => !regularGroups.Any(group => group.Id == id)))
            throw new ArgumentException("Choose up to five joined groups from the list.");
        groupRegulars.SaveGroups(owner, request.GroupIds);
        RequestGroupSync();
    }

    internal void ActOnRegular(RegularAction action)
    {
        var owner = RegularsOwner();
        if (action.Action is not ("add" or "dismiss") || !ulong.TryParse(action.SteamId, out var sender) || !CanSuggestFriend(sender))
            throw new ArgumentException("This person is no longer eligible for a friend request.");
        var joined = regularGroups.Select(group => group.Id).ToHashSet(StringComparer.Ordinal);
        groupRegulars.Act(owner, sender, joined, DateTimeOffset.UtcNow, action.Action == "add", () =>
        {
            if (RegularsOwner() != owner || !CanSuggestFriend(sender))
                throw new ArgumentException("The Steam connection or relationship changed.");
            friends.AddFriend(new SteamID(sender));
        });
    }

}
