# Steam auto reply bot by otter setup guide

[Project home](../README.md) · [Latest downloads](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases/latest) · [Changelog](../CHANGELOG.md)

The screenshots show demo profiles, group memberships, and Groq results.

## 1. Run the app

| System | ZIP ends with | Start command |
| --- | --- | --- |
| Windows x64 | `-win-x64.zip` | `SteamAutoReplyBot.Desktop.exe` |
| Linux x64 | `-linux-x64.zip` | `./SteamAutoReplyBot serve` |
| Linux ARM64 | `-linux-arm64.zip` | `./SteamAutoReplyBot serve` |

Download the ZIP and matching `.zip.sha256` file from the same release. On Windows, use `Get-FileHash` with the ZIP path and compare the result with the hash in the checksum file. On Linux, run `sha256sum -c` with the checksum filename from the download directory.

### Windows

1. Extract the entire ZIP into a folder. Keep the `worker` folder next to `SteamAutoReplyBot.Desktop.exe`.
2. Run `SteamAutoReplyBot.Desktop.exe`. The settings window uses Microsoft Edge WebView2 when available. The app opens the dashboard in your browser if WebView2 is missing.
3. Use the tray icon to reopen settings after closing the window. Select **Exit** from the tray menu to stop the bot. To open directly in the tray, run `SteamAutoReplyBot.Desktop.exe --start-in-tray`.

Select **Continue** on the startup popup to open the workspace. The popup and **Owner** tab both link to the creator’s Steam profile. [Otter’s Steam profile](https://steamcommunity.com/profiles/76561198801078511/)

![Startup popup with the otter logo, Created by Otter credit, Steam profile link, and Continue button](screenshots/startup-credit.png)

### Linux

1. Extract the ZIP for your architecture. `uname -m` reports `x86_64` on x64 and `aarch64` on ARM64. If your extraction tool drops the executable permission, run `chmod +x SteamAutoReplyBot`.
2. From the extracted folder, run `./SteamAutoReplyBot serve`. Keep it running while you want replies active.
3. In another terminal in the same folder, run `./SteamAutoReplyBot open`.
4. Press Ctrl+C in the worker terminal when you want to stop it.

For a headless Linux host, run the worker on the host. On your computer, run `ssh -N -L 3242:127.0.0.1:3242 user@host` with your SSH username and hostname. On the host, run `./SteamAutoReplyBot open --print-url`, then open the printed URL in your local browser while the tunnel is running. Keep the printed URL private. Pass the same `--port` and `--data-dir` flags to both worker commands if you change those settings.

The ZIP includes .NET. Linux still needs the OS libraries required by the runtime. [Microsoft’s Linux installation guide](https://learn.microsoft.com/dotnet/core/install/linux)

### Upgrade from an earlier release

1. Stop the current worker. On Windows, select **Exit** in the tray menu. On Linux, press Ctrl+C in the worker terminal.
2. Extract the entire new ZIP into its own folder. If you previously used `--data-dir` or `--port`, pass the same values when starting the new copy.
3. Open the workspace and check each profile. Settings and saved sessions carry forward from the same data directory. New group automation starts off.
4. Sign in again if Steam asks for a fresh session.

## 2. Connect Steam and set up replies

1. Enter a local profile name under **Steam profiles** and select **Add profile**.
2. Select **Sign in with QR**, then scan and approve the code in Steam Mobile. For password sign-in, enter your Steam account name and password, then complete Steam Guard if prompted.
3. Under **Private replies**, select **Enable**, write your AFK message, and choose a cooldown per friend. Use **Quiet hours** to suppress replies on selected days and times. Add SteamID64 values to **Excluded Steam IDs** for people who should never receive a private auto-reply.
4. To reply in joined group chat rooms, select **Enable** under **Group replies**, fill all three messages, and set the room cooldown. The bot rotates the presets per room and mentions the sender.
5. Select **Save reply settings**. Use **Pause replies** to pause the selected profile while keeping its Steam connection.

The profile selector keeps settings separate for each Steam account. **End session** forgets the selected profile’s saved Steam sign-in. **Remove profile** also removes its local reply settings. **Recent reply activity** shows delivery and connection outcomes. Automatic replies wait at least three seconds before sending, with additional time possible for cooldowns and AI generation.

![Connected demo Steam profile with its AFK preset, cooldown, exclusions, and quiet hours](screenshots/dashboard.png)

![Three group reply presets, the per-room cooldown, and checkboxes to exclude individual chats](screenshots/group-replies.png)

### Exclusions and group automation

1. Sign in and select **Groups** in the workspace. Open **Exclude groups from replies** and select the chats to exclude from both AI and preset replies.
2. Open **Group automation** to enable auto-join or **Check posting after auto-joining a group chat**.
3. For auto-join, choose the invitation sources and set the daily attempt limit. Enable the optional Groq classifier if you want the bot to interpret follow-up messages about recent Steam group links.
4. Select **Save reply settings**. Open **Recent join activity** to see whether the bot joined, skipped, or could not resolve an invitation.

Direct invitations and recognized Steam group links work without a Groq key. The optional classifier sends relevant follow-up text to Groq and can choose from recently seen links that the bot has already validated.

When the posting check is enabled, the bot tries to send `hi` after auto-joining a group chat. Manual joins are excluded. It keeps the chat if Steam accepts the greeting in any verified text room. It leaves only if Steam explicitly denies posting in every verified room. Timeouts, rate limits, incomplete room lists, and existing memberships leave the group in place. Enable the new option separately after upgrading from 0.2.0. Auto-join skips groups with an observed departure, even when a fresh invite arrives. You can still rejoin manually in Steam.

![Automatic group joining and posting-check settings, with a daily limit and recent join activity](screenshots/group-automation.png)

### Leave one group or several

1. Under **Joined groups**, select memberships individually or use **Select all** to include both group chats and Steam Community groups.
2. Select **Leave selected** and review the account, membership counts, and group names in the confirmation.
3. Confirm and wait for the results. Refresh the list or check in Steam if a departure is marked unconfirmed. A private group may require a new invite to rejoin.

![Joined group chats and Steam Community groups](screenshots/joined-groups.png)

![Confirmation dialog listing the selected chat and Community group before leaving](screenshots/bulk-leave.png)

### Review Group Regulars

1. Open **Group Regulars**, select up to five joined chats, and select **Save groups**.
2. Share the opt-in command displayed by the app if participants want to connect. An eligible person needs activity on three distinct UTC dates within 14 days in the watched chat and an opt-in in that chat.
3. Use **Add friend** and confirm to send one Steam friend request, or select **Dismiss**. Group Regulars allows one request per profile every 24 hours.

![Group Regulars showing watched groups and a demo participant with Add friend and Dismiss controls](screenshots/group-regulars.png)

## 3. Add your Groq API key

1. Open **Groq setup → Set up Groq**. Follow the link to the Groq Console and create an account or sign in. [Groq Console](https://console.groq.com/login)
2. In Groq, open **API Keys**, choose **Create API Key**, and copy the key. [Groq API Keys](https://console.groq.com/keys)
3. Paste it into **Groq API key** in the app and select **Save key**.
4. Choose a Steam profile, enter a sample message in **Preview AI reply**, and select **Generate preview**. This uses your saved instructions and Groq quota. It sends nothing to Steam.
5. Enable **Use Groq for private replies**, **Use Groq for group replies**, or both. Save reply settings again.

![In-app Groq tutorial and masked API key field](screenshots/groq-setup.png)

GPT-OSS 20B uses the main key. **Optional Qwen replies** lets you enable Qwen 3.8 27B for hostile messages with the main key or a separate one. Availability depends on your Groq project. When AI is enabled, eligible Steam messages and recent conversation context go to Groq. [Groq model catalog](https://console.groq.com/docs/models)

- **Prompts** under **AI reply settings** set the tone for GPT and Qwen. A private conversation and each sender within a group room have separate AI context. The worker keeps up to ten recent exchanges in memory and expires inactive context after 20 minutes.
- **Cooldown and daily limit** control when a profile can request AI replies and how many requests it can make per model. The **Groq setup** panel shows each model’s requests and tokens for the current UTC day. Groq also applies its own limits.
- **Preset fallback** can be used when the bot detects a provider token limit and occasionally during AI mode. The regular cooldowns and fallback limits still apply.
- **Preview AI reply** can test automatic routing or a specific model. Previews count against usage and stay in the dashboard.

![Example AI preview showing the selected model, incoming sample, and generated reply](screenshots/ai-preview.png)

## Verify your replies

1. Generate a Groq preview if you plan to use AI replies.
2. Have a Steam friend send a private message while the profile is connected and private replies are enabled. Check the reply in Steam after the send delay. Preset cooldowns, quiet hours, and exclusions also apply.
3. If you enabled group replies, try a message in a joined chat room you control. Check that the reply mentions the sender.
4. Select **Pause replies** and send a new test message. Confirm the profile stays connected and the bot stays quiet.

| Symptom | What to check |
| --- | --- |
| Dashboard asks to connect | Open it again from the Windows tray or the active worker’s `open` command. |
| No private reply | Check that the sender is a Steam friend, the profile is connected, replies are enabled and saved, and quiet hours and cooldown permit delivery. |
| No group reply | Check that the account is already in the room, all three presets are filled, and the settings are saved. |
| Auto-leave hasn’t run | Check that the posting option was enabled before the bot auto-joined the group. The bot keeps existing joins and chats with an uncertain posting result. |
| Auto-join skipped an invitation | Check the enabled invitation source, the daily limit, and recent join activity. A group this profile left is skipped. |
| AI preview fails | Check whether the main key is saved, the selected model is available to your Groq project, and the daily budget and provider limits allow another request. |
| Replies stop when the dashboard closes | Check that the tray process is still running on Windows or that the Linux worker is still running. |

## Local data and access

Steam passwords and Steam Guard codes are used during sign-in. Saved session tokens and Groq keys use current-user DPAPI on Windows and owner-only files on Linux. The dashboard listens on loopback. Keep the URL printed by `open --print-url` private because it pairs a browser with the worker.
