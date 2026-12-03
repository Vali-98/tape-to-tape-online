# Tape to Tape Online

_Disclaimer: This project is vibecoded has heck. Use at your own discretion_

A host-authoritative multiplayer mod for Tape to Tape, using direct LAN connections. The host runs the game; clients send input and mirror its match, campaign and UI.

## How it works

- The mod adds an Online section to the game
- You can Host a game which uses its own campaign saves
- Then, Another player can join your session using your IP
- The client player is added as a controller to the Host session.
- The game state is then transmitted by the Host and mirrored by the Client's game.
- This is in no way perfect, and there's plenty of client side bugs, but its good enough to play a full campaign!
- Unlocks and progression are only counted host side.

## Install instructions

1. Install [MelonLoader 0.7.3](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.3) and launch the game once.
2. Download the ZIP from [Releases](https://github.com/Vali-98/tape-to-tape-online/releases).
3. Close the game and extract `T2TOnline/` into its `Mods/` folder. Remove older duplicate copies.
4. Launch Tape to Tape. Host an online game, or join using the host's IP and your name. Everyone needs the same build. TCP port: `27620`.

It is recommended to use a service like Tailscale or Cloudflare Tunnel to securely connect to your host.

Report problems through **Settings > Online > Problem Report**, then attach the generated report to [an issue](https://github.com/Vali-98/tape-to-tape-online/issues).

## Dev instructions

Install the .NET SDK pinned in `global.json`, GNU Make and PowerShell. Set `T2T_GAME_DIR`, or copy `Directory.Build.local.props.example` to the ignored `Directory.Build.local.props` and set your game path. The game must have generated MelonLoader interop assemblies.

```powershell
make release                                      # Build dist/T2TOnline-0.1.0.zip
make release-github patch                         # Bump, build, commit, push branch + tag (also minor/major)
make install GAME_DIR="path/to/Tape to Tape"       # Build and install the online mod
make prepare-game GAME_DIR="path/to/Tape to Tape"  # Copy isolated games into game/Host and game/Client
dotnet test tests/T2TOnline.Core.Tests -c Release -f net6.0
```

Commit your work before `release-github`. It pushes to `origin`; upload the ZIP from `dist/` to a GitHub release manually.

The isolated copies use one separate `T2TTestIsolation.dll` for saves and input routing. It is excluded from release ZIPs. Game copies, build output and local configuration are Git-ignored. `make help` lists commands.

## Acknowledgement

Based on [Zhaeroth's original T2T Online](https://github.com/Zhaeroth/tape-to-tape-online). Thanks to Excellent Rectangle for Tape to Tape, and to MelonLoader, HarmonyX and Il2CppInterop contributors. Original license and attribution are retained in [LICENSE](LICENSE) and [third-party notices](THIRD_PARTY_NOTICES.md).

<a href="https://ko-fi.com/vali98"><img src="https://storage.ko-fi.com/cdn/kofi5.png?v=6" alt="Support me on Ko-fi" height="72"></a>
