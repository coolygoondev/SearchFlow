<p align="center">
  <img src="Assets/banner.svg" alt="SearchFlow — Liquid Glass Launcher for Windows" width="100%" />
</p>

<p align="center">
  <a href="https://coolygoondev.github.io/SearchFlow/"><img src="https://img.shields.io/badge/Live_Demo-Interactive_Page-60a5fa?style=for-the-badge&logo=googlechrome&logoColor=white" alt="Live Demo" /></a>
  <a href="https://github.com/coolygoondev/SearchFlow/releases"><img src="https://img.shields.io/github/v/release/coolygoondev/SearchFlow?style=for-the-badge&color=a855f7&label=Release" alt="Latest Release" /></a>
  <img src="https://img.shields.io/badge/.NET-10.0_WPF-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Windows-10_%7C_11-0078D6?style=for-the-badge&logo=windows11&logoColor=white" alt="Windows 10/11" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-34d399?style=for-the-badge" alt="MIT License" /></a>
</p>

<p align="center">
  <strong>A macOS-inspired Liquid Glass Spotlight launcher for Windows that actually blurs what's live behind it—even fullscreen games.</strong><br/>
  Sub-5 ms Everything MFT search • Dual-engine voice with aurora glow • Dynamic Island morph • Smart drag &amp; drop • Built-in daily tools • DisplayFlow companion.
</p>

<p align="center">
  <a href="https://coolygoondev.github.io/SearchFlow/"><strong>Try the Interactive Landing Page »</strong></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/coolygoondev/DisplayFlow"><strong>DisplayFlow Companion</strong></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/coolygoondev/SearchFlow/issues">Report Bug / Request Feature</a>
</p>

---

## Why SearchFlow?

Windows Search is slow and cluttered. Most third-party launchers give you a plain dark box and make you hunt through 15 plugins just to get clipboard history, timers, or live translucency.

**SearchFlow** ships everything in one native, zero-telemetry `.NET 10` app engineered for feel:

| Feature | SearchFlow | Windows Search | Classic Launchers |
| --- | :---: | :---: | :---: |
| True live blur over games & open apps | **Yes** | No | Static / Acrylic |
| Everything MFT IPC (`< 5 ms` full-PC search) | **Built-in** | Slow indexer | Via plugin |
| Dual-engine voice (`Speech 8.0` DE+EN + optional `Faster-Whisper`) | **Built-in** | Basic | No |
| Gboard Pixel-style aurora voice glow | **Yes** | No | No |
| Dynamic Island dot-to-bar morph animation | **Yes** | No | No |
| Smart drag-to-desktop & drop-to-launch-window | **Yes** | No | No |
| Clipboard, Timer, Notes, Shortcuts & Live Preview | **Built-in** | Separate apps | Via plugins |
| 60+ Windows 11 `ms-settings:` pages | **Built-in** | Partial | Via plugin |
| Multi-monitor profile switching ([DisplayFlow](https://github.com/coolygoondev/DisplayFlow)) | **Native** | No | No |
| Open source & zero telemetry | **MIT · 100%** | No | Varies |

---

## Architecture

<p align="center">
  <img src="Assets/architecture.svg" alt="SearchFlow Sub-5ms Pipeline" width="100%" />
</p>

---

## Highlights

- **Liquid Glass Engine** — 4 themes (`LiquidGlass`, `FrostedDark`, `LightGlass`, `SystemAcrylic`) with adjustable blur radius, opacity, and zero-stretch `<Canvas>` backdrops that capture live screen pixels directly behind the bar and Settings popover.
- **Dynamic Island Morph** — Press `Alt + Space` to expand cleanly from a dot into the full search bar (and smoothly collapse back into a dot). Hard `WM_WINDOWPOSCHANGING` Z-order guard keeps SearchFlow behind newly launched windows.
- **Everything IPC Full-PC Search** — Zero-dependency `WM_COPYDATA` client queries a running [voidtools Everything](https://www.voidtools.com/) instance for 100% NTFS coverage in under 5 ms, with automatic built-in fallback indexing.
- **Steam & Windows Settings Indexing** — Reads `libraryfolders.vdf` + `appmanifest_*.acf` automatically (`steam://rungameid/<id>`) and indexes 60+ Windows 11 `ms-settings:` pages plus classic MMC tools (`devmgmt.msc`, `diskmgmt.msc`, `services.msc`, `regedit.exe`, etc.).
- **Dual-Engine Voice Input** — Runs `de-DE` and `en-US` `System.Speech` recognizers in parallel (confidence-arbitrated with exact-app bonus), OR switches seamlessly to local **Faster-Whisper** (`tiny` / `base` / `small`). Includes volume-reactive aurora waves, `Enter` in an empty bar to start/stop listening, and smart `Backspace` to erase the entire last spoken word.
- **Smart Drag & Drop + Context Menu** — Drag any result onto the Desktop to create a shortcut **at your exact drop coordinates** (via DisplayFlow), or onto open space to launch & position the app window there. Right-click opens a custom Liquid Glass context menu (Run as Admin, Reveal in Explorer, Copy Path, Shortcut to Desktop, Recycle Bin).
- **Magnetic Snap Alignment** — Unlock the bar position in Settings to reveal a click-through alignment grid with ±18 px magnetic snapping to screen center, thirds, and sweet-spot height.
- **Auto-Adapts to Monitor Changes** — Listens to `DisplaySettingsChanged` and wallpaper updates so switching monitor profiles immediately recenters SearchFlow and refreshes its backdrop.

---

## Command & Voice Cheatsheet

| Input | Action |
| --- | --- |
| `chrome`, `vs code`, `steam` | Fuzzy-launch apps, Start Menu shortcuts & Steam games |
| `2560 * 1.5` / `100 km in mi` | Inline calculator & unit converter |
| `hdr`, `sound`, `bluetooth`, `vpn` | Jump straight to Windows 11 `ms-settings:` pages |
| `/google <query>` | Instant Google search |
| `/yt <query>` | Instant YouTube search |
| `/clip` or `/c` (`/clip clear`) | Browse & paste last 40 text **and image** clipboard entries (with thumbnails!) |
| `/timer 5m Tea` (`/timer stop`) | Quick timer with live badge & tray notification |
| `/note <text>` / `/notes` | Save & preview persistent local notes |
| `/sc add <key> <target>` | Manage custom keyword shortcuts (`/sc del`, `/sc open`) |
| `/theme` (`/theme export`, `/theme import`) | Switch built-in presets or share/import `sf-theme:` codes & `.sf-theme.json` |
| `/plugins` or `/<trigger> <query>` | Run custom JSON slash-command plugins (`url`, `process`, `clipboard`, `script`) |
| `Enter` *(empty bar)* | Start / stop voice input |
| `Backspace` *(after voice)* | Deletes the full spoken word |
| `"Open Chrome"` / `"Starte Chrome"` | Voice auto-launch |
| `"Wechsle auf Desktop"` | Switch [DisplayFlow](https://github.com/coolygoondev/DisplayFlow) profile by voice |

### Custom Slash-Command Plugins (`%LOCALAPPDATA%\SearchFlow\plugins\`)

Drop any `*.json` file into `%LOCALAPPDATA%\SearchFlow\plugins\` (click **Open plugins** in Settings → Search to create the folder with a sample):

```json
{
  "id": "wikipedia",
  "name": "Wikipedia Search",
  "trigger": "/wiki",
  "description": "Search Wikipedia directly from SearchFlow",
  "badge": "Wiki",
  "glyph": "W",
  "actionType": "url",
  "targetTemplate": "https://en.wikipedia.org/wiki/Special:Search?search={encoded}",
  "enabled": true
}
```

Supported `actionType` values: `url` (`http`/`https` only), `process`, `clipboard`, and `script` (reads a JSON array of result items from stdout).

### Theme Preset Sharing (`/theme`)

Use **Export**, **Import**, or **Copy code** directly inside **Settings → Design**, or type `/theme` / `/theme export` / `/theme import` in the bar to apply built-in presets (`Liquid Glass`, `Midnight Frost`, `Crystal Light`, `Aurora Deep`, `Ultra Minimal`) or share custom `.sf-theme.json` files and `sf-theme:...` codes.

### Custom Voice Vocabulary (`voice_hints.json`)

Extend recognition with your own apps, phonetic aliases, or local Whisper paths without editing source code by creating `%LOCALAPPDATA%\SearchFlow\voice_hints.json`:

```json
{
  "whisperPythonPath": "C:\\path\\to\\.venv\\Scripts\\python.exe",
  "whisperModelCache": "C:\\path\\to\\models\\whisper",
  "phrases": ["MyCustomApp", "SimHub", "Obsidian"],
  "aliases": [
    { "pattern": "\\bsim\\s+hub\\b", "replacement": "SimHub" }
  ]
}
```

---

## Quickstart

### Requirements
- Windows 10 or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (only if building from source)
- *(Optional)* [voidtools Everything](https://www.voidtools.com/) running in the background for `< 5 ms` full-PC NTFS search
- *(Optional)* [DisplayFlow](https://github.com/coolygoondev/DisplayFlow) for multi-monitor profile switching & drop-to-desktop icon placement
- *(Optional)* Python venv with `faster-whisper`, `sounddevice`, and `numpy` for local Whisper voice mode

### Build from Source

```powershell
git clone https://github.com/coolygoondev/SearchFlow.git
cd SearchFlow
dotnet build -c Release
```

Run the built-in read-only self-test:

```powershell
.\bin\Release\net10.0-windows\SearchFlow.exe --verify=report.txt
```

Launch SearchFlow:

```powershell
.\bin\Release\net10.0-windows\SearchFlow.exe
```

### Configuration & Overrides

Settings are stored in `%LOCALAPPDATA%\SearchFlow\config.json`. You can also optionally set:
- `DISPLAYFLOW_EXE` environment variable or `displayFlowPath` in `config.json` (auto-discovered in same folder, sibling folder, `%LOCALAPPDATA%\DisplayFlow`, `%ProgramFiles%\DisplayFlow`, or `PATH`).
- `SEARCHFLOW_PYTHON` / `SEARCHFLOW_WHISPER_CACHE` environment variables for custom Whisper environments.

---

## Companion App: DisplayFlow

Pair SearchFlow with **[DisplayFlow](https://github.com/coolygoondev/DisplayFlow)** for one-click switching between monitor layouts, refresh rates, HDR, per-monitor wallpapers, USB-resilient microphones/speakers, and per-profile Desktop folders with saved icon positions.

---

## Roadmap

- [x] Portable single-file release ZIP & `winget` manifest (`packaging/winget/`)
- [x] Theme preset sharing & import/export (`.sf-theme.json` & `sf-theme:` codes + `/theme`)
- [x] Optional plugin API for custom slash commands (`%LOCALAPPDATA%\SearchFlow\plugins\*.json` + `/plugins`)
- [x] Global clipboard search & image thumbnail previews
- [x] Multi-language UI (English & German switcher)

---

## Contributing

Contributions, bug reports, and ideas are very welcome! Check [CONTRIBUTING.md](CONTRIBUTING.md) to get started.

## License

MIT License — see [LICENSE](LICENSE).
