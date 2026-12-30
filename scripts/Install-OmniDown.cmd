@echo off
setlocal
chcp 65001 >nul
set "OMNIDOWN_CMD_SELF=%~f0"
set "OMNIDOWN_CMD_DIR=%~dp0"
set "OMNIDOWN_TMP_PS1=%TEMP%\OmniDown-Install-%RANDOM%%RANDOM%.ps1"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$c=[IO.File]::ReadAllText($env:OMNIDOWN_CMD_SELF,[Text.UTF8Encoding]::new($false)); $m='# --- '+'OMNIDOWN POWERSHELL PAYLOAD ---'; $i=$c.LastIndexOf($m); if($i -lt 0){exit 1}; [IO.File]::WriteAllText($env:OMNIDOWN_TMP_PS1,$c.Substring($i),[Text.UTF8Encoding]::new($true))"
if errorlevel 1 (
  echo 无法解析安装脚本内容，请重新下载 Install-OmniDown.cmd。
  pause >nul
  exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%OMNIDOWN_TMP_PS1%" %*
set "EXIT_CODE=%ERRORLEVEL%"
del /f /q "%OMNIDOWN_TMP_PS1%" >nul 2>&1
if /i "%~1"=="-ImportCertOnly" exit /b %EXIT_CODE%
echo.
if "%EXIT_CODE%"=="0" (
  echo 按任意键关闭窗口...
) else (
  echo 安装未完成（退出码: %EXIT_CODE%），请查看上方提示。按任意键关闭窗口...
)
pause >nul
exit /b %EXIT_CODE%
# --- OMNIDOWN POWERSHELL PAYLOAD ---
<#
.SYNOPSIS
    Installs OmniDown (Lite or Full) from a local signed MSIX / .appinstaller, or online automatically.
    Double-clicking Install-OmniDown.cmd works out of the box.
.EXAMPLE
    Install-OmniDown.cmd
    Install-OmniDown.cmd -Online
    Install-OmniDown.cmd -Online -Variant Full
    Install-OmniDown.cmd -MsixPath .\OmniDown_0.3.2.0_x64_Lite.msix
#>
[CmdletBinding(DefaultParameterSetName = "Auto")]
param(
    [Parameter(ParameterSetName = "MSIX", Mandatory = $true)]
    [string]$MsixPath,
    [Parameter(ParameterSetName = "AppInstaller", Mandatory = $true)]
    [string]$AppInstallerPath,
    [Parameter(ParameterSetName = "Online", Mandatory = $true)]
    [switch]$Online,
    [Parameter(ParameterSetName = "Auto")]
    [Parameter(ParameterSetName = "Online")]
    [ValidateSet("Lite", "Full")]
    [string]$Variant = "Lite",
    [Parameter(ParameterSetName = "Auto")]
    [Parameter(ParameterSetName = "MSIX")]
    [Parameter(ParameterSetName = "AppInstaller")]
    [Parameter(ParameterSetName = "Online")]
    [switch]$SkipRuntimeCheck,
    [Parameter(ParameterSetName = "Certificate", Mandatory = $true)]
    [switch]$ImportCertOnly
)

$ErrorActionPreference = "Stop"
$publisher = "CN=Jordan_QD"
$packageName = "4a0e4208-8be1-4e00-90d0-404bf41c73d8"
$thumbprint = "85ED171C2C9371C9E8A40B32FF616B3F62F74ACF"
$releaseBase = "https://github.com/JordanQD/OmniDown/releases"
$minWindowsAppRuntimeVersion = [version]"2.7.2.0"

$selfPath = if ($env:OMNIDOWN_CMD_SELF) { $env:OMNIDOWN_CMD_SELF } else { $PSCommandPath }
$scriptDir = if ($env:OMNIDOWN_CMD_DIR) { $env:OMNIDOWN_CMD_DIR.TrimEnd('\') } else { $PSScriptRoot }

# Public DER certificate only; no private key is included.
# Keep this certificate and pin in sync with scripts/package-msix.ps1 on rotation.
$publicCertificate = "MIIDBjCCAe6gAwIBAgIQFSD5uPS08qRK47CKKyc2UDANBgkqhkiG9w0BAQsFADAUMRIwEAYDVQQDDAlKb3JkYW5fUUQwHhcNMjYxMjI1MDg0ODMzWhcNMzYxMjI1MDg1ODMyWjAUMRIwEAYDVQQDDAlKb3JkYW5fUUQwggEiMA0GCSqGSIb3DQEBAQUAA4IBDwAwggEKAoIBAQC6fn4CKQSUVfwEjEi0pB86sC4XosdGQQ7rTCJyDrUc8AJk5SWbnkhWnqJVrhaZm4cYE0t5WdHMQiBymo07rEM/+pm7R8sTacLwaL8CpCBdSkUnIWcNm9P2mSjrcDTXfZr2jzEOnGo7svkrhzlQtR+FRXW7B2YFXUDgOF7CBmxb0k5ry7A8/6+vLtXGVHgDNbGSM8hdVTFlXlmAo6RwabHgVQpMEezD2lWm7zJCYnkiPEx1Ib4OQ+FzIhlhzu+Oec/6Zs1jku03OeNRJHoad1QAjUj1lE7nzww3+q5M+TitZPyYZNb8h5XoMsuiJ1qQmnScynCHegkHFvLIWPkVkPH5AgMBAAGjVDBSMA4GA1UdDwEB/wQEAwIHgDATBgNVHSUEDDAKBggrBgEFBQcDAzAMBgNVHRMBAf8EAjAAMB0GA1UdDgQWBBQ6/kbOGqzJKoVNY3+BJ9Yzs57/gDANBgkqhkiG9w0BAQsFAAOCAQEAqjzAZlfwT/qdzNea5HeVjUeN31f+F5ITg9wdCwRekT6gbJJwMeNsrDw9JMHIA10PAL2ZYlCfQqJoVtiUb23+S5IEKv5ngJpa2cKWO+Sz+oIHgWKwgCKk7ZeMJYozMMhj3j6jsgzleAOWUtHaSF6+iko9Sd2QhI/VgJqvsLUggxgKS2kH9y7+ksT4unOqSNMdhSKWf0bYHS4PUfazW2vQpXw2qr7ftywkYbjfWQ3IFYE1Lr4asjKtpT/YB3jhkhW6MrNmVANJs1nnBxhhj0W5QnjpQsHYsz9S+c5dQcSrJBFdYpTkGyJIJiaH/mu72mD28B+1lQlSvmEZxghtxjLdNA=="

function Get-OmniDownCertificate {
    $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new([Convert]::FromBase64String($publicCertificate))
    $now = Get-Date
    if ($cert.Subject -cne $publisher -or $cert.Thumbprint -ne $thumbprint -or
        $cert.HasPrivateKey -or $cert.NotBefore -gt $now -or $cert.NotAfter -le $now) {
        $cert.Dispose()
        throw "内置签名证书无效或与 OmniDown 的预期证书不一致。请下载最新版安装脚本。"
    }
    return $cert
}

function Get-NativeArchitecture {
    $native = if ($env:PROCESSOR_ARCHITEW6432) {
        $env:PROCESSOR_ARCHITEW6432
    } else {
        $env:PROCESSOR_ARCHITECTURE
    }
    try {
        $cpu = Get-CimInstance -ClassName Win32_Processor | Select-Object -First 1
        if ($cpu.Architecture -eq 12) { return "arm64" }
        if ($cpu.Architecture -eq 9) { return "x64" }
    } catch {
    }
    switch ($native) {
        "ARM64" { return "arm64" }
        "AMD64" { return "x64" }
        default { throw "OmniDown 不支持当前系统架构: $native" }
    }
}

function Resolve-InstallFile {
    param([string]$RequestedPath, [string]$Extension)

    if (-not (Test-Path -LiteralPath $RequestedPath -PathType Leaf)) {
        throw "找不到指定的安装文件: $RequestedPath"
    }
    $resolved = (Resolve-Path -LiteralPath $RequestedPath).Path
    if ([IO.Path]::GetExtension($resolved) -ne $Extension) {
        throw "安装文件类型不正确，应为 ${Extension}: $resolved"
    }
    return $resolved
}

function Find-LocalInstaller {
    param([string]$Architecture)
    $dirs = @($scriptDir, (Get-Location).Path) | Where-Object { $_ } | Select-Object -Unique
    foreach ($extension in @("msix", "appinstaller")) {
        foreach ($dir in $dirs) {
            $found = Get-ChildItem -LiteralPath $dir -Filter "OmniDown*_$Architecture*.$extension" -File -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTime -Descending
            if ($found) { return $found[0].FullName }
        }
    }
    return $null
}

function Test-CertTrusted {
    return (Test-Path -LiteralPath "Cert:\LocalMachine\TrustedPeople\$thumbprint") -or
           (Test-Path -LiteralPath "Cert:\LocalMachine\Root\$thumbprint")
}

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Import-OmniDownCertificate {
    param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Cert)

    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store("TrustedPeople", "LocalMachine")
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try { $store.Add($Cert) }
    finally { $store.Close() }
}

function Assert-MsixSigner {
    param([string]$Path, [switch]$RequireValid)

    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if (-not $signature.SignerCertificate -or
        $signature.SignerCertificate.Subject -cne $publisher -or
        $signature.SignerCertificate.Thumbprint -ne $thumbprint) {
        throw "MSIX 签名证书与 OmniDown 的预期证书不匹配，停止安装。"
    }
    if ($signature.Status -eq "HashMismatch" -or
        ($RequireValid -and $signature.Status -ne "Valid")) {
        throw "MSIX 签名验证失败: $($signature.Status) $($signature.StatusMessage)"
    }
}

function Test-DotNetDesktopRuntime10 {
    $candidates = @()
    $pfDotnet = Join-Path $env:ProgramFiles "dotnet\dotnet.exe"
    if (Test-Path -LiteralPath $pfDotnet) { $candidates += $pfDotnet }
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd -and ($candidates -notcontains $cmd.Source)) { $candidates += $cmd.Source }

    foreach ($exe in $candidates) {
        try {
            $output = & $exe --list-runtimes 2>$null
            if ($LASTEXITCODE -eq 0 -and ($output -match '^Microsoft\.WindowsDesktop\.App\s+10\.')) {
                return $true
            }
        } catch {
        }
    }
    return $false
}

function Test-WindowsAppRuntime27 {
    param([string]$Architecture)
    $expectedArch = if ($Architecture -eq "arm64") { "Arm64" } else { "X64" }
    $framework = Get-AppxPackage -Name "Microsoft.WindowsAppRuntime.2" -ErrorAction SilentlyContinue |
        Where-Object { $_.Architecture -eq $expectedArch -and ([version]$_.Version -ge $minWindowsAppRuntimeVersion) }
    $main = Get-AppxPackage -Name "MicrosoftCorporationII.WinAppRuntime.Main.2" -ErrorAction SilentlyContinue |
        Where-Object { $_.Architecture -eq $expectedArch -and ([version]$_.Version -ge $minWindowsAppRuntimeVersion) }
    $singleton = Get-AppxPackage -Name "MicrosoftCorporationII.WinAppRuntime.Singleton" -ErrorAction SilentlyContinue |
        Where-Object { $_.Architecture -eq $expectedArch }
    return [bool]($framework -and $main -and $singleton)
}

function Test-VcRedistRuntime {
    return (Test-Path -LiteralPath (Join-Path $env:SystemRoot "System32\VCRUNTIME140.dll"))
}

function Assert-MicrosoftSignedInstaller {
    param([string]$Path)
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    if (-not $sig.SignerCertificate -or $sig.Status -ne "Valid" -or
        $sig.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
        throw "下载的官方运行库安装程序签名校验失败（Status: $($sig.Status), Subject: $($sig.SignerCertificate.Subject)），已中止执行。"
    }
}

function Install-RuntimeDependency {
    param(
        [string]$PackageId,
        [string]$DisplayName,
        [string]$Architecture,
        [string]$DirectUrl,
        [string[]]$DirectArgs,
        [string]$FallbackUrl
    )
    $winget = Get-Command winget -ErrorAction SilentlyContinue
    if ($winget) {
        Write-Host "正在通过 winget 安装缺失依赖: $DisplayName ($PackageId, $Architecture)..." -ForegroundColor Yellow
        $args = @(
            "install", "--id", $PackageId, "--exact",
            "--source", "winget",
            "--architecture", $Architecture,
            "--accept-package-agreements", "--accept-source-agreements",
            "--disable-interactivity"
        )
        & $winget.Source @args
        if ($LASTEXITCODE -eq 0) {
            return
        }
        Write-Host "winget 安装未成功（退出码: $LASTEXITCODE），将改用微软官方直链安装程序..." -ForegroundColor Yellow
    } else {
        Write-Host "系统未安装 winget，正在直接下载微软官方安装程序: $DisplayName..." -ForegroundColor Yellow
    }

    $tempExe = Join-Path ([IO.Path]::GetTempPath()) ("OmniDown-Dep-" + [guid]::NewGuid().ToString("N") + ".exe")
    $prevProgress = $ProgressPreference
    try {
        $ProgressPreference = "SilentlyContinue"
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $DirectUrl -OutFile $tempExe -UseBasicParsing
        Assert-MicrosoftSignedInstaller -Path $tempExe
        Write-Host "签名校验通过（Microsoft Corporation），正在安装 $DisplayName..." -ForegroundColor Cyan
        $proc = Start-Process -FilePath $tempExe -ArgumentList $DirectArgs -Wait -PassThru
        if ($proc.ExitCode -notin @(0, 1638, 3010)) {
            throw "安装依赖「$DisplayName」失败（退出码: $($proc.ExitCode)）。请手动安装：$FallbackUrl，或改用 -Online -Variant Full。"
        }
    } finally {
        $ProgressPreference = $prevProgress
        if (Test-Path -LiteralPath $tempExe) {
            Remove-Item -LiteralPath $tempExe -Force -ErrorAction SilentlyContinue
        }
    }
}

function Ensure-LiteRuntimes {
    param([string]$Architecture)

    Write-Host "正在检查 Lite 版所需系统运行时 ($Architecture)..." -ForegroundColor Cyan

    if (-not (Test-VcRedistRuntime)) {
        $vcId = "Microsoft.VCRedist.2015+.$Architecture"
        Install-RuntimeDependency -PackageId $vcId -DisplayName "Visual C++ v14 运行库 ($Architecture)" -Architecture $Architecture `
            -DirectUrl "https://aka.ms/vs/17/release/vc_redist.$Architecture.exe" `
            -DirectArgs @("/install", "/quiet", "/norestart") `
            -FallbackUrl "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist"
    } else {
        Write-Host "  [OK] Visual C++ v14 运行库已就绪" -ForegroundColor Green
    }

    if (-not (Test-DotNetDesktopRuntime10)) {
        Install-RuntimeDependency -PackageId "Microsoft.DotNet.DesktopRuntime.10" -DisplayName ".NET 10 Desktop Runtime ($Architecture)" -Architecture $Architecture `
            -DirectUrl "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-$Architecture.exe" `
            -DirectArgs @("/install", "/quiet", "/norestart") `
            -FallbackUrl "https://dotnet.microsoft.com/download/dotnet/10.0"
        if (-not (Test-DotNetDesktopRuntime10)) {
            throw "未能检测到已安装的 .NET 10 Desktop Runtime ($Architecture)。请重启终端后重试，或改用 -Online -Variant Full。"
        }
    } else {
        Write-Host "  [OK] .NET 10 Desktop Runtime 已就绪" -ForegroundColor Green
    }

    if (-not (Test-WindowsAppRuntime27 -Architecture $Architecture)) {
        Install-RuntimeDependency -PackageId "Microsoft.WindowsAppRuntime.2" -DisplayName "Windows App Runtime 2.7+ ($Architecture)" -Architecture $Architecture `
            -DirectUrl "https://aka.ms/windowsappsdk/2.7/latest/windowsappruntimeinstall-$Architecture.exe" `
            -DirectArgs @("--quiet") `
            -FallbackUrl "https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads"
        if (-not (Test-WindowsAppRuntime27 -Architecture $Architecture)) {
            throw "未能检测到已安装的 Windows App Runtime 2.7+ ($Architecture)。请手动安装后重试，或改用 -Online -Variant Full。"
        }
    } else {
        Write-Host "  [OK] Windows App Runtime 2.7+ 已就绪" -ForegroundColor Green
    }
}

function Read-OfficialManifestInfo {
    param([string]$Path, [string]$Architecture)

    $settings = New-Object System.Xml.XmlReaderSettings
    $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [System.Xml.XmlReader]::Create($Path, $settings)
    try {
        $xml = New-Object System.Xml.XmlDocument
        $xml.XmlResolver = $null
        $xml.Load($reader)
    } finally { $reader.Dispose() }

    $root = $xml.DocumentElement
    if ($root.LocalName -ne "AppInstaller" -or $root.NamespaceURI -notmatch '^http://schemas\.microsoft\.com/appx/appinstaller/(2018|2021)$') {
        throw "不是受支持的 AppInstaller XML 文件。"
    }
    $main = @($root.ChildNodes | Where-Object { $_.LocalName -eq "MainPackage" })
    $expectedFullUri = "$releaseBase/latest/download/OmniDown_$Architecture.appinstaller"
    $expectedLiteUri = "$releaseBase/latest/download/OmniDown_${Architecture}_Lite.appinstaller"
    $manifestUri = $root.GetAttribute("Uri")
    $isLite = $manifestUri -ceq $expectedLiteUri
    if ($main.Count -ne 1 -or (-not $isLite -and $manifestUri -cne $expectedFullUri)) {
        throw "AppInstaller 并非 OmniDown 的官方更新通道。"
    }
    $main = $main[0]
    $version = $main.GetAttribute("Version")
    $uri = $main.GetAttribute("Uri")
    $variantSuffix = if ($isLite) { "_Lite" } else { "" }
    $assetPattern = '^' + [regex]::Escape("$releaseBase/download/") + '([A-Za-z0-9._-]+)/OmniDown_' +
        [regex]::Escape($version) + '_' + [regex]::Escape($Architecture) + [regex]::Escape($variantSuffix) + '\.msix$'
    $match = [regex]::Match($uri, $assetPattern)
    if ($version -notmatch '^\d+\.\d+\.\d+\.\d+$' -or
        $root.GetAttribute("Version") -ne $version -or
        $main.GetAttribute("Name") -cne $packageName -or
        $main.GetAttribute("Publisher") -cne $publisher -or
        $main.GetAttribute("ProcessorArchitecture") -ne $Architecture -or
        -not $match.Success -or $match.Groups[1].Value -in @(".", "..")) {
        throw "AppInstaller 的包标识、架构、版本或下载地址不符合 OmniDown 官方发布格式。"
    }
    return [pscustomobject]@{ Version = $version; PackageUri = $uri; Tag = $match.Groups[1].Value; IsLite = $isLite }
}

function Get-AppInstallerForInstall {
    param([string]$LocalPath, [string]$Architecture, [string]$RequestedVariant, [string]$Destination)

    $variantSuffix = if ($RequestedVariant -eq "Lite") { "_Lite" } else { "" }
    $asset = "OmniDown_${Architecture}${variantSuffix}.appinstaller"
    $source = "$releaseBase/latest/download/$asset"
    $expected = $null
    if ($LocalPath) {
        $expected = Read-OfficialManifestInfo -Path $LocalPath -Architecture $Architecture
        $localSuffix = if ($expected.IsLite) { "_Lite" } else { "" }
        $asset = "OmniDown_${Architecture}${localSuffix}.appinstaller"
        $source = "$releaseBase/download/$($expected.Tag)/$asset"
    }

    Write-Host "正在获取官方 AppInstaller: $source" -ForegroundColor Cyan
    $prevProgress = $ProgressPreference
    try {
        $ProgressPreference = "SilentlyContinue"
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $source -OutFile $Destination -UseBasicParsing
    } finally {
        $ProgressPreference = $prevProgress
    }
    $actual = Read-OfficialManifestInfo -Path $Destination -Architecture $Architecture
    if ($expected -and ($actual.Version -ne $expected.Version -or $actual.PackageUri -cne $expected.PackageUri)) {
        throw "本地 AppInstaller 与官方发布内容不一致。请重新下载。"
    }
    $label = if ($actual.IsLite) { "Lite" } else { "Full" }
    Write-Host "将安装 OmniDown $($actual.Version) ($Architecture, $label)。" -ForegroundColor Cyan
    return $actual
}

$cert = Get-OmniDownCertificate
if ($ImportCertOnly) {
    if (-not (Test-IsAdministrator)) { throw "导入受信任人证书需要管理员权限。" }
    Import-OmniDownCertificate -Cert $cert
    Write-Host "已导入 OmniDown 公开签名证书。" -ForegroundColor Green
    exit 0
}

$architecture = Get-NativeArchitecture
$target = $null
if ($MsixPath) {
    $target = Resolve-InstallFile -RequestedPath $MsixPath -Extension ".msix"
} elseif ($AppInstallerPath) {
    $target = Resolve-InstallFile -RequestedPath $AppInstallerPath -Extension ".appinstaller"
} elseif (-not $Online) {
    $target = Find-LocalInstaller -Architecture $architecture
    if (-not $target) {
        Write-Host "当前目录未找到本地安装包，自动切换为联网安装最新 $Variant 版 ($architecture)..." -ForegroundColor Cyan
        $Online = $true
    }
}

$isAppInstaller = $Online -or ([IO.Path]::GetExtension([string]$target) -eq ".appinstaller")
$tempManifest = $null
try {
    $isLiteInstall = $false
    if ($isAppInstaller) {
        $tempManifest = Join-Path ([IO.Path]::GetTempPath()) ("OmniDown-" + [guid]::NewGuid().ToString("N") + ".appinstaller")
        $manifestInfo = Get-AppInstallerForInstall -LocalPath $target -Architecture $architecture -RequestedVariant $Variant -Destination $tempManifest
        $isLiteInstall = $manifestInfo.IsLite
    } else {
        Write-Host "本地安装包: $target" -ForegroundColor Cyan
        Assert-MsixSigner -Path $target
        $isLiteInstall = [IO.Path]::GetFileNameWithoutExtension($target) -like "*_Lite"
    }

    if ($isLiteInstall -and -not $SkipRuntimeCheck) {
        Ensure-LiteRuntimes -Architecture $architecture
    }

    Write-Host "签名证书: $publisher ($thumbprint)" -ForegroundColor Gray
    if (-not (Test-CertTrusted)) {
        Write-Host "首次安装需要管理员权限，将 OmniDown 的公开证书导入「本地计算机 -> 受信任人」；请确认 UAC 弹窗。" -ForegroundColor Yellow
        if (Test-IsAdministrator) {
            Import-OmniDownCertificate -Cert $cert
        } else {
            $proc = Start-Process -FilePath "cmd.exe" -ArgumentList @("/c", ('""{0}" -ImportCertOnly"' -f $selfPath)) -Verb RunAs -Wait -PassThru
            if ($proc.ExitCode -ne 0) { throw "证书导入失败或被取消（退出码: $($proc.ExitCode)）。" }
        }
        if (-not (Test-CertTrusted)) { throw "导入后未找到受信任的 OmniDown 证书。" }
    } else {
        Write-Host "签名证书已受信任，跳过导入。" -ForegroundColor Green
    }

    Write-Host "正在为当前用户安装 OmniDown..." -ForegroundColor Cyan
    if ($isAppInstaller) {
        Add-AppxPackage -Path $tempManifest -AppInstallerFile
        Write-Host "已通过 AppInstaller 安装并配置系统自动更新。" -ForegroundColor Green
    } else {
        Assert-MsixSigner -Path $target -RequireValid
        Add-AppxPackage -Path $target
    }
    Write-Host "OmniDown 安装完成！现在可以从开始菜单打开 OmniDown。" -ForegroundColor Green
} finally {
    if ($tempManifest -and (Test-Path -LiteralPath $tempManifest)) {
        Remove-Item -LiteralPath $tempManifest -Force -ErrorAction SilentlyContinue
    }
    $cert.Dispose()
}
