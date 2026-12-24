<div align="right">
  <a href="README.md">English</a> | <a href="README.zh-CN.md">简体中文</a>
</div>

# OmniDown

**A native WinUI 3 download manager for Windows.**

**Engine compatibility reference versions:** [aria2 1.37.0](https://github.com/aria2/aria2/releases/tag/release-1.37.0) · [aria2-next 3.1.5](https://github.com/AnInsomniacy/aria2-next/releases/tag/v3.1.5)

> [!NOTE]
> The aria2-next 3.1.5 workflows listed below were tested on Windows x64. Engine selection remains configurable.

OmniDown is a native Windows desktop application built with Windows App SDK, WinUI 3, C#, and XAML. It uses local JSON-RPC to control an aria2 or aria2-next download engine. The UI is native—not an Electron or WebView wrapper.

> [!WARNING]
> This project is still in an early stage of development. The interface and configuration formats may change. There is no stable release at present; avoid relying on it for important downloads without backups.

> [!NOTE]
> **Community maintenance welcome.** OmniDown is open source under the MIT License. The original author has limited time for ongoing maintenance and cannot guarantee regular updates or prompt reviews of issues and pull requests. Forks, improvements, and community contributions are welcome.

## Native WinUI 3

OmniDown uses WinUI 3 controls and Windows App SDK APIs directly for its desktop interface. It follows Windows Fluent Design and supports light, dark, and system themes. System notifications, taskbar progress, tray operation, protocol associations, and Windows widgets also integrate with native Windows capabilities instead of a cross-platform web UI runtime.

## Screenshots

### Home

![OmniDown home screen](docs/images/home.png)

### Add a download

| Regular download | Torrent download |
| --- | --- |
| ![Add a regular download](docs/images/add-download-normal.png) | ![Add a torrent](docs/images/add-download-torrent.png) |

### Settings

![OmniDown settings](docs/images/settings.png)

## Features

- Manage HTTP, HTTPS, FTP, SFTP, magnet link, and `.torrent` download tasks
- Add, pause, resume, remove, filter, sort, and search downloads
- View progress, upload/download speeds, estimated time remaining, and task details
- Configure global and per-task speed limits, concurrency, connections, and retry behavior
- Configure BitTorrent trackers, seeding, encryption, proxies, and listening ports
- Resume interrupted downloads, restore sessions, and clear task history
- With aria2-next 3.1.5, validate ordinary browser downloads before takeover (with `expected-length` length verification on 3.1.4+), move unfinished HTTP(S) or BitTorrent downloads, and resume a single-file HTTP(S) download with a replacement URL
- Add on-demand HLS or DASH streams from the desktop app or OmniDown Connect, choose tracks, and save as MP4 or MKV
- Use system notifications, taskbar progress, tray operation, and sleep prevention during downloads
- Switch between light, dark, and system themes
- Optionally enable clipboard link detection, protocol associations, a local browser extension API, and Windows widgets
- Select official aria2, aria2-next, or a custom compatible executable

## System requirements

- Windows 10 version 1809 (build 17763) or later
- An x86, x64, or ARM64 device
- An aria2-compatible download engine; see below

## Download engines

OmniDown provides the download manager UI; transfers are handled by a separate aria2-compatible process. Available options:

- [aria2](https://github.com/aria2/aria2): a mature engine supporting HTTP(S), FTP, SFTP, BitTorrent, and Metalink
- [aria2-next](https://github.com/AnInsomniacy/aria2-next): an aria2 JSON-RPC-compatible fork and the default engine type in OmniDown
- Custom engine: a user-supplied executable compatible with aria2 JSON-RPC

The compatibility reference versions are listed at the top of this README. Selecting an engine type does not lock it to that version.

**Download engines are not bundled with OmniDown releases.** Download a Windows executable for your architecture, then go to `Settings → Advanced → aria2 engine` in OmniDown. Select the engine type and import `aria2c.exe` or the appropriate aria2-next Windows executable. OmniDown copies the selected file into the MSIX-managed `%LOCALAPPDATA%\Packages\<package-family-name>\LocalState\engines\aria2\win-<architecture>` directory, so it no longer depends on the original download location. The imported engine is removed when the application is normally uninstalled. You may also make a compatible executable available through `PATH`.

OmniDown connects only to the RPC service it starts itself on `127.0.0.1`. You can change the RPC port and secret in advanced settings.

### Engine setup for development

Engine executables are not checked into Git. For local development, place an executable under `OmniDown/Engines/aria2/win-<architecture>`. Debug builds copy it to the output directory; Release builds and published packages always exclude these binaries. This allows convenient local debugging without accidentally distributing the engine.

For x64 development with aria2-next 3.1.5, import `aria2-next-3.1.5-windows-x86_64.exe` in the app or place it at `OmniDown/Engines/aria2/win-x64/aria2-next.exe`.

OmniDown can check for and install updates to an imported aria2-next engine, but it does not automatically perform the initial engine download. App settings, task cache, and sessions are stored in `%LOCALAPPDATA%\OmniDown`, independently of build output directories. Imported engines live in MSIX `LocalState` and persist across F5/rebuilds under the same package identity, but are removed on normal uninstall. On first launch after an upgrade, engines from the older `%LOCALAPPDATA%\OmniDown\engines` location are migrated into `LocalState`, and the old copies are removed after a successful migration.

### Browser extension

Build the extension locally from the [OmniDown Connect `connect-v2` branch](https://github.com/JordanQD/OmniDown-Extension/tree/connect-v2). In the extension settings, enter the API port and secret from the app's advanced settings. The default port is `16800`. Play an on-demand HLS or DASH stream in your browser, then probe the source and confirm tracks in the extension to add it to the desktop task list.

## Build from source

### Prerequisites

- Visual Studio 2022 with the relevant **Desktop development with C++** and **Universal Windows Platform development** components
- .NET 8 SDK
- Windows 10/11 SDK

### Build

Clone the repository:

```powershell
git clone https://github.com/JordanQD/OmniDown.git
cd OmniDown
```

Restore dependencies and build the solution (x64 example):

```powershell
dotnet restore OmniDown.slnx
dotnet build OmniDown.slnx -p:Platform=x64
```

Alternatively, open `OmniDown.slnx` in Visual Studio, choose your target architecture, and run or package the project.

### Debug and test locally

Open `OmniDown.slnx` in Visual Studio and select **OmniDown (Package)** and the target architecture. **F5** builds, deploys, and attaches the debugger. **Ctrl+F5** deploys and starts the development package for manual testing. Choose `Release` to test with release optimizations. **Ctrl+Shift+B** builds the solution.

The `OmniDown.Dev` development package hides its Start menu entry. After moving the checkout, open the solution from the new location and redeploy. To test actual downloads, follow the [download engine setup](#download-engines) above.

### Build and install an MSIX

In Visual Studio, select **Release**, then right-click **OmniDown → Package and Publish → Create App Packages**. Choose **Sideloading**, select the architecture, and select the `CN=Jordan_QD` signing certificate. Alternatively, run the script from the repository root.

```powershell
.\scripts\package-msix.ps1 -Configuration Release -Architecture x64
```

The script uses the existing `CN=Jordan_QD` certificate from the current user’s certificate store. The signed package ends in `_Jordan_QD.msix` and goes to `artifacts/packages`. Supported architectures are `x64`, `arm64`, and `x86`. Use `-CertPath` to choose a different signing certificate or `-Unsigned` to build an unsigned package for inspection.

Double-click the signed `.msix` or `.msixbundle` on a computer that already trusts the certificate. Trust the public `.cer` certificate once on any other test computer. After installation, launch the release version from Start.

## Project structure

```text
OmniDown/
├─ Controls/        Reusable WinUI controls
├─ Dialogs/         Dialogs, including Add Download
├─ Engines/aria2/   Engine configs and optional local Debug binaries (not committed)
├─ Models/          Download-task and settings models
├─ Pages/           Download and settings pages
├─ Services/        aria2 RPC, engine, notification, tray, and widget services
├─ Strings/         Simplified Chinese and English resources
└─ ViewModels/      Page and control view models
```

## Contributing

Contributions, forks, and continued development by the community are welcome. Please use [Issues](https://github.com/JordanQD/OmniDown/issues) for bug reports and suggestions or submit a pull request for a focused change. Before submitting code, make sure the solution builds successfully and keep each change scoped to a clear purpose.

The project is provided as-is. The original author may not be available to respond promptly or provide ongoing support.

## License

OmniDown's own source code is licensed under the permissive [MIT License](LICENSE). You may use, copy, modify, and redistribute it provided the original copyright and license notices are retained.

The MIT License applies to OmniDown's code only. Neither aria2 nor aria2-next is included in the distribution. Download engines imported by users are separate third-party programs licensed under GNU GPL v2; follow their respective licenses and any applicable third-party dependency terms when downloading, using, or redistributing them.

## Dependencies and acknowledgments

OmniDown's implementation, UI design, and feature planning draw on or use the following open-source projects:

- [files-community/Files](https://github.com/files-community/Files)
- [AnInsomniacy/motrix-next](https://github.com/AnInsomniacy/motrix-next)
- [aria2/aria2](https://github.com/aria2/aria2)
- [AnInsomniacy/aria2-next](https://github.com/AnInsomniacy/aria2-next)
- [Devolutions/UniGetUI](https://github.com/Devolutions/UniGetUI)
- [microsoft/WinUI-Gallery](https://github.com/microsoft/WinUI-Gallery)
- [microsoft/WindowsAppSDK](https://github.com/microsoft/WindowsAppSDK)
- [microsoft/microsoft-ui-xaml](https://github.com/microsoft/microsoft-ui-xaml)
- [CommunityToolkit/Windows](https://github.com/CommunityToolkit/Windows)

## Tracker sources

Built-in tracker source options use these public projects:

- [XIU2/TrackersListCollection](https://github.com/XIU2/TrackersListCollection)
- [ngosang/trackerslist](https://github.com/ngosang/trackerslist)
