# 安装教程

从 [GitHub Releases](../../releases) 下载最新版本的 `.msix` 安装包，请根据电脑的 CPU 架构选择对应文件：

- **常规 Intel / AMD 电脑（绝大多数设备）**：下载 `OmniDown_*_x64.msix`
- **骁龙 / ARM64 电脑（如 Surface Pro X、Copilot+ PC 等）**：下载 `OmniDown_*_arm64.msix`

> 不确定架构？打开 **设置 → 系统 → 系统信息**，查看「系统类型」：显示「基于 x64 的处理器」选 `x64`，显示「基于 ARM 的处理器」选 `arm64`。

## 方式一：一键脚本安装（推荐）

从 [GitHub Releases](../../releases) 同时下载对应架构的 `.msix` 安装包和 `Install-OmniDown.ps1` 到**同一个文件夹**，在该文件夹内右键选择「在终端中打开」，运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-OmniDown.ps1
```

脚本会自动识别安装包、在首次安装时请求管理员权限将内置证书导入「本地计算机 → 受信任人」，然后为当前用户完成安装。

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

- **应用内更新（推荐）**：打开 OmniDown 的 **设置 → 关于**，可自动或手动检查、下载并一键覆盖安装新版本。
- **手动更新**：也可从 [GitHub Releases](../../releases) 下载新版 `.msix` 直接双击安装，无需手动卸载旧版本。
