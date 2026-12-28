<p align="center">
  <img src="src/ControlMenu/wwwroot/icon-512.png" alt="Control Menu" width="128" height="128" />
</p>

<h1 align="center">Control Menu</h1>

<p align="center">
  A web-based tool for managing Android devices, CCTV cameras, Jellyfin media server, and system utilities from one place.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Blazor-Server-512BD4?logo=blazor" alt="Blazor Server" />
  <img src="https://img.shields.io/badge/SQLite-EF_Core-003B57?logo=sqlite" alt="SQLite" />
</p>

---

## What It Does

Control Menu replaces a collection of PowerShell scripts with a cross-platform web UI. It manages:

- **Android Devices** &mdash; Connect, reboot, toggle power/screensaver, manage ADB settings, and screen mirror Google TVs and Android phones via [ws-scrcpy-web](https://github.com/bilbospocketses/ws-scrcpy-web). mDNS-based network discovery with one-click Add for unregistered devices and auto-classification (phone / tablet / TV / watch) via an ADB shell probe.
- **Android Power Tools** &mdash; ws-scrcpy-web's full home page embedded in an iframe at `/android-power-tools`. Direct access to the power-user workflows not duplicated in the Devices module: shell (xterm), file browser, stream configuration, network scan + manual-add, and dependency updater. Theme syncs bidirectionally with the iframe via `postMessage` (ws-scrcpy-web v0.1.24-beta.5+). Because the two apps are different origins, ws-scrcpy-web refuses to be framed until it is asked: the page detects the refusal before rendering and offers **Request permission**, which raises a prompt in ws-scrcpy-web; approving there grants this origin and the iframe loads (embed handshake: ws-scrcpy-web v0.1.30-beta.83+).
- **Cameras** &mdash; View LTS/Hikvision CCTV cameras via [go2rtc](https://github.com/AlexxIT/go2rtc) RTSP-to-browser streaming. Configurable camera count. The logins are encrypted in the settings; go2rtc needs them as plain text and gets them in its own file. On Windows an installed Control Menu closes the folder of that file to other accounts; the [Technical Guide](docs/TECHNICAL_GUIDE.md) ("Who may open the data folder") names the exceptions. go2rtc is auto-installed and updated via the dependency manager.
- **Jellyfin Media Server** &mdash; Database date updates, cast & crew image refresh (background worker with resume support), My Media card regeneration (back up → delete → let Jellyfin rebuild → wait for the card, with rollback on failure and a per-library Restore), Docker container management, automated backups with configurable retention
- **Imaging Tools** &mdash; Six image utilities backed by bundled [ImageMagick](https://imagemagick.org), [vtracer](https://github.com/visioncortex/vtracer), and [potrace](https://potrace.sourceforge.net/) plus the in-process [Svg.Skia](https://www.nuget.org/packages/Svg.Skia) NuGet: **Icon Converter** (image → multi-size `.ico`), **Format Converter** (PNG/JPG/WEBP/AVIF/TIFF/BMP/GIF), **Image Resize** (pixel / percentage / max-fit), **SVG Rasterize** (SVG → PNG/ICO via Svg.Skia, in-process), **Magic Wand** (click-to-remove background with a live SkiaSharp preview and an authoritative ImageMagick render), and **Tracing** (raster → SVG: color via vtracer, monochrome via potrace).
- **Utilities** &mdash; Windows Zone.Identifier file unblocker
- **Dependency Management** &mdash; Auto-installs and updates ADB, sqlite3, go2rtc, ImageMagick, vtracer, and potrace to a self-contained `dependencies/` folder. Configurable install paths per tool. Version checks via the GitHub API, direct-URL scraping, or — for a pinned dependency such as potrace — the version in its download URL. Every download is integrity-verified before anything in it is run (pinned SHA-256 → upstream checksum → Authenticode, falling back to an explicit confirmation prompt for unsigned assets). Services are automatically stopped before binary updates and restarted after. Docker and ws-scrcpy-web are externally managed (configured in Settings → General).

## Features

- **Modular architecture** &mdash; `IToolModule` interface with auto-discovery via reflection
- **First-run wizard** &mdash; 7 steps: Welcome, Android Devices, Cameras, Jellyfin, Email, Dependencies, Done
- **Dark/light theme** &mdash; OAO grey palette with two-state toggle
- **Cross-platform** &mdash; `CommandExecutor` strategy pattern abstracts Windows vs Linux commands
- **Encrypted secrets** &mdash; ASP.NET Data Protection API for API keys and passwords
- **Background jobs** &mdash; Long-running tasks with progress tracking, cancellation, and resume
- **Self-contained dependencies** &mdash; Bundled tools folder resolved through an `IDependencyPathResolver` boundary (no system `PATH` resolution for bundled binaries); install/update buttons in UI; services auto-stop/restart during updates
- **Email notifications** &mdash; Configurable SMTP with dedicated From address for provider authorization
- **File System Access API** &mdash; Native OS file picker + save dialog for the Imaging Tools in Chrome/Edge

## Quick Start

### Install (Windows, end users)

Download the latest **`ControlMenu-*.msi`** from the [Releases page](https://github.com/bilbospocketses/control-menu/releases) and run it. It installs per-machine to `C:\Program Files\ControlMenu\`, manages its own runtime dependencies, and updates in place via **Settings → General → Check for updates**. To run it from source instead, see **Prerequisites** and **Run**.

### Removing it

Uninstall Control Menu in Windows under **Settings → Apps**. This removes the program folder with everything in it, so move backups you keep in there somewhere else first.

Your data stays in `C:\ProgramData\ControlMenu`: settings, saved passwords, cameras, logs, downloaded tools and, unless you chose another folder, the Jellyfin backups. To clear that too, move the backups you want to keep, then delete the folder.

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [ADB / Platform Tools](https://developer.android.com/tools/releases/platform-tools) (optional &mdash; auto-installable)
- [Docker](https://docs.docker.com/get-docker/) (for Jellyfin management)

### Run

```bash
cd src/ControlMenu
dotnet run
```

Open http://localhost:5159 in your browser. The first-run wizard will guide you through setup.

### Test

```bash
dotnet test
```

1,751 tests on Windows and 1,720 on Linux, covering services, modules, the launcher, and integrations (across `ControlMenu.Tests`, `ControlMenu.Common.Tests`, and `ControlMenuLauncher.Tests`).

## Architecture

```
src/ControlMenu/
  Components/           # Blazor pages and layouts
    Layout/             #   MainLayout, Sidebar, TopBar
    Pages/              #   Home, Settings, Setup Wizard
    Shared/             #   ScrcpyMirror component
  Data/                 # EF Core entities, enums, migrations
  Modules/              # Pluggable tool modules
    AndroidDevices/     #   ADB service, Google TV & Android Phone dashboards
    AndroidPowerTools/  #   ws-scrcpy-web home page iframe (shell, files, configure)
    Cameras/            #   CCTV camera streaming via go2rtc
    Jellyfin/           #   Docker ops, DB updates, Cast/Crew + Media Cards workers
    Imaging/            #   6 image tools (magick, Svg.Skia, vtracer, potrace)
    Utilities/          #   File unblocker
  Services/             # Core services (config, secrets, jobs, dependencies, email)
  wwwroot/              # Static assets, CSS, theme, JS interop
tests/ControlMenu.Tests/
```

### Key Design Decisions

| Decision | Rationale |
|----------|-----------|
| Blazor Server (not WASM) | Needs direct access to ADB, Docker, filesystem |
| `IDbContextFactory` | Prevents stale EF change tracker in long-lived Blazor circuits |
| `IServiceScopeFactory` for background work | Workers outlive the Blazor circuit that started them |
| SQLite | Single-file DB, no external database server needed |
| SkiaSharp for images | Cross-platform replacement for System.Drawing.Common |
| ws-scrcpy-web via iframe | Screen mirroring without native scrcpy binary dependency |
| File System Access API | Native OS file dialogs for the Imaging Tools (Chrome/Edge) |
| Self-contained dependencies | 6 auto-managed tools in `dependencies/`; 2 external (Docker, ws-scrcpy-web) |

## Dependencies

Control Menu manages two types of dependencies:

**Auto-installable** (downloaded to `dependencies/` folder, pre-seeded into the MSI):
| Tool | Source | Purpose |
|------|--------|---------|
| ADB | Google (DirectUrl) | Android device management |
| sqlite3 | sqlite.org (DirectUrl) | Jellyfin database operations |
| go2rtc | GitHub (AlexxIT/go2rtc) | RTSP-to-browser camera streaming |
| ImageMagick (`magick`) | GitHub (ImageMagick/ImageMagick) | Imaging Tools — format/resize/ICO/background-removal (portable Q8 x64, hardened `policy.xml`) |
| vtracer | GitHub (visioncortex/vtracer) | Imaging Tools — color raster → SVG tracing |
| potrace | SourceForge (DirectUrl) | Imaging Tools — monochrome raster → SVG tracing |

**External** (installed separately):
| Tool | Purpose |
|------|---------|
| Docker | Jellyfin container management |
| ws-scrcpy-web | Browser-based screen mirroring |

Install paths are configurable per-tool in Settings > Dependencies.

## Module System

Modules implement `IToolModule` and are discovered at startup:

```csharp
public interface IToolModule
{
    string Id { get; }
    string DisplayName { get; }
    string Icon { get; }
    int SortOrder { get; }
    IEnumerable<ModuleDependency> Dependencies { get; }
    IEnumerable<ConfigRequirement> ConfigRequirements { get; }
    IEnumerable<NavEntry> GetNavEntries();
    IEnumerable<BackgroundJobDefinition> GetBackgroundJobs();
}
```

Modules must have parameterless constructors for auto-discovery.

## License

[GPL-3.0-only](LICENSE). See `LICENSE` for full terms. By contributing you agree your contributions are licensed under the same terms — see `CONTRIBUTING.md` for details.

## Security

For vulnerability reports, see `SECURITY.md`. Do not open public issues for security problems.
