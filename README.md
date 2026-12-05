# Steam auto reply bot by otter

A standalone, open-source Steam chat bot for Windows and Linux. Set up automatic AFK replies for Steam friends and group chats, or use your own Groq API key to generate AI replies. Run it on your computer or a Linux server.

[Download the Steam auto-reply bot](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases/latest) · [Illustrated setup guide](docs/TUTORIAL.md) · [Changelog](CHANGELOG.md) · [Otter’s Steam profile](https://steamcommunity.com/profiles/76561198801078511/)

![Steam Auto Reply Bot workspace with a connected demo profile, its AFK message, and quiet-hour settings](docs/screenshots/dashboard.png)

*The screenshots use demo profiles, groups, and Groq results.*

## Get started

1. Download the ZIP for Windows x64, Linux x64, or Linux ARM64 from [Releases](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases).
2. Extract the full archive. On Windows, open `SteamAutoReplyBot.Desktop.exe`. On Linux, run `./SteamAutoReplyBot serve` and then `./SteamAutoReplyBot open` in another terminal.
3. Dismiss the owner popup, add a Steam profile, sign in, and save your reply settings. The app starts with replies and group automation off.
4. For AI replies, open **Groq setup → Set up Groq** and add your own API key. Preset replies work without Groq.

## Features

| Feature | What it does |
| --- | --- |
| Steam profiles | Add multiple profiles. Sign in with Steam Mobile QR or a password and Steam Guard. Resume from saved sessions when Steam accepts them. |
| Private AFK replies | Send a preset to Steam friends. Set a cooldown per friend, quiet hours with a time zone, and exclusions by SteamID64. |
| Group replies | Rotate three presets per chat room, mention the sender, and set a room cooldown. Exclude group chats from preset and AI replies. |
| Group membership | See joined group chats and Steam Community groups. Leave one or select several, review the list, and confirm. See which departures Steam confirms. |
| Auto-join | Choose direct invitations, links from Steam friends, or links in joined group chats. Set a daily limit and optionally let Groq interpret follow-ups to recent links. |
| Auto-leave | Optionally try `hi` after the bot auto-joins a group chat. Leave only when Steam explicitly denies posting in every verified text room. Auto-join skips recorded departures. |
| Group Regulars | Watch up to five joined chats. Review friend suggestions from participants who opt in, then send a request or dismiss the suggestion. |
| Groq AI replies | Enable AI separately for private and group replies. Set GPT and optional Qwen prompts and use your own Groq key. |
| AI preview and usage | Generate a dashboard preview without sending a Steam message. View each model’s requests and tokens for the current UTC day. |
| Profile controls and activity | Pause or resume replies, end a saved session, remove a local profile, and review reply activity and recent join outcomes. |
| Windows tray and Linux worker | Open the dashboard from the Windows tray or a local browser. Use SSH forwarding to reach a Linux worker on another machine. |

**Pause replies** stops new replies and group automation for the selected profile. It also cancels pending replies.

## Screenshots

| Group memberships | Bulk leave confirmation |
| --- | --- |
| [![Joined group chats and Steam Community groups with two selected memberships](docs/screenshots/joined-groups.png)](docs/screenshots/joined-groups.png) | [![Bulk leave dialog reviewing two selected Steam memberships](docs/screenshots/bulk-leave.png)](docs/screenshots/bulk-leave.png) |

| Group automation | AI preview |
| --- | --- |
| [![Group auto-join, auto-leave, invitation sources, and join activity](docs/screenshots/group-automation.png)](docs/screenshots/group-automation.png) | [![Previewing a sample Groq reply with Steam delivery disabled for previews](docs/screenshots/ai-preview.png)](docs/screenshots/ai-preview.png) |

The setup guide includes **Group Regulars**, **Groq setup**, and the startup popup. [Full walkthrough](docs/TUTORIAL.md)

## Owner

Created and maintained by **Otter**. The startup popup and **Owner** tab link to the owner’s Steam profile. The **Owner** tab also links to the changelog. [Otter’s Steam profile](https://steamcommunity.com/profiles/76561198801078511/)

![Owner tab showing Created by Otter, the otter logo, and the Steam profile and changelog links](docs/screenshots/owner-tab.png)

## Common questions

### Can I send Steam AFK replies without an API key?

Yes. Private AFK messages and rotating group presets work without a Groq account. An API key is needed for AI-generated replies and previews.

### Can I upgrade without reconnecting every Steam profile?

Keep your existing data directory and extract the full new ZIP. The update uses the settings and saved sessions from that directory. Steam may ask for a new sign-in if a token has expired or been revoked. [Upgrade steps](docs/TUTORIAL.md#upgrade-from-an-earlier-release)

### Will the bot keep replying when I close the window?

On Windows, closing the settings window leaves the app running in the system tray. On Linux, replies continue while the worker is running.

### Can I run the Steam bot on a headless Linux server?

Yes. Linux x64 and ARM64 packages include the .NET runtime. Run the worker on your server and use an SSH tunnel to open the local dashboard from your computer. [Headless Linux setup](docs/TUTORIAL.md#linux)

## Build and verify

Run these commands from the repository root with the .NET 10 SDK.

```sh
dotnet restore SteamAutoReplyBot.slnx --locked-mode
dotnet build SteamAutoReplyBot.slnx -c Release --no-restore
dotnet test SteamAutoReplyBot.slnx -c Release --no-build
dotnet run --project src/SteamAutoReplyBot -c Release --no-build -- serve
```

In another terminal, use the same `dotnet run` command with `open` in place of `serve`. Run `python scripts/package.py` with Python 3.11 or later to build the three ZIPs and checksum files in `artifacts/releases/`. Use `--runtime win-x64`, `--runtime linux-x64`, or `--runtime linux-arm64` to build a single package.

The automated suite exercises reply behavior using simulated events and mocked Groq responses. The [GitHub Actions workflow](.github/workflows/ci.yml) also runs package smoke tests. The [setup guide](docs/TUTORIAL.md#verify-your-replies) includes steps for a live test with your accounts.

## License

Licensed under GPL-3.0. [Full license](LICENSE)
