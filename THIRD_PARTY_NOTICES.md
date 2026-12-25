# Third-Party Notices

OmniDown itself is licensed under the MIT License (see `LICENSE`).
Release packages of OmniDown may bundle or depend on the following third-party software components:

---

## aria2 / aria2-next

- **Upstream**: https://github.com/AnInsomniacy/aria2-next (based on https://github.com/aria2/aria2)
- **License**: GNU General Public License v2.0 (GPLv2) — full license text is included in `Engines/aria2/COPYING`.
- **Integration**: OmniDown invokes `aria2-next.exe` as an independent external child process over local JSON-RPC (mere aggregation under GPLv2).
- **Corresponding Source Code**: For every OmniDown release package that bundles `aria2-next.exe`, the exact corresponding `aria2-next` source archive (`aria2-next-v<version>-src.tar.gz`) is distributed alongside the installer on the same GitHub Releases page (https://github.com/JordanQD/OmniDown/releases).

---

## .NET & Windows App SDK / WinUI 3

- **Upstream**: https://github.com/microsoft/WindowsAppSDK, https://github.com/dotnet/runtime
- **License**: MIT License

## Windows Community Toolkit (CommunityToolkit.WinUI)

- **Upstream**: https://github.com/CommunityToolkit/Windows
- **License**: MIT License

## WinUIEx

- **Upstream**: https://github.com/dotMorten/WinUIEx
- **License**: MIT License
