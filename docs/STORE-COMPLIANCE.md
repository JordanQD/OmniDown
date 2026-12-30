# Microsoft Store 合规与上架指南

本文档记录 `msstore` 分支针对 Microsoft Store 审核政策的合规改造及上架前操作清单。

## 一、已完成的合规改造（`OMNIDOWN_STORE_BUILD`）

1. **政策 10.2.5（禁止商店外自更新与下载可执行文件）**
   - 应用本体 GitHub Releases 更新器（启动静默检查 + 设置→关于页更新卡片）在 `OMNIDOWN_STORE_BUILD` 下完全禁用并隐藏。
   - `aria2-next` 内核在线下载更新（启动检查 `CheckEngineUpdateAsync` + 设置→高级页手动检查与自动更新内核开关）在 `OMNIDOWN_STORE_BUILD` 下完全禁用并隐藏。
   - 上架包固定使用 `-BundleAria2Next` 内置随版本审核的 `aria2-next.exe`。
2. **运行时与签名约束**
   - `-StoreUpload` 产出未签名 `.msix` / `.msixupload`（由 Microsoft Store 自动签名）。
   - 保持 `.NET 10` 自包含（`SelfContained=true`），同时 `WindowsAppSDKSelfContained=false` 交由 Microsoft Store 托管 `Microsoft.WindowsAppRuntime.2` 框架包，兼顾兼容与体积（x64 约 59 MiB + 引擎约 7.6 MiB）。
3. **最小能力与开机自启**
   - [Package.Store.appxmanifest](../OmniDown/Package.Store.appxmanifest) 仅声明 WinUI 3 桌面应用标准的 `rescap:runFullTrust`，未引入多余受限能力。
   - `StartupTask` 默认 `Enabled="false"`，仅在用户手动开启时生效。
4. **隐私政策与开源许可**
   - 仓库根目录已提供双语 [PRIVACY.md](../PRIVACY.md)，且应用内「设置 → 关于」已新增隐私政策、许可证与第三方声明（含 GPLv2 `aria2-next`）直达链接。

---

## 二、Partner Center 上架前必做步骤

1. **填写微软分配的商店包身份**
   在 Partner Center 创建应用后，打开 `Product management → Product Identity`，将以下 3 项填入 [Package.Store.appxmanifest](../OmniDown/Package.Store.appxmanifest)：
   - `Identity/@Name`（Package/Identity/Name）
   - `Identity/@Publisher`（Package/Identity/Publisher）
   - `Properties/PublisherDisplayName`

2. **准备双架构 `aria2-next.exe` 并构建 Store 上传包**
   将对应架构的 `aria2-next.exe` 放入：
   - `OmniDown/Engines/aria2/win-x64/aria2-next.exe`
   - `OmniDown/Engines/aria2/win-arm64/aria2-next.exe`

   运行打包命令（输出至 `artifacts/store/`）：
   ```powershell
   pwsh -NoProfile -File ./scripts/package-msix.ps1 -Configuration Release -Architecture x64 -StoreUpload -BundleAria2Next -ReleaseFileName -OutputDir ./artifacts/store
   pwsh -NoProfile -File ./scripts/package-msix.ps1 -Configuration Release -Architecture ARM64 -StoreUpload -BundleAria2Next -ReleaseFileName -OutputDir ./artifacts/store
   ```

3. **本地 WACK 认证自检**
   使用 **Windows App Certification Kit (WACK)** 对生成的 `.msixupload` 执行完整本地验证，确保 0 失败项后再提交。

4. **隐私政策 URL**
   在 Partner Center 商店信息页填写：
   `https://github.com/JordanQD/OmniDown/blob/master/PRIVACY.md`

---

## 三、Partner Center 审核说明模板（Notes for Certification）

可直接粘贴至提交表单的 **Notes for Certification**：

> OmniDown is an open-source, native WinUI 3 download manager for Windows powered by the bundled `aria2-next` engine (GPLv2; license and third-party notices included inside the package and linked in Settings -> About).
>
> - **Why `runFullTrust` is declared**: Required for a WinUI 3 desktop application to spawn and manage the bundled local `aria2-next` download engine over loopback (`127.0.0.1`), write downloaded files to user-selected directories, provide a native system tray icon, and host the Windows Widgets COM provider (`-widgetserver`).
> - **No self-update in Store build**: Both application self-update and engine binary online update are disabled in Store builds (`OMNIDOWN_STORE_BUILD`). All updates are delivered exclusively through Microsoft Store.
> - **No telemetry / no account required**: OmniDown works completely offline/locally without login and collects no personal data.
> - **Protocol handlers (`magnet`, `ed2k`, `thunder`, `omnidown`)**: Standard download link handlers for legitimate general-purpose file transfers (such as open-source software distributions and Linux ISOs).
