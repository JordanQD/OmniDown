# 安装教程

从 [GitHub Releases](../../releases) 下载最新版一键安装脚本 **`Install-OmniDown.cmd`**。OmniDown 同时提供 **Lite 轻量版**（共享系统运行时、体积更小，推荐）与 **Full 完整版**（自包含全部运行时、适合离线环境），两者共享同一包身份，支持互相覆盖升级不丢数据：

| 系统架构 | Lite 轻量版（推荐） | Full 完整版（离线自包含） | 联网更新清单 |
| --- | --- | --- | --- |
| Intel / AMD x64 | `OmniDown_*_x64_Lite.msix` | `OmniDown_*_x64.msix` | `OmniDown_x64_Lite.appinstaller` / `OmniDown_x64.appinstaller` |
| ARM64 | `OmniDown_*_arm64_Lite.msix` | `OmniDown_*_arm64.msix` | `OmniDown_arm64_Lite.appinstaller` / `OmniDown_arm64.appinstaller` |

> 不确定架构？脚本会自动识别本机真实架构，无需手动判断。

## 方式一：单文件双击安装（推荐）

只需下载 **`Install-OmniDown.cmd`** 并**直接双击运行**：

- **仅下载脚本**：自动联网拉取对应架构的最新 **Lite** 官方发布清单，自动检测并补齐缺失的 `.NET 10 Desktop Runtime`、`Windows App Runtime 2.7+`、`VC++ v14`（优先 `winget`，回退微软官方签名直链），完成安装并注册 Windows 系统自动更新。
- **同目录放有本地 `.msix` / `.appinstaller`**：自动优先使用本地文件安装，不重复下载。
- **首次安装证书**：自动请求管理员权限，将脚本内置且经过指纹核验的 `CN=Jordan_QD` 公开证书导入「本地计算机 → 受信任人」，随后回到当前用户身份安装应用。

常用命令行参数（可选）：

```powershell
# 在线安装 Full 离线自包含版
.\Install-OmniDown.cmd -Online -Variant Full

# 指定本地安装包并跳过运行时检测
.\Install-OmniDown.cmd -MsixPath .\OmniDown_0.3.2.0_x64_Lite.msix -SkipRuntimeCheck
```

---

## 方式二：手动安装

### 第一步：安装证书（如果以前已经安装过，可以跳过此步）

> 此步骤需要管理员权限。证书用于签名 MSIX 包，使 Windows 信任该应用。

1. 右击已下载的 `OmniDown_*.msix` 文件，选择“属性”：

    ![安装证书-1](./assets/安装-属性.png)

2. 顶部标签页选择“数字签名”，点击“详细信息”：

    ![安装证书-2](./assets/安装-属性-数字签名.png)

3. 在弹出的窗口中选择“查看证书”：

    ![安装证书-3](./assets/安装-数字签名.png)

4. 点击“安装证书”：

    ![安装证书-4](./assets/安装-证书安装-1.png)

5. 选择证书存储位置：**本地计算机**：

    ![安装证书-5](./assets/安装-证书安装-2.png)

6. 选择将证书放入 **“受信任人”**：

    ![安装证书-6](./assets/安装-证书安装-3.png)
    ![安装证书-7](./assets/安装-证书安装-4.png)

7. 完成安装：

    ![安装证书-8](./assets/安装-证书安装-5.png)

### 第二步：安装应用

双击对应的 `.msix` 文件，点击“安装”即可。

![安装应用](./assets/安装-运行安装程序.png)

或者使用 PowerShell 命令安装：

```powershell
Add-AppxPackage -Path "路径\OmniDown_0.3.1.0_x64.msix"
```

## 更新

- **系统自动更新**：通过 AppInstaller 安装后，Windows 会按照发布清单的设置自动检查更新。
- **应用内更新**：打开 OmniDown 的 **设置 → 关于**，可自动或手动检查、下载并一键覆盖安装新版本。
- **手动更新**：也可从 [GitHub Releases](../../releases) 下载新版 `.msix` 直接双击安装，无需手动卸载旧版本。
