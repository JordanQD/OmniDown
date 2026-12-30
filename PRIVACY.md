# Privacy Policy / 隐私政策

*Last updated: 2026-12-30*

## English

OmniDown is a local Windows desktop download manager. We respect your privacy and do **not** collect, transmit, sell, or share any personal data, telemetry, analytics, or crash reports.

### 1. Local Data Storage
All application data stays strictly on your device under the local app data directory, including:
- Application settings and preferences (`settings.json`)
- Download task records and engine session files (`tasks.json`, `aria2.session`)
- Diagnostic logs stored locally for troubleshooting (`logs/`)

You can delete all local data at any time by clearing the app data folder or uninstalling OmniDown.

### 2. Network Connections
OmniDown only initiates network connections required to perform features you explicitly use:
- **Downloads**: Connecting to HTTP/HTTPS/FTP servers, BitTorrent peers/trackers, eD2k servers, or media stream endpoints for links you add.
- **Optional Tracker / Bootstrap Sync**: Fetching public tracker lists or eD2k server lists when enabled in Settings.
- **Optional Update Checks (non-Store builds only)**: Checking GitHub Releases for newer versions when enabled. Store builds receive updates exclusively through Microsoft Store.
- **Local Loopback API**: Listening on `127.0.0.1` only (never exposed externally) for the local `aria2-next` engine RPC and optional OmniDown Connect browser extension integration.

### 3. Third-Party Services & Links
External links (such as GitHub repository, license notices, or user-added download URLs) are governed by their respective websites' privacy policies.

### 4. Contact
If you have questions about this privacy policy, please open an issue at:
https://github.com/JordanQD/OmniDown/issues

---

## 简体中文

OmniDown 是一款本地运行的 Windows 桌面下载管理器。我们尊重您的隐私，**不会**收集、上传、出售或共享任何个人数据、遥测统计、行为分析或崩溃报告。

### 1. 本地数据存储
应用的所有数据仅保存在您的本地设备应用数据目录中，包括：
- 应用设置与偏好配置（`settings.json`）
- 下载任务记录与引擎会话文件（`tasks.json`、`aria2.session`）
- 用于本地排错的运行日志（`logs/`）

您随时可以通过清理应用数据目录或卸载 OmniDown 来完全删除这些本地数据。

### 2. 网络连接说明
OmniDown 仅在您主动使用对应功能时发起必要的网络连接：
- **文件下载**：连接您手动添加的 HTTP/HTTPS/FTP 下载源、BitTorrent 节点/Tracker、eD2k 服务器或流媒体地址。
- **可选 Tracker / 服务器列表同步**：仅在设置中开启时，从公开列表同步 BitTorrent Tracker 或 eD2k 服务器列表。
- **可选更新检查（仅限非 Microsoft Store 版本）**：检查 GitHub Releases 是否有新版本；Microsoft Store 版本仅通过微软商店更新。
- **本地回环通信**：仅监听本机 `127.0.0.1`（不对外网暴露），用于与本地 `aria2-next` 引擎及可选的 OmniDown Connect 浏览器扩展通信。

### 3. 第三方链接
您通过应用访问的外部链接（如 GitHub 仓库、许可证页面或自行添加的下载地址）受对应网站的隐私政策约束。

### 4. 联系方式
如对本隐私政策有任何疑问，请通过 GitHub Issues 联系我们：
https://github.com/JordanQD/OmniDown/issues
