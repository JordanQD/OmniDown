<#
.SYNOPSIS
    Installs OmniDown from a local signed MSIX or an official .appinstaller file.
    Trusts only the pinned public OmniDown signing certificate.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\Install-OmniDown.ps1
    powershell -ExecutionPolicy Bypass -File .\Install-OmniDown.ps1 -MsixPath .\OmniDown_0.3.0.0_x64.msix
    powershell -ExecutionPolicy Bypass -File .\Install-OmniDown.ps1 -AppInstallerPath .\OmniDown_x64.appinstaller
    powershell -ExecutionPolicy Bypass -File .\Install-OmniDown.ps1 -Online
#>
[CmdletBinding(DefaultParameterSetName = "Auto")]
param(
    [Parameter(ParameterSetName = "MSIX", Mandatory = $true)]
    [string]$MsixPath,
    [Parameter(ParameterSetName = "AppInstaller", Mandatory = $true)]
    [string]$AppInstallerPath,
    [Parameter(ParameterSetName = "Online", Mandatory = $true)]
    [switch]$Online,
    [Parameter(ParameterSetName = "Certificate", Mandatory = $true)]
    [switch]$ImportCertOnly
)

$ErrorActionPreference = "Stop"
$publisher = "CN=Jordan_QD"
$packageName = "4a0e4208-8be1-4e00-90d0-404bf41c73d8"
$thumbprint = "85ED171C2C9371C9E8A40B32FF616B3F62F74ACF"
$releaseBase = "https://github.com/JordanQD/OmniDown/releases"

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
    # PROCESSOR_ARCHITEW6432 handles a 32-bit process on a 64-bit system.
    $native = if ($env:PROCESSOR_ARCHITEW6432) {
        $env:PROCESSOR_ARCHITEW6432
    } else {
        $env:PROCESSOR_ARCHITECTURE
    }
    # An emulated x64 process on ARM64 can report AMD64; use the CPU's native
    # architecture when available.
    try {
        $cpu = Get-CimInstance -ClassName Win32_Processor | Select-Object -First 1
        if ($cpu.Architecture -eq 12) { return "arm64" }
        if ($cpu.Architecture -eq 9) { return "x64" }
    } catch {
        # Fall back to the native-process environment when WMI is unavailable.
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
    $dirs = @($PSScriptRoot, (Get-Location).Path) | Where-Object { $_ } | Select-Object -Unique
    # Prefer the local package if both formats are present, avoiding a second
    # download. An explicit -AppInstallerPath overrides this preference.
    foreach ($extension in @("msix", "appinstaller")) {
        foreach ($dir in $dirs) {
            $found = Get-ChildItem -LiteralPath $dir -Filter "OmniDown*_$Architecture*.$extension" -File -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTime -Descending
            if ($found) { return $found[0].FullName }
        }
    }
    throw "未找到与 $Architecture 匹配的 OmniDown MSIX 或 AppInstaller。请将下载文件与脚本放在同一目录，或者使用 -Online。"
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
    $expectedUri = "$releaseBase/latest/download/OmniDown_$Architecture.appinstaller"
    if ($main.Count -ne 1 -or $root.GetAttribute("Uri") -cne $expectedUri) {
        throw "AppInstaller 并非 OmniDown 的官方更新通道。"
    }
    $main = $main[0]
    $version = $main.GetAttribute("Version")
    $uri = $main.GetAttribute("Uri")
    $assetPattern = '^' + [regex]::Escape("$releaseBase/download/") + '([A-Za-z0-9._-]+)/OmniDown_' +
        [regex]::Escape($version) + '_' + [regex]::Escape($Architecture) + '\.msix$'
    $match = [regex]::Match($uri, $assetPattern)
    if ($version -notmatch '^\d+\.\d+\.\d+\.\d+$' -or
        $root.GetAttribute("Version") -ne $version -or
        $main.GetAttribute("Name") -cne $packageName -or
        $main.GetAttribute("Publisher") -cne $publisher -or
        $main.GetAttribute("ProcessorArchitecture") -ne $Architecture -or
        -not $match.Success -or $match.Groups[1].Value -in @(".", "..")) {
        throw "AppInstaller 的包标识、架构、版本或下载地址不符合 OmniDown 官方发布格式。"
    }
    return [pscustomobject]@{ Version = $version; PackageUri = $uri; Tag = $match.Groups[1].Value }
}

function Get-AppInstallerForInstall {
    param([string]$LocalPath, [string]$Architecture, [string]$Destination)
    $asset = "OmniDown_$Architecture.appinstaller"
    $source = "$releaseBase/latest/download/$asset"
    $expected = $null
    if ($LocalPath) {
        $expected = Read-OfficialManifestInfo -Path $LocalPath -Architecture $Architecture
        $source = "$releaseBase/download/$($expected.Tag)/$asset"
    }

    # Always retrieve the small official manifest, rather than executing an
    # editable local XML file with potentially modified package/dependency URLs.
    Write-Host "正在获取官方 AppInstaller: $source" -ForegroundColor Cyan
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $source -OutFile $Destination -UseBasicParsing
    $actual = Read-OfficialManifestInfo -Path $Destination -Architecture $Architecture
    if ($expected -and ($actual.Version -ne $expected.Version -or $actual.PackageUri -cne $expected.PackageUri)) {
        throw "本地 AppInstaller 与官方发布内容不一致。请重新下载。"
    }
    Write-Host "将安装 OmniDown $($actual.Version) ($Architecture)。" -ForegroundColor Cyan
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
}

$isAppInstaller = $Online -or ([IO.Path]::GetExtension([string]$target) -eq ".appinstaller")
$tempManifest = $null
try {
    if ($isAppInstaller) {
        $tempManifest = Join-Path ([IO.Path]::GetTempPath()) ("OmniDown-" + [guid]::NewGuid().ToString("N") + ".appinstaller")
        Get-AppInstallerForInstall -LocalPath $target -Architecture $architecture -Destination $tempManifest
    } else {
        Write-Host "本地安装包: $target" -ForegroundColor Cyan
        Assert-MsixSigner -Path $target
    }

    Write-Host "签名证书: $publisher ($thumbprint)" -ForegroundColor Gray
    if (-not (Test-CertTrusted)) {
        Write-Host "首次安装需要管理员权限，将 OmniDown 的公开证书导入「本地计算机 -> 受信任人」；请确认 UAC 弹窗。" -ForegroundColor Yellow
        if (Test-IsAdministrator) {
            Import-OmniDownCertificate -Cert $cert
        } else {
            $shellExe = (Get-Process -Id $PID).Path
            $argList = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ('"{0}"' -f $PSCommandPath), "-ImportCertOnly")
            $proc = Start-Process -FilePath $shellExe -ArgumentList $argList -Verb RunAs -Wait -PassThru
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
