# Steam auto reply bot by otter

A Windows and Linux app for replying to Steam chats while you’re away. It carries over the private AFK replies, group presets, and Groq reply modes from HourBoostr Remastered by Otter.

[Download v0.1.0](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases/tag/v0.1.0) · [Illustrated setup guide](docs/TUTORIAL.md)

![Steam profile and private AFK settings in the local dashboard](docs/screenshots/dashboard.png)

*The screenshot shows an example profile before Steam sign-in.*

## Get started

1. Download the ZIP for Windows x64, Linux x64, or Linux ARM64 from [Releases](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases).
2. Extract the full archive. On Windows, open `SteamAutoReplyBot.Desktop.exe`. On Linux, run `./SteamAutoReplyBot serve` and then `./SteamAutoReplyBot open` in another terminal.
3. Add a Steam profile, sign in, and save your reply settings. The app starts with replies off.
4. For AI replies, open **Groq setup → Set up Groq** and add your own API key. Preset replies work without Groq.

| Mode | What you can configure |
| --- | --- |
| Private AFK | One preset for Steam friends, cooldown per friend, quiet hours, and exclusions |
| Group chat | Three rotating presets per joined chat room, a room cooldown, and sender mentions |
| AI replies | Independent private and group switches, custom prompts, daily request limits, and a test preview |

On Windows, closing the settings window leaves the bot running in the tray. On Linux, keep the worker running. **Pause replies** stops new replies and cancels pending replies for the selected profile.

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

## License and credits

GPL-3.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE). The reply code is adapted from [HourBoostr Remastered by Otter](https://github.com/otter-supremacy/HourBoostr-Remastered), which continues [HourBoostr by Ezzpify](https://github.com/Ezzpify/HourBoostr).
