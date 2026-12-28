<div align="center">

# MintServer

**A single-process, modular .NET 10 / C# game server for *Neverness to Everness* (NTE / 异环).**

<p align="center">
  <a href="https://dotnet.microsoft.com/download/dotnet/10.0"><img src="https://img.shields.io/badge/.NET-10-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10" /></a>
  <a href="https://learn.microsoft.com/dotnet/csharp/"><img src="https://img.shields.io/badge/C%23-14-239120?style=for-the-badge&logo=csharp" alt="C# 14" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-blue?style=for-the-badge" alt="License: GPL-3.0" /></a>
  <img src="https://img.shields.io/badge/Client-1.6.5-orange?style=for-the-badge" alt="Client 1.6.5" />
  <a href="https://github.com/JasmineLeaves/NTE-Resources"><img src="https://img.shields.io/badge/Resources-NTE--Resources-2ea44f?style=for-the-badge&logo=github" alt="NTE-Resources" /></a>
</p>

⭐ If you like this project, please consider giving it a Star. It motivates me to keep building and improving it!

</div>

## 💡 Features

### Core / Working

- [x] **Authentication & Networking** — HTTP directory/static server (`10001`), TCP GameSDK (`30031`), and Unreal UDP game server (`30150`)
- [x] **Local Account Modes & Persistence** — Sandbox mode, native SSO account/password login (`--native-login`, auto-register in SQLite), local phone login (`--phone-login`), and SQLite persistence (`PlayerData/MintServer.sqlite3`)
- [x] **World Entry & Initialization (1.6.5)** — Updated protocol profile and entry checks for 1.6.5 (`native-current`, `NetworkVersion = 665400085`, default character `Player_019_Mint`), unlock-all public characters (27), and UI feature switch sync
- [x] **Console & GM Commands** — Built-in interactive server console (`/help`, `/players`, `/tp`, `/scene`, `/combat`, `/activity`, `/inventory`, `/give`, `/friend`, `/chat`, `/account`, etc.)

### Partially Implemented / Incomplete

- [ ] **Characters, Formations & Profiles *(partial)*** — Saved signatures, profile options, per-character appearance masks, and outfit dyes are restored on reconnect. Outfit changes refresh the matching actor and inventory detail. The server supports 6×4 formations. Formation persistence flags, camp plan names, and world-level requests are now wired. Mint, Adler, Haniel, Male MC, and ChiiChan have captured character layouts; gameplay coverage varies by character, characters lacking Actor/weapon evidence stay in inventory only, and in-game UI display/outfit switching is not yet live-client verified.
- [ ] **Character Cultivation *(partial)*** — Transactional EXP upgrades, breakthroughs, and skill upgrades work against unpacked tables; EXP overflow cards can be refunded when `ReturnOverflowCards` is enabled; awakening/resonance consumes reviewed costs. Reviewed awakening business-card rewards commit with cultivation changes; unsupported effects and other drop rules remain rejected. **Missing:** complete execution rules and live-client UI verification.
- [ ] **Gacha *(partial)*** — Draw costs, rewards, pity counters, and history commit together. Gashapon recycling checks all prizes before spending, and separate blind-box prize tiers retain their own counts. Live client UI and dice validation messages still need verification.
- [ ] **Map, Movement & Teleportation *(partial)*** — `bigworld` (`XL_map_bigworld_test`) movement, periodic position saving, 126 native teleport points, fog sync, and intra-world streaming scene switches are implemented; **missing:** full Unreal terrain physics (optional box collision/gravity check is simplified and off by default), other persistent map configs, cross-persistent-world online transfer, and live-client map/teleport acceptance.
- [ ] **Character Actions & Combat *(partial)*** — Ability lifecycle RPCs, gait updates, reviewed cooldown/cost tables, temporary attribute effects, and **server-only** combat practice (`/combat`, requires `CombatPracticeEnabled: true`) are wired. `ZeroSkillCooldowns`, `InfiniteUltimateCharge`, and `InfiniteStamina` default to `true`; disable them to apply the available cost/cooldown rules. **Missing:** complete official damage rules, open-world enemies/AI, and client-side enemy/projectile visuals.
- [ ] **Mail *(partial)*** — Native inbox/claim/read/star/delete RPCs and backpack stack updates are wired; **missing:** independent reward popup event payload confirmation and live-client mailbox UI verification.
- [ ] **Activities, Stamina & Inventory Recipes *(partial)*** — Sign-in, commissions, milestones and stamina are available through `/activity`. Recipe requests and `/inventory` share transactional crafting rules. Live recipe UI responses and the currency bar still need verification. See [implementation notes](docs/REFACTORING.md).
- [ ] **Social & ChatSDK *(partial / console-primary)*** — Server-side friends, blocking, private chat storage, built-in GM bot, `Server_Friend_RPC`, and `ChatSdkServer` (`30032`/`30033`, enabled by default) exist. Friend/UserCache custom-data archives and user-summary projection are wired. **Missing:** complete friend/chat UI acceptance, full ChatSDK interoperability verification, and in-game chat GM command entry.

- [ ] **Additional 1.6.5 Gameplay RPCs *(partial)*** — Captured RPC bindings and replication layouts are synchronized with checked-in evidence. Unsupported operations remain rejected, including TPS vehicle aim without confirmed wire serialization. See [gameplay RPC scope](docs/NEW_GAMEPLAY_RPC_165.md).

### Not Yet Implemented

- [ ] Full open-world combat (official damage formulas, enemy AI/spawns, dungeons)
- [ ] Full main/side quest chains and scripted world progression
- [ ] Shops, drops, and complete economy / currency synchronization
- [ ] Shared multiplayer overworld (sessions currently run in isolated per-player worlds)
- [ ] Cross-persistent-world online map transfer

> [!NOTE]
> Live client verification currently covers **1.5.14 login and entry into the overworld**. Most gameplay features listed under *Partially Implemented* are backed by C# unit tests and local TCP/UDP loopback verification rather than live client acceptance.

## 📦 Resources (`NTE-Resources`)

Game resource data is hosted separately in [**JasmineLeaves/NTE-Resources**](https://github.com/JasmineLeaves/NTE-Resources) and is **not** included in this repository.

Before building or running the server, clone `NTE-Resources` into the `Resources` directory at the repository root:

```powershell
git clone https://github.com/JasmineLeaves/NTE-Resources.git Resources
```

When `Resources/` is present at the repository root, `dotnet build` automatically copies the asset files (excluding `.git`) into the build output directory (`Program/bin/Debug/net10.0/Resources/`).

Alternatively, if you prefer to store `NTE-Resources` elsewhere on disk, set `AssetsPath` in `Config/MintServer.json` to an absolute path (or a path relative to the executable directory):

```json
{
  "AssetsPath": "G:/NTE-Resources"
}
```

## 🍗 Quick start

### Requirements

1. [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
2. Game resources from [JasmineLeaves/NTE-Resources](https://github.com/JasmineLeaves/NTE-Resources)
3. A matching **Neverness to Everness `1.5.14` Windows x64 client**
4. The [client patch](Patch/Client/HTGameBase.dll) and [launcher patch](Patch/Launcher/) included in `Patch/`

### 1. Clone and fetch resources

```powershell
git clone <your-repo-url> MintServer
cd MintServer
git clone https://github.com/JasmineLeaves/NTE-Resources.git Resources
```

### 2. Build

```powershell
dotnet restore MintServer.sln
dotnet build MintServer.sln -c Debug --no-restore
```

### 3. Run the server

Start from the repository root (or run `start-1.5.14.cmd` on Windows):

```powershell
# Default 1.5.14 native local login mode
.\Program\bin\Debug\net10.0\MintServer.exe --native-login

# Or sandbox mode (no login UI credentials required)
.\Program\bin\Debug\net10.0\MintServer.exe --player-character Player_019_Mint

# Or local phone-password login mode
.\Program\bin\Debug\net10.0\MintServer.exe --phone-login

# Read-only protocol profile check (does not create config or open ports)
.\Program\bin\Debug\net10.0\MintServer.exe --check-profile
```

Wait until the console prints `Server started`. Default listening addresses:

| Service | Default Address | Protocol |
| --- | --- | --- |
| Patcher / Auth HTTP | `127.0.0.1:10001` | HTTP |
| GameSDK | `127.0.0.1:30031` | TCP (FlatBuffers) |
| Game Server | `127.0.0.1:30150` | UDP (Unreal BitStream) |
| ChatSDK *(optional)* | `127.0.0.1:30032` / `30033` | TCP / HTTP (`ChatSdkEnabled: true`) |

On first startup, the server generates `Config/MintServer.json` and initializes `PlayerData/MintServer.sqlite3` in the current working directory. Type `/help` for console commands and `stop` to shut down cleanly.

## 🔌 Install the patch and play

The bundled patches handle in-process server-list redirection and launcher integrity bypass directly—**no external proxy tool, Windows system proxy, or CA certificate installation is required.**

### Patch placement overview

Assuming your game is installed in `<GameDir>` (for example, `C:\Program Files\Neverness To Everness`):

| Repository file | Target path in `<GameDir>` | Action |
| --- | --- | --- |
| [`Patch/Client/HTGameBase.dll`](Patch/Client/HTGameBase.dll) | `<GameDir>\Client\WindowsNoEditor\HT\Binaries\Win64\HTGameBase.dll` | Back up original `HTGameBase.dll`, then replace |
| [`Patch/Launcher/iphlpapi.dll`](Patch/Launcher/iphlpapi.dll) | `<GameDir>\NTELauncher\iphlpapi.dll` | Copy alongside `NTELauncher.exe` |
| [`Patch/Launcher/launcher_patch.ini`](Patch/Launcher/launcher_patch.ini) | `<GameDir>\NTELauncher\launcher_patch.ini` | Optional config alongside `iphlpapi.dll` |
| [`Patch/Launcher/PatcherSDK_x64.dll`](Patch/Launcher/PatcherSDK_x64.dll) | `<GameDir>\NTELauncher\PatcherSDK_x64.dll` | Only for Option B below (rename original to `PatcherSDK_orig.dll` first) |

### 1. Install the client patch (`Patch/Client/`)

1. Close the game completely.
2. Open `<GameDir>\Client\WindowsNoEditor\HT\Binaries\Win64\` (the folder containing `HTGame.exe`) and back up the original `HTGameBase.dll`.
3. Copy [`Patch/Client/HTGameBase.dll`](Patch/Client/HTGameBase.dll) into `<GameDir>\Client\WindowsNoEditor\HT\Binaries\Win64\`, replacing the original DLL.

> `HTGameBase.dll` redirects server-list requests in-process to `http://127.0.0.1:10001/serverlist_hhtest.json` and opens the built-in native account/password panel automatically. Optional environment variables: `TPGATE_PROXY_TARGET` (custom HTTP origin), `TPGATE_CONSOLE=0` (disable the patch log console window), `TPGATE_NATIVE_ACCOUNT_UI=0` (disable the built-in account UI hook).

### 2. Install the launcher patch (`Patch/Launcher/`)

If you launch the game through the official launcher (`<GameDir>\NTELauncher\NTELauncher.exe`), install the launcher patch into `<GameDir>\NTELauncher\` so self-update / file integrity checks do not overwrite your patched `HTGameBase.dll`. Choose either deployment mode:

- **Option A — Single-DLL (Recommended):** Copy [`Patch/Launcher/iphlpapi.dll`](Patch/Launcher/iphlpapi.dll) (and optionally [`Patch/Launcher/launcher_patch.ini`](Patch/Launcher/launcher_patch.ini)) into `<GameDir>\NTELauncher\` (alongside `NTELauncher.exe`, `NTEUpdate.exe`, and `NTEGame.exe`). No original launcher files need to be renamed or modified.
- **Option B — Dual-DLL Proxy:** In `<GameDir>\NTELauncher\`, rename the original `PatcherSDK_x64.dll` to `PatcherSDK_orig.dll`, then copy [`Patch/Launcher/iphlpapi.dll`](Patch/Launcher/iphlpapi.dll), [`Patch/Launcher/PatcherSDK_x64.dll`](Patch/Launcher/PatcherSDK_x64.dll), and optionally [`Patch/Launcher/launcher_patch.ini`](Patch/Launcher/launcher_patch.ini) into `<GameDir>\NTELauncher\`.

You can edit `<GameDir>\NTELauncher\launcher_patch.ini` to adjust runtime options (`mode = bypass | verify | off`, `log = off | error | warn | info | debug`, `console = false | true`).

### 3. Launch and connect

1. Start the server (`start-1.5.14.cmd` or `.\Program\bin\Debug\net10.0\MintServer.exe --native-login`) and wait for `Server started`.
2. Launch the game via `<GameDir>\NTELauncher\NTELauncher.exe` (or `<GameDir>\Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe`).
3. Confirm the server list shows `MintServer`, then enter any non-empty username and password in the account panel to auto-register and enter the game.

See [Native Login](docs/NATIVE_LOGIN.md), [Phone Login](docs/PHONE_PASSWORD_LOGIN.md), and [Fiddler Guide](docs/FIDDLER.md) for alternative login and routing details.

## 🗂️ Project structure

```text
MintServer/
├── Program/                 # Single-process host, CLI entry point, startup/shutdown lifecycle
├── Common/                  # Configuration, console logger, SQLite persistence & store interfaces
├── NteProtocol/             # Zero-dependency Unreal BitStream, Bunch, GUID, ACK, GameSDK & ChatSDK wire layer
├── GameServer/              # UDP session transport, game world/player logic, Recv/Send packet handlers
│   ├── Server/MintServer/   # UDP listener, handshake, connection, ActorChannel & reliability
│   ├── Server/Packet/Recv/  # Inbound control & RPC decoding and validation
│   ├── Game/MintServer/     # Authoritative world, player, cultivation, gacha, combat, activities & social state
│   └── Server/Packet/Send/  # Outbound replication & RPC packet projection (stateless)
├── WebServer/               # HTTP patcher/auth endpoints, TCP GameSDK server, optional ChatSDK server
├── Command/                 # Attribute-driven console & GM command system (Command/Command/Cmd)
├── Patch/                   # Prebuilt client (HTGameBase.dll) and launcher (iphlpapi.dll / PatcherSDK_x64.dll) patches
├── Resources/               # External game assets (cloned from JasmineLeaves/NTE-Resources; git-ignored)
├── tests/                   # C# regression suite (MintServer.Tests) and Python architecture/profile tests
├── tools/                   # Layout/profile generators, protocol verifiers, loopback & DB/account scripts
└── docs/                    # Architecture, protocol evidence, and subsystem guides
```

### Assembly & layer boundaries

- **Assembly dependencies (acyclic):** `NteProtocol` (zero external deps) ← `Common` (`Microsoft.Data.Sqlite`) ← `GameServer` / `WebServer` / `Command` ← `Program`.
- **Game UDP pipeline:** `Server/Packet/Recv/<Module>` → `Game/MintServer/<Module>` → `Server/Packet/Send/<Module>` → `NteProtocol` (enforced by `tests/test_architecture.py`).
- **Thread ownership:** A single dedicated UDP receive thread owns all writes to `MintServerWorld`; HTTP, GameSDK, and console commands marshal state changes through thread-safe queues.

## ⌨️ Console commands

Player-targeted console commands use `/command <args> @UID`:

```text
/help
/players
/where @10001
/tp spawn @10001
/scene world @10001
/activity signin @10001
/inventory grant SkillUpMaterial_01_lv1 10 grant-1 @10001
/account create Alice "Example-Password-123" @10001
```

Full command reference: [Command/README.md](Command/README.md)

## 🧪 Verification

`MintServer.Tests` expects `Resources/` to be populated from [NTE-Resources](https://github.com/JasmineLeaves/NTE-Resources) (or pointed to via `MINTSERVER_RESOURCES`).

```powershell
# C# unit & regression tests
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build

# Python architecture & profile tests
python -m unittest discover -s tests -p "test_*.py" -v

# Layout & protocol profile checks
python tools/generate_mintserver_layouts.py --check
python tools/verify_mintserver_protocols.py
python tools/generate_nte_1514_profile.py --check
```

## 📚 Documentation

- [Protocol & Profile Evidence](NteProtocol/README.md)
- [Dumper Resource Import](docs/DUMPER_RESOURCES.md)
- [Database & Storage](docs/DATABASE.md)
- [Native Login](docs/NATIVE_LOGIN.md) · [Phone Password Login](docs/PHONE_PASSWORD_LOGIN.md)
- [Character Cultivation](docs/CHARACTER_CULTIVATION.md) · [Character Attributes](docs/CHARACTER_ATTRIBUTES.md) · [Character Actions](docs/CHARACTER_ACTIONS.md) · [Combat Practice](docs/CHARACTER_COMBAT.md)
- [Map Interaction](docs/MAP_INTERACTION.md) · [Map Movement](docs/MAP_MOVEMENT.md) · [Map Teleport](docs/MAP_TELEPORT.md)
- [Activities & Rewards](docs/ACTIVITIES_REWARDS.md) · [Mail System](docs/MAIL_SYSTEM.md) · [Social System](docs/SOCIAL_SYSTEM.md)
- [Third-Party Notices](docs/MINTSERVER_THIRD_PARTY.md)

## 🛠️ Related tools

- [**EbonCore-Dumper**](https://github.com/JasmineLeaves/EbonCore-Dumper) — SDK, reflection, network layout, and resource dumper for *Neverness to Everness*.
- [**NTE-Resources**](https://github.com/JasmineLeaves/NTE-Resources) — Pre-exported game resource snapshots (`Resources/`) for MintServer.

## License

This project is licensed under the [GNU General Public License v3.0](LICENSE).
Third-party attribution notices are documented in [docs/MINTSERVER_THIRD_PARTY.md](docs/MINTSERVER_THIRD_PARTY.md).
