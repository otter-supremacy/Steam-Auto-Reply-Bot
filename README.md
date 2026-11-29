# Steam auto reply bot by otter

A standalone, open-source Steam chat bot for Windows and Linux. Set up automatic AFK replies for Steam friends and group chats, or use your own Groq API key to generate AI replies. Run it on your computer or a Linux server.

[Download the Steam auto-reply bot](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases/latest) · [Illustrated setup guide](docs/TUTORIAL.md) · [Changelog](CHANGELOG.md)

![Steam auto-reply dashboard showing a Steam profile, an AFK message, and quiet hours](docs/screenshots/dashboard.png)

*The screenshot shows an example profile before Steam sign-in.*

## Get started

1. Download the ZIP for Windows x64, Linux x64, or Linux ARM64 from [Releases](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases).
2. Extract the full archive. On Windows, open `SteamAutoReplyBot.Desktop.exe`. On Linux, run `./SteamAutoReplyBot serve` and then `./SteamAutoReplyBot open` in another terminal.
3. Dismiss the owner popup, add a Steam profile, sign in, and save your reply settings. The app starts with replies and group automation off.
4. For AI replies, open **Groq setup → Set up Groq** and add your own API key. Preset replies work without Groq.

## Steam AFK and AI reply features

| Mode | What you can configure |
| --- | --- |
| Private AFK | One preset for Steam friends, cooldown per friend, quiet hours, and exclusions |
| Group chat | Three rotating presets per room, a room cooldown, sender mentions, and per-profile group exclusions |
| Group membership | View and bulk-leave Steam Community groups and chat groups. Optional auto-join and read-only chat auto-leave |
| Group Regulars | Watch selected chats and review friend suggestions from people who participate and opt in |
| AI replies | Independent private and group switches, custom prompts, daily request limits, and a test preview |

**Pause replies** stops new replies and group automation for the selected profile. It also cancels pending replies.

## Owner

Created and maintained by Otter. The **Owner** tab includes the creator credit, Steam profile, and changelog. [Otter’s Steam profile](https://steamcommunity.com/id/pornhub_sex5/)

## Common questions

### Can I send Steam AFK replies without an API key?

Yes. Private AFK messages and rotating group presets work without a Groq account. An API key is needed for AI-generated replies and previews.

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
