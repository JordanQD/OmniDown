<p align="center">
  <img src="docs/assets/cover-en.png" alt="OmniDown — Native WinUI 3 Download Manager for Windows" />
</p>

<p align="center">
  <strong>English</strong> · <a href="README.zh-CN.md">简体中文</a>
</p>

<p align="center">
  <a href="https://github.com/JordanQD/OmniDown/releases"><img src="https://img.shields.io/github/v/release/JordanQD/OmniDown?include_prereleases&label=Release" alt="Release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-blue.svg" alt="License: MIT" /></a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20(x64%20%7C%20ARM64)-0078D6.svg" alt="Platform: Windows 10/11 x64 / ARM64" />
  <img src="https://img.shields.io/badge/UI-WinUI%203-512BD4.svg" alt="WinUI 3" />
  <a href="https://github.com/AnInsomniacy/aria2-next/releases/tag/v3.1.5"><img src="https://img.shields.io/badge/Engine-aria2--next%203.1.5-2ea44f.svg" alt="Engine: aria2-next 3.1.5" /></a>
</p>

<p align="center">
  <a href="https://apps.microsoft.com/detail/9P07KH2R325B?hl=en-us&mode=direct">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://get.microsoft.com/images/en-us%20light.svg" />
      <source media="(prefers-color-scheme: light)" srcset="https://get.microsoft.com/images/en-us%20dark.svg" />
      <img src="https://get.microsoft.com/images/en-us%20dark.svg" width="200" alt="Get it from Microsoft Store" />
    </picture>
  </a>
</p>

---

> **OmniDown** is a native Windows desktop download manager built with **WinUI 3**, **Windows App SDK**, **C#**, and **.NET 10**. It controls a local `aria2-next` / `aria2` engine over JSON-RPC — pure native Fluent UI, not an Electron or WebView wrapper.
>
> **Community maintenance welcome**: OmniDown is open source under the MIT License. Issues, forks, and pull requests are always welcome.

## Screenshots

### Home

![OmniDown Home](docs/images/home.png)

### Add a Download

| Regular Download | Torrent Download |
| --- | --- |
| ![Add a regular download](docs/images/add-download-normal.png) | ![Add a torrent](docs/images/add-download-torrent.png) |

### Settings

![OmniDown Settings](docs/images/settings.png)

## Features

### Multi-Protocol Downloads & Engine Control
- **Full Protocol Support**: HTTP, HTTPS, FTP, SFTP, Magnet links, `.torrent` files, and ED2K (`aria2-next`).
- **Task Management**: Add, pause, resume, remove, filter, sort, search, inspect task details, set global or per-task speed limits, and recover interrupted sessions.
- **`aria2-next 3.1.5` Capabilities**: Pre-takeover browser download verification (with `expected-length` validation), moving unfinished HTTP(S)/BitTorrent tasks, and replacing download URLs for single-file HTTP(S) tasks.
- **Flexible Engine Selection**: Pre-bundled with `aria2-next 3.1.5` in official releases, while still supporting official `aria2` (`1.37.0`) or custom JSON-RPC-compatible executables.

### Streaming Media & Companion Extension
- **HLS / DASH VOD & Live Recording**: Probe and select audio/video tracks for on-demand streams or record live streams to MP4/MKV directly from the desktop app or via **[OmniDown Connect](https://github.com/JordanQD/OmniDown-Extension)**.
- **Browser Integration**: Local Extension API (`127.0.0.1:16800`) for seamless browser download handoff, cookie/header forwarding, and Windows appearance sync.

### Native Windows 11 Experience
- **Fluent Design Craft**: Mica backdrop, adaptive light/dark/system themes, native `ListView` selection, breadcrumb settings navigation, and smooth page transitions.
- **Lightweight Background Runtime**: Decoupled background host (`AppRuntimeHost`) with **windowless silent autostart**, aggressive tray memory trimming (~16–33 MB in tray), native Fluent tray context menu, Windows toast notifications, taskbar progress, sleep prevention, protocol associations, and Windows Widgets.
- **Automatic Store Updates**: Distributed and automatically updated through the **Microsoft Store** (with a one-click shortcut in **Settings → About**).
- **Bilingual UI**: Full English and Simplified Chinese localization.

---

## Download & Installation

### Requirements
- **OS**: Windows 10 (1809 / Build 17763) or Windows 11 (`x64` or `ARM64`)

### Install from Microsoft Store (Official)

<a href="https://apps.microsoft.com/detail/9P07KH2R325B?hl=en-us&mode=direct">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://get.microsoft.com/images/en-us%20light.svg" />
    <source media="(prefers-color-scheme: light)" srcset="https://get.microsoft.com/images/en-us%20dark.svg" />
    <img src="https://get.microsoft.com/images/en-us%20dark.svg" width="180" alt="Get it from Microsoft Store" />
  </picture>
</a>

- Install directly from the **[Microsoft Store](https://apps.microsoft.com/detail/9P07KH2R325B?hl=en-us&mode=direct)** for both `x64` and `ARM64` — no manual certificates required, with automatic updates managed by Windows.
- **[GitHub Releases](https://github.com/JordanQD/OmniDown/releases)** is used for version changelogs and release notes only (installer binaries are distributed exclusively via the Microsoft Store).

---

## Companion Browser Extension

Pair OmniDown with **[OmniDown Connect](https://github.com/JordanQD/OmniDown-Extension)** (`connect-v2` branch) for browser download interception, per-site rules, and HLS/DASH media sniffing. Enter the Extension API port (default `16800`) and secret from **Settings → Advanced** in the extension options.

---

## Building from Source

### Prerequisites
- Windows 10/11 (`x64` or `ARM64`)
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- Windows App SDK `2.7.2` (restored via NuGet)
- Visual Studio 2022/2026 (with Windows App SDK / Desktop workloads) or CLI build tools

### Build

```powershell
git clone https://github.com/JordanQD/OmniDown.git
cd OmniDown

# Build Release (x64 or ARM64)
dotnet build OmniDown/OmniDown.csproj -c Release -p:Platform=x64 -p:RuntimeIdentifier=win-x64
dotnet build OmniDown/OmniDown.csproj -c Release -p:Platform=ARM64 -p:RuntimeIdentifier=win-arm64
```

### Engine Setup for Local Debugging
Engine binaries are not committed to Git. Place `aria2-next.exe` under `OmniDown/Engines/aria2/win-x64/` (or `win-arm64/`) for Debug builds, or import an executable in **Settings → Advanced → aria2 engine**.

### Package MSIX

```powershell
# Package signed MSIX (optionally bundling local aria2-next binary)
pwsh -NoProfile -File ./scripts/package-msix.ps1 -Configuration Release -Architecture x64 -ReleaseFileName -BundleAria2Next
pwsh -NoProfile -File ./scripts/package-msix.ps1 -Configuration Release -Architecture arm64 -ReleaseFileName -BundleAria2Next
```

The script supports `-CertPath` / `-CertPassword` for custom certificates and `-Unsigned` for inspection builds.

### Project Structure

```text
OmniDown/
├─ Controls/        Reusable WinUI 3 controls & settings sections
├─ Dialogs/         New download & media selection dialogs
├─ Engines/aria2/   Default engine configs & GPLv2 COPYING notice
├─ Models/          Download task & settings data models
├─ Pages/           Downloads & lazy-loaded settings pages
├─ Services/        Background runtime host, aria2 RPC, updater, tray, widgets & extension API
├─ Strings/         English (en-US) & Simplified Chinese (zh-Hans) resources
└─ ViewModels/      Page & pane view models
```

---

## Documentation & Compliance

- [Installation Guide (中文)](docs/INSTALL.md)
- [Third-Party Notices](THIRD_PARTY_NOTICES.md)
- [Development Guidelines](AGENTS.md)
- [Companion Browser Extension](https://github.com/JordanQD/OmniDown-Extension)

## License

- **OmniDown** source code is licensed under the [MIT License](LICENSE).
- Official GitHub Release packages bundle `aria2-next` as a separate child process communicated over JSON-RPC. `aria2-next` is licensed under the **GNU General Public License v2.0 (GPL-2.0)**; its license notice (`COPYING`) is included inside each package and the exact matching source archive (`aria2-next-v*-src.tar.gz`) is published alongside every release.

## Acknowledgments

- [aria2/aria2](https://github.com/aria2/aria2) & [AnInsomniacy/aria2-next](https://github.com/AnInsomniacy/aria2-next)
- [AnInsomniacy/motrix-next](https://github.com/AnInsomniacy/motrix-next)
- [files-community/Files](https://github.com/files-community/Files) & [Devolutions/UniGetUI](https://github.com/Devolutions/UniGetUI)
- [microsoft/WindowsAppSDK](https://github.com/microsoft/WindowsAppSDK), [microsoft/WinUI-Gallery](https://github.com/microsoft/WinUI-Gallery), [CommunityToolkit/Windows](https://github.com/CommunityToolkit/Windows) & [dotMorten/WinUIEx](https://github.com/dotMorten/WinUIEx)
- Built-in BitTorrent tracker lists: [XIU2/TrackersListCollection](https://github.com/XIU2/TrackersListCollection) & [ngosang/trackerslist](https://github.com/ngosang/trackerslist)
