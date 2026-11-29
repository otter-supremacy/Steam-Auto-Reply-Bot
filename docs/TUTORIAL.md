# Steam auto reply bot by otter setup guide

[Project home](../README.md) · [Latest downloads](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases/latest)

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
3. Use the tray icon to reopen settings after closing the window. Select **Exit** from the tray menu to stop the bot.

### Linux

1. Extract the ZIP for your architecture. `uname -m` reports `x86_64` on x64 and `aarch64` on ARM64. If your extraction tool drops the executable permission, run `chmod +x SteamAutoReplyBot`.
2. From the extracted folder, run `./SteamAutoReplyBot serve`. Keep it running while you want replies active.
3. In another terminal in the same folder, run `./SteamAutoReplyBot open`.
4. Press Ctrl+C in the worker terminal when you want to stop it.

For a headless Linux host, run the worker on the host. On your computer, run `ssh -N -L 3242:127.0.0.1:3242 user@host` with your SSH username and hostname. On the host, run `./SteamAutoReplyBot open --print-url`, then open the printed URL in your local browser while the tunnel is running. Keep the printed URL private. Pass the same `--port` and `--data-dir` flags to both worker commands if you change those settings.

The ZIP includes .NET. Linux still needs the OS libraries required by the runtime. [Microsoft’s Linux installation guide](https://learn.microsoft.com/dotnet/core/install/linux)

## 2. Connect Steam and set up replies

1. Enter a local profile name under **Steam profiles** and select **Add profile**.
2. Select **Sign in with QR**, then scan and approve the code in Steam Mobile. For password sign-in, enter your Steam account name and password, then complete Steam Guard if prompted.
3. Under **Private replies**, select **Enable**, write your AFK message, and choose a cooldown per friend. Use **Quiet hours** to suppress replies on selected days and times. Add SteamID64 values to **Excluded Steam IDs** for people who should never receive a private auto-reply.
4. To reply in joined group chat rooms, select **Enable** under **Group replies**, fill all three messages, and set the room cooldown. The bot rotates the presets per room and mentions the sender.
5. Select **Save reply settings**. Use **Pause replies** to pause the selected profile while keeping its Steam connection.

![Private AFK reply settings and Steam sign-in controls](screenshots/dashboard.png)

![Three group presets and the AI reply settings](screenshots/group-replies.png)

### Manage Steam groups

1. Sign in and select **Groups** in the workspace. Open **Exclude groups from replies** to choose chat groups that should receive no replies. Select **Save reply settings**.
2. Under **Joined groups**, select individual Steam Community groups or group chats. **Select all** includes both types. Select **Leave selected**, review the memberships, and confirm.
3. Open **Group automation** to enable auto-join, auto-leave, or both. Choose invitation sources and save with **Save reply settings**.
4. Open **Group Regulars** to watch up to five joined chats. The app suggests eligible participants who ask to connect. Select **Add friend** and confirm to send a request.

Automatic departures require agreement across two Steam permission checks. The bot saves confirmed departures for the selected profile and skips those groups during auto-join. You can still rejoin manually in Steam. Leaving a private group can require a new invitation. The optional Groq invite classifier sends the relevant follow-up text to Groq. Direct invites and explicit Steam links work without it.

The **Owner** tab links to Otter’s Steam profile and the changelog. The startup popup also contains the Steam link. [Changelog](../CHANGELOG.md)

## 3. Add your Groq API key

1. Open **Groq setup → Set up Groq**. Follow the link to the Groq Console and create an account or sign in. [Groq Console](https://console.groq.com/login)
2. In Groq, open **API Keys**, choose **Create API Key**, and copy the key. [Groq API Keys](https://console.groq.com/keys)
3. Paste it into **Groq API key** in the app and select **Save key**.
4. Choose a Steam profile, enter a sample message in **Preview AI reply**, and select **Generate preview**. This uses your saved instructions and Groq quota. It sends nothing to Steam.
5. Enable **Use Groq for private replies**, **Use Groq for group replies**, or both. Save reply settings again.

![In-app Groq tutorial and masked API key field](screenshots/groq-setup.png)

GPT-OSS 20B uses the main key. **Optional Qwen replies** lets you enable Qwen 3.8 27B for hostile messages with the main key or a separate one. Availability depends on your Groq project. When AI is enabled, eligible Steam messages and recent conversation context go to Groq. [Groq model catalog](https://console.groq.com/docs/models)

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
| AI preview fails | Check whether the main key is saved, the selected model is available to your Groq project, and the daily budget and provider limits allow another request. |
| Replies stop when the dashboard closes | Check that the tray process is still running on Windows or that the Linux worker is still running. |

Steam passwords and Steam Guard codes are used during sign-in. Saved session tokens and Groq keys use current-user DPAPI on Windows and owner-only files on Linux. The dashboard listens on loopback. The screenshots show a local example profile with sample settings and no credentials.
