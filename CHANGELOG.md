# Changelog

## 0.2.0

- Added joined Steam Community groups and group chats to the dashboard, with individual and bulk departure, confirmation, and per-group results.
- Added optional auto-join for direct invitations and verified Steam group links. The optional Groq classifier can interpret follow-ups to recently shared links.
- Added optional auto-leave for read-only group chats. The check follows the account’s assigned Steam roles and requires two matching scans.
- Added persistent tracking of groups the profile leaves. Auto-join skips recorded departures, including when a fresh invitation arrives.
- Added per-profile group exclusions for both AI and preset replies, bounded AI follow-ups, and recovery of recent messages when a group notification is missed.
- Added Group Regulars for reviewing people who actively participate in watched chats and opt in to a friend request.
- Added the Otter logo, river backdrop, Windows window and tray icons, and the creator credit and Steam profile link in the startup dialog and Owner tab.

Group automation starts disabled. Existing reply settings and saved sessions carry forward.
