<p align="center">
  <img src="textures/RhythiaSquircle.png" alt="Rhythia+" width="400"/>
</p>

<h3 align="center">Rhythia+ is a free rhythm game where you move your mouse across a 3×3 grid, now with multiplayer and pp.</h3>

<p align="center">
  <a href="https://github.com/armenian-duck-hunter/Rhythia-Plus/releases/latest"><img src="https://img.shields.io/github/v/release/armenian-duck-hunter/Rhythia-Plus?label=Release&color=ff2a4a" alt="Latest release"></a>
  <a href="https://godotengine.org/download"><img src="https://img.shields.io/badge/Godot-4.7-%23478CBF?logo=godot-engine&logoColor=white" alt="Godot 4.7"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-AGPL--3.0-blue" alt="AGPL-3.0"></a>
</p>

---

> [!CAUTION]
> **Rhythia+ is an unofficial community fork. It is NOT affiliated with or endorsed by Rhythia, CAPO Games, Steam Rhythia, or rhythia.com.** Please don't ask any of them for help with Rhythia+. Report Rhythia+ problems on this repository's [issues page](https://github.com/armenian-duck-hunter/Rhythia-Plus/issues) instead.

---

## Table of Contents

- [About](#about)
- [What's New in Rhythia+](#whats-new-in-rhythia)
- [Downloading the Game](#downloading-the-game)
- [Installation](#installation)
  - [Windows](#windows)
  - [Linux](#linux)
  - [Linux Troubleshooting](#linux-troubleshooting)
- [User Folder](#user-folder)
- [Getting Maps](#getting-maps)
- [Development](#development)
- [Contributing](#contributing)
- [License and Credits](#license-and-credits)

---

## About

**Rhythia+** is a free and open-source rhythm game built with **Godot 4.7** and **C#**. It's a modified version of the [Rhythia client](https://github.com/Rhythia/Client) (formerly *Sound Space Plus*), and it adds multiplayer, performance points and more on top of it.

---

## What's New in Rhythia+

- **Multiplayer:** host or join rooms directly by IP, no server needed. Maps you're missing are sent to you automatically. The lobby is osu!-style, with queue modes, a synced countdown, a live leaderboard, spectating and vote to skip.
- **Performance Points:** every pass earns pp toward an osu!-style weighted total. Star ratings appear in song select, in rooms and in game, and you can browse your best plays along with their replays.
- **Tablet support:** the cursor follows your pen inside the play area, and an outside cursor shows where your pen is when it leaves.
- **Customization:** a note colorset editor, custom cursors, and a pitch-black OLED game space.
- **Song select:** sort by last played or by star rating. Your sort choice is remembered between sessions.

You can read the full patch notes in game from **Release Notes** on the main menu.

---

## Downloading the Game

> [!IMPORTANT]
> **Don't** clone this repository to play the game. Use the download links below instead.

You can find every version on the [releases page](https://github.com/armenian-duck-hunter/Rhythia-Plus/releases).

| Platform | Direct Download |
|---|---|
| **Windows** | [Download](https://github.com/armenian-duck-hunter/Rhythia-Plus/releases/latest/download/Rhythia-Plus-Windows.zip) |
| **Linux** | [Download](https://github.com/armenian-duck-hunter/Rhythia-Plus/releases/latest/download/Rhythia-Plus-Linux.zip) |

Rhythia+ checks this repository for new versions when it starts, and offers to update itself when one is out.

> [!NOTE]
> Multiplayer only works when everyone in the room is on the same Rhythia+ version.

---

## Installation

### Windows

1. Download `Rhythia-Plus-Windows.zip`.
2. Extract the `.zip` file to a folder of your choice.
3. Run `Rhythia-Plus-Windows.exe`.

> [!WARNING]
> You **must** have the [Visual C++ Redistributable](https://aka.ms/vs/17/release/vc_redist.x64.exe) installed to run the game on Windows.

### Linux

#### GUI File Manager

1. Download `Rhythia-Plus-Linux.zip`.
2. Right-click the downloaded file and extract it.
3. Run `Rhythia-Plus-Linux`.

#### Terminal

> [!WARNING]
> The `unzip` package is **required**. Install it with your distribution's package manager if you don't have it.

```bash
# Assuming the file is in the Downloads folder
cd $HOME/Downloads
unzip -d Rhythia-Plus Rhythia-Plus-Linux.zip
cd Rhythia-Plus
./Rhythia-Plus-Linux
```

### Linux Troubleshooting

If the game doesn't start, make the binary executable from inside your Rhythia+ folder:

```bash
chmod +x Rhythia-Plus-Linux
```

Still having trouble? Open an [issue](https://github.com/armenian-duck-hunter/Rhythia-Plus/issues).

---

## User Folder

Your maps, replays, skins and settings are stored separately from the game itself:

| Platform | Path |
|---|---|
| **Windows** | `%appdata%\RhythiaPlus` |
| **Linux** | `~/.local/share/RhythiaPlus` |

Rhythia+ keeps its own user folder, separate from the original Rhythia client's, so the two clients never overwrite each other's data. On the first launch, Rhythia+ imports your maps, scores, replays, skins and settings from Rhythia automatically. After that, the two folders are independent. Maps are shared using hard links where possible, so they don't take up disk space twice.

You can open the user folder from the game with the **User Folder** button on the top bar. You can also move it in **Settings** → **Other** → **Set User Folder Path**.

---

## Getting Maps

The game doesn't come with any maps. Download them separately and import them into the client.

---

## Development

| Tool | Version | Notes |
|---|---|---|
| [Godot Engine](https://godotengine.org/download) | **4.7** | The .NET (C#) build is required |
| [.NET SDK](https://dotnet.microsoft.com/download) | **10.0** | |
| [Git LFS](https://git-lfs.github.com/) | Latest | Required for large binary assets |

```bash
git clone https://github.com/armenian-duck-hunter/Rhythia-Plus.git
cd Rhythia-Plus
git lfs pull
dotnet tool restore
```

Then open **Godot 4.7 (.NET)**, click **Import**, and select `project.godot`.

### Project Structure

```
├── fonts/           # Font assets
├── meshes/          # 3D mesh assets
├── prefabs/         # Reusable scene prefabs (UI elements, spaces, etc.)
├── scenes/          # Main game scenes (menu, game, results, etc.)
├── scripts/         # C# source code
│   ├── database/    # Database / persistence layer
│   ├── game/        # Core gameplay (attempts, renderers, mods, judgments)
│   ├── map/         # Map parsing and management
│   ├── multiplayer/ # P2P multiplayer: lobby, match sync and UI
│   ├── pp/          # Performance points and star ratings
│   ├── scenes/      # Scene-specific scripts
│   ├── skinning/    # Skin loading and management
│   ├── spaces/      # Background spaces
│   ├── ui/          # UI components and notifications
│   └── util/        # Utility / helper classes
├── sounds/          # Audio assets
├── textures/        # Texture and image assets
├── themes/          # Godot UI themes
└── user/            # Default user data scaffold
```

---

## Contributing

Bug fixes, features and ideas are welcome. Fork this repository, make your changes on a branch, and open a pull request against `main`.

Before you submit, format the project:

```bash
dotnet format Rhythia.csproj
dotnet csharpier format .
```

- Follow the existing code style and naming conventions.
- Keep each pull request focused on one feature or fix.
- Test your changes in game before submitting.

---

## License and Credits

Rhythia+ is licensed under the [GNU Affero General Public License v3.0](LICENSE), the same license as the original Rhythia client.

- Rhythia+ is a **modified version** of [Rhythia/Client](https://github.com/Rhythia/Client), which was created by the Rhythia team. The Rhythia+ changes began in 2026, and the full list is in this repository's commit history.
- The complete source code for every Rhythia+ release, including all modifications, is available in this repository under the same license.
- The original Rhythia team is credited in game on the **Contributors** page, alongside the Rhythia+ team.
- The Rhythia+ logo is a modification of the Rhythia logo. The original Rhythia project permits modification of its logos and content under its license.

"Rhythia" is the name of the original project, and it's used here only to describe where Rhythia+ comes from.
