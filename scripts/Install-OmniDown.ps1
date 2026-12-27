<#
.SYNOPSIS
    Automatically trusts the signing certificate embedded in an OmniDown .msix package
    and installs OmniDown for the current user.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\Install-OmniDown.ps1
    powershell -ExecutionPolicy Bypass -File .\Install-OmniDown.ps1 -MsixPath .\OmniDown_0.3.0.0_x64.msix
#>
[CmdletBinding()]
param(
    [string]$MsixPath = "",
    [switch]$ImportCertOnly
)

$ErrorActionPreference = "Stop"

function Resolve-TargetMsix {
    param([string]$RequestedPath)

    if (-not [string]::IsNullOrWhiteSpace($RequestedPath)) {
        if (-not (Test-Path -LiteralPath $RequestedPath -PathType Leaf)) {
            throw "找不到指定的安装包: $RequestedPath"
        }
        return (Resolve-Path -LiteralPath $RequestedPath).Path
    }

    $arch = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "arm64" } else { "x64" }
    $searchDirs = @($PSScriptRoot, (Get-Location).Path) | Where-Object { $_ } | Select-Object -Unique

    foreach ($dir in $searchDirs) {
        $archMatches = Get-ChildItem -LiteralPath $dir -Filter "OmniDown*_$arch*.msix" -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending
        if ($archMatches) {
            return $archMatches[0].FullName
        }

        $anyMatches = Get-ChildItem -LiteralPath $dir -Filter "OmniDown*.msix" -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending
        if ($anyMatches) {
            return $anyMatches[0].FullName
        }
    }

    throw "当前目录未找到 OmniDown*.msix 安装包，请将脚本与 .msix 放在同一目录，或通过 -MsixPath 指定路径。"
}

function Test-CertTrusted {
    param([string]$Thumbprint)

    return (Test-Path -LiteralPath "Cert:\LocalMachine\TrustedPeople\$Thumbprint") -or
           (Test-Path -LiteralPath "Cert:\LocalMachine\Root\$Thumbprint")
}

function Import-MsixCertificate {
    param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Cert)

    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store("TrustedPeople", "LocalMachine")
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try {
        $store.Add($Cert)
    }
    finally {
        $store.Close()
    }
}

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

$resolvedMsix = Resolve-TargetMsix -RequestedPath $MsixPath
Write-Host "安装包: $resolvedMsix" -ForegroundColor Cyan

$signature = Get-AuthenticodeSignature -LiteralPath $resolvedMsix
if ($null -eq $signature -or $null -eq $signature.SignerCertificate) {
    throw "该 MSIX 安装包未包含有效的数字签名证书，无法自动安装。"
}

$cert = $signature.SignerCertificate
$thumbprint = $cert.Thumbprint
Write-Host "签名证书: $($cert.Subject) ($thumbprint)" -ForegroundColor Gray

if ($ImportCertOnly) {
    if (-not (Test-IsAdministrator)) {
        throw "导入受信任人证书需要管理员权限。"
    }
    Import-MsixCertificate -Cert $cert
    Write-Host "已将证书导入到「本地计算机 -> 受信任人」。" -ForegroundColor Green
    exit 0
}

if (Test-CertTrusted -Thumbprint $thumbprint) {
    Write-Host "证书已被当前计算机信任，跳过证书安装。" -ForegroundColor Green
}
else {
    Write-Host "首次安装需要管理员权限将签名证书导入「本地计算机 -> 受信任人」，请在弹窗中点击「是」..." -ForegroundColor Yellow
    if (Test-IsAdministrator) {
        Import-MsixCertificate -Cert $cert
    }
    else {
        $shellExe = (Get-Process -Id $PID).Path
        $argList = @(
            "-NoProfile",
            "-ExecutionPolicy", "Bypass",
            "-File", "`"$PSCommandPath`"",
            "-MsixPath", "`"$resolvedMsix`"",
            "-ImportCertOnly"
        )
        $proc = Start-Process -FilePath $shellExe -ArgumentList $argList -Verb RunAs -Wait -PassThru
        if ($proc.ExitCode -ne 0) {
            throw "证书导入失败或被取消（退出码: $($proc.ExitCode)）。"
        }
    }

    if (-not (Test-CertTrusted -Thumbprint $thumbprint)) {
        throw "证书导入后未在受信任存储中找到，请尝试手动安装证书。"
    }
    Write-Host "证书信任成功。" -ForegroundColor Green
}

Write-Host "正在为当前用户安装 OmniDown..." -ForegroundColor Cyan
Add-AppxPackage -Path $resolvedMsix
Write-Host "OmniDown 安装完成！现在可以从开始菜单打开 OmniDown。" -ForegroundColor Green
