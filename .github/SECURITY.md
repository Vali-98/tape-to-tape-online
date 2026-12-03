# Security policy

## Supported versions

Only the latest release gets fixes.

## Reporting a vulnerability

Please don't open a public issue for a security problem. Report it privately through GitHub's private vulnerability
reporting: open the repository's **Security** tab and choose **Report a vulnerability**.

Include the T2T Online version, what an attacker could do, and the steps to reproduce it. Don't attach a problem report or
raw logs or reports from older builds without reviewing them for personal data. Fixes ship in a new release, with credit to the reporter if
they want it.

## Scope

T2T Online exchanges game data over direct TCP connections on LAN or Tailscale. Use it with trusted peers. In scope:

- anything another player can send that crashes, freezes or takes over a player's game;
- anything a host can make a client's game write to its profile or save files outside the protected co-op session;
- anything that writes to or damages a player's save files;
- anything that makes the mod write personal names, IP addresses, folder paths or local times to a log or problem report;
- anything that sends data outside the session (the mod uploads nothing).

Out of the mod's control, and for their own developers: Tape to Tape itself; MelonLoader, including its calls to
`api.melonloader.com` and GitHub and its loading of every DLL in `Mods`, `Plugins` and `UserLibs`; and the game's platform services.
Release zips have accompanying SHA-256 digests; T2T Online's files are not
code-signed.
