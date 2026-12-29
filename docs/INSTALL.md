# 安装教程

从 [GitHub Releases](../../releases) 下载最新版安装脚本 `Install-OmniDown.ps1`。如果希望同时下载安装文件，请根据电脑架构选择以下任意一种：

| 系统架构 | 本地安装（MSIX） | 联网安装（AppInstaller） |
| --- | --- | --- |
| Intel / AMD x64 | `OmniDown_*_x64.msix` | `OmniDown_x64.appinstaller` |
| ARM64 | `OmniDown_*_arm64.msix` | `OmniDown_arm64.appinstaller` |

> 不确定架构？脚本会自动识别。也可以在 **设置 → 系统 → 系统信息** 查看「系统类型」。

## 方式一：一键脚本安装（推荐）

将脚本与对应架构的 MSIX 或 AppInstaller 放在**同一个文件夹**，在该文件夹内右键选择「在终端中打开」，运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-OmniDown.ps1
```

- MSIX：离线安装。若两种文件同时存在，默认优先使用本地 MSIX。
- AppInstaller：联网获取对应的官方发布清单，由 Windows 下载安装并注册系统自动更新。
- 首次安装会请求管理员权限，将脚本内置、经过指纹核验的公开签名证书导入「本地计算机 → 受信任人」，随后为当前用户完成安装。

如果只下载了脚本，也可以直接联网安装最新版本，无需自行选择架构：

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-OmniDown.ps1 -Online
```

若同一文件夹存在多个安装文件，可用 `-MsixPath` 或 `-AppInstallerPath` 指定文件。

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
