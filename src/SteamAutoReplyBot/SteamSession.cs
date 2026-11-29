using System.Collections.Concurrent;
using System.Security.Cryptography;
using QRCoder;
using SteamKit2;
using SteamKit2.Authentication;
using SteamKit2.Internal;
using SteamKit2.WebUI.Internal;

namespace SteamAutoReplyBot;

internal sealed partial class SteamSession : IAsyncDisposable
{
    private static readonly ConcurrentDictionary<ulong, string> LocalAccounts = new();
    private static readonly AutomaticReplyTracker AutomaticReplies = new();
    private readonly DataStore store;
    private readonly SecretVault vault;
    private readonly EventLog events;
    private readonly string id;
    private readonly SteamClient client;
    private readonly SteamUser user;
    private readonly SteamFriends friends;
    private readonly FriendMessages messages;
    private readonly ChatRoom groupChat;
    private readonly CallbackManager callbacks;
    private readonly DashboardAuthenticator authenticator;
    private readonly CancellationTokenSource stop = new();
    private readonly ReplyLifetime replies = new();
    private readonly object gate = new();
    private readonly object connection = new();
    private readonly AccountView view = new();
    private readonly GroupReplyGate groupReplyGate = new();
    private readonly GroupPresetGuard groupPresetGuard;
    private readonly ReplyGate aiReplyGate = new();
    private readonly PrivateReplyQueue aiReplyQueue = new();
    private readonly ReplyGate presetReplyGate = new();
    private readonly SemaphoreSlim groupSync = new(1, 1);
    private Task? callbackPump;
    private string? password;
    private string? loginName;
    private string method;
    private int signingIn;
    private volatile bool needsAuth;
    private volatile bool disposed;
    private bool groupsActive;
    private int lastGroupCount = -1;
    private ulong? localSteamId;
    private int retryFailures;
    private DateTimeOffset retryNotBefore;
    private DateTimeOffset onlineSince;
    private DateTimeOffset reconnectAt = DateTimeOffset.MaxValue;
    private DateTimeOffset nextGroupSync = DateTimeOffset.MinValue;
    private long lastPumpTicks = DateTimeOffset.UtcNow.UtcTicks;

    internal SteamSession(string id, DataStore store, SecretVault vault, EventLog events, LoginRequest? login)
    {
        this.id = id;
        this.store = store;
        this.vault = vault;
        this.events = events;
        method = login?.Method ?? "saved";
        loginName = login?.LoginName?.Trim();
        password = login?.Password;
        view.HasSavedSession = vault.Get(id) is not null;
        groupPresetGuard = new(store, id);
        authenticator = new(Change, stop.Token);
        client = new SteamClient(SteamConfiguration.Create(builder => builder
            .WithProtocolTypes(ProtocolTypes.WebSocket | ProtocolTypes.Tcp).WithConnectionTimeout(TimeSpan.FromSeconds(15))));
        callbacks = new(client);
        user = client.GetHandler<SteamUser>()!;
        friends = client.GetHandler<SteamFriends>()!;
        var unified = client.GetHandler<SteamUnifiedMessages>()!;
        messages = unified.CreateService<FriendMessages>();
        groupChat = unified.CreateService<ChatRoom>();
        groupRegulars = new(store, id);
        groupMembership = new(store, id);
        groupTransport = new SteamGroupJoin(client, friends, groupChat, () => vault.Get(id)?.RefreshToken,
            IsGroupOwnerConnected, owner => JoinSettings(owner) is { Enabled: true }, RequestGroupSync,
            groupMembership, () => clanMembershipReady,
            () => store.Account(id) is { Paused: false, Replies.GroupReplies.CheckPostingOnJoin: true });
        autoJoin = new(store, id, JoinSettings, groupTransport.Resolve,
            (message, count, token) => AiReplyService.For(store).InterpretGroupInviteAsync(id, message, count, token),
            stop.Token, groupMembership);
        callbacks.Subscribe<SteamClient.ConnectedCallback>(callback => _ = ConnectedAsync());
        callbacks.Subscribe<SteamClient.DisconnectedCallback>(Disconnected);
        callbacks.Subscribe<SteamUser.LoggedOnCallback>(LoggedOn);
        callbacks.Subscribe<SteamUser.LoggedOffCallback>(LoggedOff);
        callbacks.Subscribe<SteamUser.AccountInfoCallback>(_ =>
        {
            if (!IsLoggedIn) return;
            friends.SetPersonaState(EPersonaState.Online);
            lock (gate) view.PersonaName = friends.GetPersonaName();
        });
        RegisterGroupCallbacks();
        callbacks.SubscribeServiceNotification<FriendMessagesClient, CFriendMessages_IncomingMessage_Notification>(
            notification => _ = ReplyAsync(notification.Body.steamid_friend, notification.Body.chat_entry_type,
                notification.Body.local_echo, notification.Body.message, notification.Body.message_no_bbcode, unified: true));
        callbacks.Subscribe<SteamFriends.FriendMsgCallback>(message => _ = ReplyAsync(
            message.Sender.ConvertToUInt64(), (int)message.EntryType, false, message.Message ?? ""));
    }

    internal DateTimeOffset LastPumpUtc => new(Interlocked.Read(ref lastPumpTicks), TimeSpan.Zero);
    private bool IsLoggedIn { get { lock (gate) return view.LoggedIn && !disposed && client.IsConnected; } }

    internal void Start()
    {
        callbackPump = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { callbacks.RunWaitCallbacks(TimeSpan.FromMilliseconds(100)); }
                catch (Exception error) { events.Add("warning", id, "Steam callback failed: " + error.GetType().Name); }
                Interlocked.Exchange(ref lastPumpTicks, DateTimeOffset.UtcNow.UtcTicks);
            }
        });
        Connect();
    }

    internal AccountView Snapshot()
    {
        AccountView snapshot;
        lock (gate) snapshot = JsonDefaults.Clone(view);
        snapshot.GroupJoinActivity = autoJoin.History(snapshot.SteamId);
        return snapshot;
    }

    internal bool SubmitGuard(string code) => authenticator.Submit(code);

    internal void SettingsChanged()
    {
        replies.Reset();
        RequestGroupSync();
        lock (gate) nextPendingClanSweep = default;
    }

    internal void Tick(DateTimeOffset now)
    {
        if (disposed) return;
        bool reconnect, sync;
        lock (connection)
        {
            reconnect = !client.IsConnected && !needsAuth && now >= reconnectAt;
            sync = now >= nextGroupSync && IsLoggedIn;
            if (sync) nextGroupSync = now.AddSeconds(30);
        }
        if (reconnect) Connect();
        if (sync) _ = SyncGroupChatsAsync();
        CheckPendingClanInvites(now);
    }

    private void Change(string state, string message)
    {
        lock (gate)
        {
            if (disposed) return;
            view.State = state;
            view.Detail = message;
            if (state != "waiting_qr") view.QrPng = null;
        }
    }

    private void Connect()
    {
        lock (connection)
        {
            if (disposed || needsAuth) return;
            if (DateTimeOffset.UtcNow < retryNotBefore) { reconnectAt = retryNotBefore; return; }
            reconnectAt = DateTimeOffset.MaxValue;
        }
        Change("connecting", "Connecting to Steam…");
        client.Connect();
    }

    private async Task ConnectedAsync()
    {
        if (stop.IsCancellationRequested || Interlocked.Exchange(ref signingIn, 1) != 0) return;
        try
        {
            var secret = method == "saved" ? vault.Get(id) : null;
            if (secret is null)
            {
                if (method == "saved") { AuthenticationRequired("The saved session is unavailable. Sign in again."); return; }
                var details = new AuthSessionDetails
                {
                    IsPersistentSession = true, Authenticator = authenticator,
                    DeviceFriendlyName = "Steam auto reply bot by otter"
                };
                AuthPollResult result;
                if (method == "qr")
                {
                    var session = await client.Authentication.BeginAuthSessionViaQRAsync(details);
                    void RefreshQr()
                    {
                        using var generator = new QRCodeGenerator();
                        using var data = generator.CreateQrCode(session.ChallengeURL, QRCodeGenerator.ECCLevel.M);
                        using var qr = new PngByteQRCode(data);
                        lock (gate)
                        {
                            if (disposed || needsAuth) return;
                            view.QrPng = qr.GetGraphic(5);
                            Change("waiting_qr", "Scan this code in Steam Mobile and approve the sign-in.");
                        }
                    }
                    session.ChallengeURLChanged = RefreshQr;
                    try
                    {
                        RefreshQr();
                        result = await session.PollingWaitForResultAsync(stop.Token);
                    }
                    finally { session.ChallengeURLChanged = null; }
                }
                else
                {
                    Change("authenticating", "Submitting sign-in to Steam…");
                    details.Username = loginName;
                    details.Password = password;
                    var saved = vault.Get(id);
                    if (string.Equals(saved?.LoginName, loginName, StringComparison.OrdinalIgnoreCase)) details.GuardData = saved?.GuardData;
                    var session = await client.Authentication.BeginAuthSessionViaCredentialsAsync(details);
                    password = null;
                    details.Password = null;
                    result = await session.PollingWaitForResultAsync(stop.Token);
                }
                lock (gate)
                {
                    if (disposed || needsAuth) return;
                    secret = new(result.AccountName, result.RefreshToken, result.NewGuardData);
                    vault.Save(id, secret);
                    method = "saved";
                }
            }
            lock (gate)
            {
                if (disposed || needsAuth) return;
                view.HasSavedSession = true;
                Change("authenticating", "Opening the Steam session…");
                user.LogOn(new SteamUser.LogOnDetails
                {
                    Username = secret.LoginName, AccessToken = secret.RefreshToken,
                    ShouldRememberPassword = true, ChatMode = SteamUser.ChatMode.NewSteamChat,
                    LoginID = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue)
                });
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (AuthenticationException error)
        {
            AuthenticationRequired(error.Result switch
            {
                EResult.InvalidPassword => "Steam rejected the credentials. Check the account login name and password.",
                EResult.RateLimitExceeded => "Steam is limiting sign-in attempts. Wait before trying again.",
                _ => "Steam authentication returned " + error.Result + ". Start a new sign-in."
            });
        }
        catch (TimeoutException) { AuthenticationRequired("Sign-in timed out. Start a new sign-in."); }
        catch (Exception error) { AuthenticationRequired("Sign-in stopped: " + error.GetType().Name + ". Try again."); }
        finally { password = null; Volatile.Write(ref signingIn, 0); }
    }

    private void AuthenticationRequired(string message)
    {
        if (disposed) return;
        needsAuth = true;
        replies.Reset();
        lock (gate)
        {
            view.LoggedIn = false;
            view.HasSavedSession = vault.Get(id) is not null;
            Change("auth_required", message);
        }
        events.Add("warning", id, message);
        client.Disconnect();
    }

    private void LoggedOn(SteamUser.LoggedOnCallback callback)
    {
        if (disposed || needsAuth) return;
        if (callback.Result != EResult.OK)
        {
            if (callback.Result is EResult.InvalidPassword or EResult.AccessDenied or EResult.Expired)
            {
                vault.Forget(id);
                AuthenticationRequired("Steam no longer accepts the saved session. Sign in again.");
            }
            else HandleSessionError(callback.Result);
            return;
        }
        lock (gate)
        {
            if (disposed || client.SteamID is not { } steamId) return;
            var identity = steamId.ConvertToUInt64();
            if (LocalAccounts.GetOrAdd(identity, id) != id)
            {
                vault.Forget(id);
                AuthenticationRequired("This Steam account is already connected under another profile.");
                return;
            }
            localSteamId = identity;
            view.LoggedIn = true;
            view.SteamId = identity.ToString();
            view.PersonaName = friends.GetPersonaName();
            onlineSince = DateTimeOffset.UtcNow;
            view.ConnectedSince = onlineSince;
            Change("online", "Connected to Steam chat.");
        }
        lock (connection) nextGroupSync = DateTimeOffset.MinValue;
        events.Add("info", id, "Steam sign-in succeeded.");
    }

    private void LoggedOff(SteamUser.LoggedOffCallback callback)
    {
        if (disposed) return;
        if (callback.Result is EResult.InvalidPassword or EResult.AccessDenied or EResult.Expired)
        {
            vault.Forget(id);
            AuthenticationRequired("Steam no longer accepts the saved session. Sign in again.");
        }
        else HandleSessionError(callback.Result);
    }

    private void HandleSessionError(EResult result)
    {
        lock (connection)
        {
            if (result == EResult.RateLimitExceeded) retryNotBefore = DateTimeOffset.UtcNow.AddMinutes(5);
        }
        lock (gate) view.LoggedIn = false;
        replies.Reset();
        events.Add("warning", id, "Steam session returned " + result + ".");
        client.Disconnect();
    }

    private void Disconnected(SteamClient.DisconnectedCallback callback)
    {
        ResetGroupConnection();
        replies.Reset();
        lock (gate)
        {
            view.LoggedIn = false;
            view.ConnectedSince = null;
            view.QrPng = null;
        }
        if (disposed || needsAuth) return;
        if (vault.Get(id) is null)
        {
            AuthenticationRequired("Connection interrupted. Start a new sign-in.");
            return;
        }
        int delay;
        lock (connection)
        {
            var now = DateTimeOffset.UtcNow;
            if (onlineSince != default && now - onlineSince >= TimeSpan.FromMinutes(10)) retryFailures = 0;
            onlineSince = default;
            reconnectAt = now.AddSeconds(ReconnectPolicy.DelaySeconds(++retryFailures) + Random.Shared.Next(0, 5));
            if (reconnectAt < retryNotBefore) reconnectAt = retryNotBefore;
            delay = (int)Math.Ceiling((reconnectAt - now).TotalSeconds);
        }
        Change("reconnecting", $"Steam disconnected. Retrying in {delay} seconds.");
        events.Add("warning", id, $"Steam disconnected. Retrying in {delay} seconds.");
    }

    private Task DispatchGroupReplyAsync(CChatRoom_IncomingChatMessage_Notification incoming)
    {
        NoteGroupMessageTime((incoming.chat_group_id, incoming.chat_id), incoming.timestamp);
        var token = replies.Token;
        if (incoming.server_message is null && !IsAutomatedGroupSender(incoming.steamid_sender) &&
            store.Account(id) is { Paused: false, Replies.AiReplies.Groups: true } profile &&
            profile.Replies.GroupReplies.AllowsGroup(incoming.chat_group_id))
            return groupReplyQueue.OfferAsync(incoming, item => ReplyToGroupAsync(item, token));
        return ReplyToGroupAsync(incoming, token);
    }

    private async Task ReplyToGroupAsync(CChatRoom_IncomingChatMessage_Notification incoming, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested || !IsLoggedIn || client.SteamID is not { } self
                || incoming.server_message is not null || string.IsNullOrWhiteSpace(incoming.message)
                || incoming.steamid_sender == self.ConvertToUInt64() || IsAutomatedGroupSender(incoming.steamid_sender)
                || store.Account(id) is not { Paused: false } profile) return;
            var config = profile.Replies;
            var now = DateTimeOffset.UtcNow;
            if (incoming.timestamp == 0 || Math.Abs(now.ToUnixTimeSeconds() - incoming.timestamp) > 60) return;
            var owner = self.ConvertToUInt64().ToString();
            if (autoJoin.Observe(owner, JoinSource.GroupChat, $"{incoming.chat_group_id}:{incoming.chat_id}",
                incoming.message, JoinSettings(owner))) return;
            if (CanSuggestFriend(incoming.steamid_sender))
            {
                var group = incoming.chat_group_id.ToString();
                try
                {
                    if (regularGroups.Any(joined => joined.Id == group) &&
                        groupRegulars.Observe(owner, incoming.steamid_sender,
                            friends.GetFriendPersonaName(new SteamID(incoming.steamid_sender)) ?? "", group, incoming.message,
                            DateTimeOffset.FromUnixTimeSeconds(incoming.timestamp), now)) return;
                }
                catch (Exception error) when (IsMembershipStorageError(error)) { }
            }
            if (!config.GroupReplies.AllowsGroup(incoming.chat_group_id)) return;
            var room = $"{incoming.chat_group_id}:{incoming.chat_id}";
            var useAi = config.AiReplies.Groups;
            if (useAi)
            {
                var remaining = groupReplyGate.Remaining(config.GroupReplies, incoming.chat_group_id, incoming.chat_id, now);
                if (remaining >= TimeSpan.FromMinutes(1)) return;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token);
                if (!IsLoggedIn || store.Account(id) is not { Paused: false, Replies.AiReplies.Groups: true } updated) return;
                config = updated.Replies;
                now = DateTimeOffset.UtcNow;
            }
            var reply = groupReplyGate.Reserve(config.GroupReplies, incoming.chat_group_id, incoming.chat_id, incoming.steamid_sender,
                self.ConvertToUInt64(), incoming.timestamp, incoming.ordinal, now, useAi);
            if (reply is null) return;
            var source = useAi ? "AI" : "preset";
            if (useAi)
            {
                reply = await AiReplyService.For(store).GenerateAsync(id, config.AiReplies, "group:" + room, incoming.message, token,
                    groupSender: incoming.steamid_sender, waitForCapacity: true, preset: reason =>
                    {
                        if (!groupPresetGuard.Claim(room, DateTimeOffset.UtcNow)) return null;
                        source = $"preset, {reason}";
                        return groupReplyGate.NextPreset(config.GroupReplies, incoming.chat_group_id, incoming.chat_id);
                    });
                if (string.IsNullOrWhiteSpace(reply)) return;
            }
            await AutomaticReplyDelay.SendAsync(
                () => IsLoggedIn && !groupLeaveBatch.Running && store.Account(id) is { Paused: false } current
                    && current.Replies.GroupReplies.AllowsGroup(incoming.chat_group_id) && current.Replies.AiReplies.Groups == useAi,
                async () =>
                {
                    var sender = new SteamID(incoming.steamid_sender);
                    var addressed = MentionGroupSender(sender.AccountID, friends.GetFriendPersonaName(sender), reply);
                    async Task<EResult> SendAsync() => (await groupChat.SendChatMessage(new CChatRoom_SendChatMessage_Request
                    {
                        chat_group_id = incoming.chat_group_id, chat_id = incoming.chat_id,
                        message = addressed, echo_to_sender = false
                    })).Result;
                    var outcome = await SendAsync().WaitAsync(TimeSpan.FromSeconds(15), token);
                    if (outcome == EResult.OK && source == "AI") groupPresetGuard.ConfirmAi(room, now);
                    events.Add(outcome == EResult.OK ? "info" : "warning", id, outcome == EResult.OK
                        ? $"Sent an automatic group reply ({source})." : $"Steam returned {outcome} for a group reply.");
                }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) events.Add("warning", id, "The group reply could not be delivered."); }
    }

    internal static string MentionGroupSender(uint accountId, string? personaName, string reply)
    {
        var label = new string((personaName ?? "").Where(c => !char.IsControl(c) && c is not ('[' or ']' or '\\')).ToArray()).Trim();
        if (label.Length == 0 || label == "unknown") label = "member";
        return FormattableString.Invariant($"[mention={accountId}]@{label}[/mention] {reply}");
    }

    private bool IsAutomatedGroupSender(ulong sender) => LocalAccounts.TryGetValue(sender, out var account)
        && store.Account(account) is { Paused: false, Replies.GroupReplies.Enabled: true };

    private Task ReplyAsync(ulong sender, int entryType, bool localEcho, string? text, string? plain = null, bool unified = false)
    {
        var token = replies.Token;
        if (entryType != (int)EChatEntryType.ChatMsg || localEcho || token.IsCancellationRequested
            || client.SteamID is not { } steamId) return Task.CompletedTask;
        var self = steamId.ConvertToUInt64();
        var content = string.IsNullOrWhiteSpace(plain) ? text : plain;
        if (sender == self || string.IsNullOrWhiteSpace(content))
            return Task.CompletedTask;
        var now = DateTimeOffset.UtcNow;
        if (AutomaticReplies.Matches(sender, self, content, now)
            || (text is not null && text != content && AutomaticReplies.Matches(sender, self, text, now)))
            return Task.CompletedTask;
        if (friends.GetFriendRelationship(new SteamID(sender)) == EFriendRelationship.Friend &&
            autoJoin.Observe(self.ToString(), JoinSource.PrivateChat, sender.ToString(),
                string.IsNullOrWhiteSpace(text) ? content : text, JoinSettings(self.ToString()))) return Task.CompletedTask;
        if (EligiblePrivate(sender, self) is not { } config) return Task.CompletedTask;
        return config.AiReplies.PrivateMessages
            ? aiReplyQueue.OfferAsync(sender, content, unified, (batch, cancellation) => SendPrivateReplyAsync(sender, self, batch, true, cancellation), token)
            : SendPrivateReplyAsync(sender, self, content, false, token);
    }

    private ReplySettings? EligiblePrivate(ulong sender, ulong self)
    {
        var current = store.Account(id);
        return IsLoggedIn && client.SteamID?.ConvertToUInt64() == self
            && current is { Paused: false, Replies.Afk.Enabled: true }
            && friends.GetFriendRelationship(new SteamID(sender)) == EFriendRelationship.Friend
            && !current.Replies.Afk.ExcludedFriends.Contains(sender.ToString())
            && !(current.Replies.Afk.QuietHours.Enabled && ScheduleRule.Allows(current.Replies.Afk.QuietHours, DateTimeOffset.UtcNow))
            ? current.Replies : null;
    }

    private async Task SendPrivateReplyAsync(ulong sender, ulong self, string text, bool useAi, CancellationToken token)
    {
        var replyGate = useAi ? aiReplyGate : presetReplyGate;
        var reserved = false;
        var delivered = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (EligiblePrivate(sender, self) is not { } config || config.AiReplies.PrivateMessages != useAi) return;
            if (useAi)
            {
                var remaining = replyGate.Remaining(sender, TimeSpan.FromSeconds(config.AiReplies.CooldownSeconds), DateTimeOffset.UtcNow);
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token);
                if (EligiblePrivate(sender, self) is not { AiReplies.PrivateMessages: true } current) return;
                config = current;
            }
            reserved = replyGate.TryReserve(sender, self, true, false, config.Afk, DateTimeOffset.UtcNow,
                useAi ? config.AiReplies.CooldownSeconds : null);
            if (!reserved) return;
            var source = useAi ? "AI" : "preset";
            var reply = useAi ? await AiReplyService.For(store).GenerateAsync(id, config.AiReplies, "friend:" + sender, text, token,
                waitForCapacity: true, preset: reason => { source = $"preset, {reason}"; return config.Afk.Message; }) : config.Afk.Message;
            if (string.IsNullOrWhiteSpace(reply)) return;
            await AutomaticReplyDelay.SendAsync(() => EligiblePrivate(sender, self)?.AiReplies.PrivateMessages == useAi,
                async () =>
                {
                    AutomaticReplies.Record(self, sender, reply, DateTimeOffset.UtcNow);
                    async Task<EResult> SendAsync() => (await messages.SendMessage(new CFriendMessages_SendMessage_Request
                    {
                        steamid = sender, chat_entry_type = (int)EChatEntryType.ChatMsg, message = reply,
                        contains_bbcode = false, echo_to_sender = false
                    })).Result;
                    var outcome = await SendAsync().WaitAsync(TimeSpan.FromSeconds(15), token);
                    delivered = outcome == EResult.OK;
                    events.Add(delivered ? "info" : "warning", id, delivered
                        ? $"Sent an automatic private reply ({source})." : $"Steam returned {outcome} for a private reply.");
                }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) events.Add("warning", id, "The private reply could not be delivered."); }
        finally { if (reserved) replyGate.Complete(sender, delivered); }
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            password = null;
            if (localSteamId is ulong identity) LocalAccounts.TryRemove(new KeyValuePair<ulong, string>(identity, id));
        }
        replies.Dispose();
        stop.Cancel();
        client.Disconnect();
        await autoJoin.StopAsync();
        if (callbackPump is not null)
        {
            try { await callbackPump.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { events.Add("warning", id, "The Steam callback loop did not stop in time."); }
        }
    }
}
