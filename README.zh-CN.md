<p align="center">
  <img src="docs/assets/cover-zh.png" alt="OmniDown — 面向 Windows 的原生 WinUI 3 下载管理器" />
</p>

<p align="center">
  <a href="README.md">English</a> · <strong>简体中文</strong>
</p>

<p align="center">
  <a href="https://github.com/JordanQD/OmniDown/releases"><img src="https://img.shields.io/github/v/release/JordanQD/OmniDown?include_prereleases&label=Release" alt="Release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-blue.svg" alt="License: MIT" /></a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20(x64%20%7C%20ARM64)-0078D6.svg" alt="Platform: Windows 10/11 x64 / ARM64" />
  <img src="https://img.shields.io/badge/UI-WinUI%203-512BD4.svg" alt="WinUI 3" />
  <a href="https://github.com/AnInsomniacy/aria2-next/releases/tag/v3.1.5"><img src="https://img.shields.io/badge/Engine-aria2--next%203.1.5-2ea44f.svg" alt="Engine: aria2-next 3.1.5" /></a>
</p>

---

> **OmniDown** 是一款基于 **WinUI 3**、**Windows App SDK**、**C#** 与 **.NET 10** 构建的原生 Windows 下载管理器，通过本地 JSON-RPC 驱动 `aria2-next` / `aria2` 内核完成传输——纯粹的原生 Fluent 体验，非 Electron 或 WebView 套壳。
>
> **欢迎社区共建**：本项目以 MIT 许可证开源，欢迎提交 Issue、Fork 或 Pull Request。

## 界面预览

### 首页

![OmniDown 首页](docs/images/home.png)

### 添加下载

| 普通下载 | 种子下载 |
| --- | --- |
| ![添加普通下载任务](docs/images/add-download-normal.png) | ![添加种子下载任务](docs/images/add-download-torrent.png) |

### 设置

![OmniDown 设置页](docs/images/settings.png)

## 主要特性

### 多协议下载与内核管理
- **全协议支持**：HTTP、HTTPS、FTP、SFTP、磁力链接、`.torrent` 种子及 ED2K（基于 `aria2-next`）。
- **完整任务控制**：新建、暂停、继续、删除、筛选、排序、搜索、任务详情面板、全局与单任务限速、断点续传与会话恢复。
- **深度适配 `aria2-next 3.1.5`**：支持接管浏览器下载前的来源与 `expected-length` 长度校验、移动未完成的 HTTP(S)/BT 任务、为单文件 HTTP(S) 任务更换链接后续传。
- **灵活内核切换**：官方 Release 已开箱内置 `aria2-next 3.1.5`，同时支持切换官方 `aria2`（`1.37.0`）或自定义 JSON-RPC 兼容内核。

### 流媒体与浏览器联动
- **HLS / DASH 点播与直播录制**：支持选轨下载点播流（MP4 / MKV）及直播流录制，可在桌面端直接添加或配合 **[OmniDown Connect](https://github.com/JordanQD/OmniDown-Extension)** 浏览器扩展一键嗅探推送。
- **本地扩展 API**：监听 `127.0.0.1:16800`，支持下载接管、Cookie/请求头转发及 Windows 外观主题同步。

### Windows 11 原生体验
- **Fluent Design 细节**：Mica 材质、深浅色与系统主题自适应、原生 `ListView` 多选、面包屑设置导航及丝滑页面切换动画。
- **轻量后台运行**：独立后台运行时宿主（`AppRuntimeHost`），支持**无窗口静默开机自启**与托盘自动内存回收（后台驻留约 16–33 MB）、原生 Fluent 托盘右键菜单、系统通知、任务栏进度、下载防休眠、协议关联与 Windows 小组件。
- **双轨自动更新**：在 **设置 → 关于** 内置 GitHub Releases 更新器（24 小时静默检查、按流量计费网络避让、后台下载与一键覆盖安装），并同步提供 `.appinstaller` 托管更新。
- **中英双语**：完整支持简体中文与英文界面。

---

## 下载与安装

### 系统要求
- **操作系统**：Windows 10（1809 / Build 17763）或 Windows 11（`x64` 或 `ARM64`）

### 安装步骤
1. **一键双击安装（推荐）**：前往 [GitHub Releases](https://github.com/JordanQD/OmniDown/releases) 单独下载 **`Install-OmniDown.cmd`** 并直接双击运行：
   - 自动识别本机架构（`x64` / `ARM64`），检测并自动补齐 Lite 版缺失的系统运行时（`.NET 10 Desktop Runtime`、`Windows App Runtime 2.7+`、`VC++ v14`，优先 `winget`，回退微软官方签名安装包）；
   - 首次安装自动请求管理员权限导入内置指纹核验的 `CN=Jordan_QD` 公开证书，并通过 `.appinstaller` 安装 **Lite 轻量版**且开启系统自动更新。
   - 如需在线安装离线自包含的 **Full 完整版**：
     ```powershell
     .\Install-OmniDown.cmd -Online -Variant Full
     ```
2. **本地离线安装**：将 `Install-OmniDown.cmd` 与对应架构的 `.msix`（Full 完整版 `OmniDown_*_x64.msix` 或 Lite 轻量版 `OmniDown_*_x64_Lite.msix`）放在同一目录，双击 `Install-OmniDown.cmd` 即可优先本地安装。
3. 如需手动安装或查看图文步骤，请参阅 **[安装教程](docs/INSTALL.md)**。
4. **后续更新**：通过 `.appinstaller` 安装后由 Windows 自动检查更新；也可在应用内 **设置 → 关于** 一键更新（自动匹配当前 Full / Lite 变体），或直接双击新版 `.msix` 覆盖安装（Full 与 Lite 共享包身份，互覆不丢数据）。

---

## 配套浏览器扩展

配合 **[OmniDown Connect](https://github.com/JordanQD/OmniDown-Extension)**（`connect-v2` 分支）可实现浏览器下载接管、站点规则与 HLS/DASH 媒体嗅探。在扩展设置中填写 **设置 → 高级** 里的扩展 API 端口（默认 `16800`）与密钥即可连接。

---

## 从源码构建

### 环境要求
- Windows 10/11（`x64` 或 `ARM64`）
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- Windows App SDK `2.7.2`（通过 NuGet 自动还原）
- Visual Studio 2022/2026（勾选 Windows 应用开发组件）或命令行构建工具

### 构建命令

```powershell
git clone https://github.com/JordanQD/OmniDown.git
cd OmniDown

# 构建 Release（x64 或 ARM64）
dotnet build OmniDown/OmniDown.csproj -c Release -p:Platform=x64 -p:RuntimeIdentifier=win-x64
dotnet build OmniDown/OmniDown.csproj -c Release -p:Platform=ARM64 -p:RuntimeIdentifier=win-arm64
```

### 本地调试内核
内核二进制文件不纳入 Git。本地 Debug 调试时可将 `aria2-next.exe` 放入 `OmniDown/Engines/aria2/win-x64/`（或 `win-arm64/`），也可在应用内 **设置 → 高级 → aria2 引擎** 直接导入。

### 打包 MSIX

```powershell
# 打包已签名的 MSIX（-BundleAria2Next 将本地内核一并打入包中）
pwsh -NoProfile -File ./scripts/package-msix.ps1 -Configuration Release -Architecture x64 -ReleaseFileName -BundleAria2Next
pwsh -NoProfile -File ./scripts/package-msix.ps1 -Configuration Release -Architecture arm64 -ReleaseFileName -BundleAria2Next
```

脚本支持 `-CertPath` / `-CertPassword` 指定自定义证书，或使用 `-Unsigned` 生成未签名检查包。

### 项目结构

```text
OmniDown/
├─ Controls/        可复用 WinUI 3 控件与设置分区
├─ Dialogs/         新建下载与媒体选轨对话框
├─ Engines/aria2/   默认引擎配置与 GPLv2 COPYING 声明
├─ Models/          下载任务与设置数据模型
├─ Pages/           下载页与按需加载的设置页
├─ Services/        后台宿主、aria2 RPC、应用更新器、托盘、小组件与扩展 API
├─ Strings/         英文（en-US）与简体中文（zh-Hans）本地化资源
└─ ViewModels/      页面与面板视图模型
```

---

## 文档与合规

- [安装教程](docs/INSTALL.md)
- [第三方开源声明](THIRD_PARTY_NOTICES.md)
- [开发约束](AGENTS.md)
- [配套浏览器扩展](https://github.com/JordanQD/OmniDown-Extension)

## 开源许可

- **OmniDown** 自身源代码采用 [MIT License](LICENSE) 开源。
- 官方 GitHub Releases 发行包内置了独立子进程运行的 `aria2-next`（通过 JSON-RPC 通信）。`aria2-next` 遵循 **GNU General Public License v2.0 (GPL-2.0)**，每个安装包内均附带其许可证（`COPYING`），且对应版本的完整源码归档（`aria2-next-v*-src.tar.gz`）随每次 Release 同步提供。

## 依赖与致谢

- [aria2/aria2](https://github.com/aria2/aria2) 与 [AnInsomniacy/aria2-next](https://github.com/AnInsomniacy/aria2-next)
- [AnInsomniacy/motrix-next](https://github.com/AnInsomniacy/motrix-next)
- [files-community/Files](https://github.com/files-community/Files) 与 [Devolutions/UniGetUI](https://github.com/Devolutions/UniGetUI)
- [microsoft/WindowsAppSDK](https://github.com/microsoft/WindowsAppSDK)、[microsoft/WinUI-Gallery](https://github.com/microsoft/WinUI-Gallery)、[CommunityToolkit/Windows](https://github.com/CommunityToolkit/Windows) 与 [dotMorten/WinUIEx](https://github.com/dotMorten/WinUIEx)
- 内置 BitTorrent Tracker 列表：[XIU2/TrackersListCollection](https://github.com/XIU2/TrackersListCollection) 与 [ngosang/trackerslist](https://github.com/ngosang/trackerslist)
