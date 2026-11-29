# Changelog

## 0.2.2 · 2026-11-29

- Run the posting check only for group chats the bot successfully auto-joins. Manual joins and existing memberships stay in place.

## 0.2.1 · 2026-11-29

- Replace role-based auto-leave with an opt-in check for new group chats. The bot tries `hi` and leaves only after Steam explicitly denies posting in every verified text room. A successful or uncertain send keeps the membership.
- Keep existing chats outside the posting check. After upgrading, enable **Check posting after joining a group chat** if you want to use it.

## 0.2.0 · 2026-11-29

- Added joined Steam Community groups and group chats to the dashboard, with individual and bulk departure, confirmation, and per-group results.
- Added optional auto-join for direct invitations and verified Steam group links. The optional Groq classifier can interpret follow-ups to recently shared links.
- Added optional auto-leave for read-only group chats. The check follows the account’s assigned Steam roles and requires two matching scans.
- Added persistent tracking of groups the profile leaves. Auto-join skips recorded departures, including when a fresh invitation arrives.
- Added per-profile group exclusions for both AI and preset replies, bounded AI follow-ups, and recovery of recent messages when a group notification is missed.
- Added Group Regulars for reviewing people who actively participate in watched chats and opt in to a friend request.
- Added the Otter logo, river backdrop, Windows window and tray icons, and the creator credit and Steam profile link in the startup dialog and Owner tab.

Group automation starts disabled. Existing reply settings and saved sessions carry forward.

[Release and downloads](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases/tag/v0.2.0) · [Illustrated setup guide](docs/TUTORIAL.md)

## 0.1.1 · 2026-11-28

- Expanded the README and illustrated setup guide with platform downloads, Steam sign-in, reply settings, and Groq setup.

[Release notes](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases/tag/v0.1.1)

## 0.1.0 · 2026-11-28

- Published the standalone Steam auto-reply bot for Windows x64, Linux x64, and Linux ARM64.
- Included Steam sign-in, preset private and group replies, optional Groq AI replies, a local dashboard, and the Windows tray app.

[Release notes](https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/releases/tag/v0.1.0)
