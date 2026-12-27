<#
.SYNOPSIS
    Generates a Windows .appinstaller manifest for a signed OmniDown MSIX package.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$MsixPath,

    [Parameter(Mandatory = $true)]
    [ValidateSet("x64", "arm64")]
    [string]$Architecture,

    [Parameter(Mandatory = $true)]
    [string]$Version,

    [Parameter(Mandatory = $true)]
    [string]$Tag,

    [Parameter(Mandatory = $true)]
    [string]$OutputPath,

    [string]$Repository = "JordanQD/OmniDown",
    [string]$PackageName = "4a0e4208-8be1-4e00-90d0-404bf41c73d8"
)

$ErrorActionPreference = "Stop"

$resolvedMsix = (Resolve-Path -LiteralPath $MsixPath).Path
$msixFileName = [IO.Path]::GetFileName($resolvedMsix)
$appInstallerFileName = [IO.Path]::GetFileName($OutputPath)

$signature = Get-AuthenticodeSignature -LiteralPath $resolvedMsix
$publisher = if ($signature -and $signature.SignerCertificate) {
    $signature.SignerCertificate.Subject
} else {
    "CN=Jordan_QD"
}

$appInstallerUri = "https://github.com/$Repository/releases/latest/download/$appInstallerFileName"
$msixUri = "https://github.com/$Repository/releases/download/$Tag/$msixFileName"

$xml = @"
<?xml version="1.0" encoding="utf-8"?>
<AppInstaller
    xmlns="http://schemas.microsoft.com/appx/appinstaller/2018"
    Version="$Version"
    Uri="$appInstallerUri">
  <MainPackage
      Name="$PackageName"
      Publisher="$publisher"
      Version="$Version"
      ProcessorArchitecture="$Architecture"
      Uri="$msixUri" />
  <UpdateSettings>
    <OnLaunch HoursBetweenUpdateChecks="24" ShowPrompt="true" UpdateBlocksActivation="false" />
    <AutomaticBackgroundTask />
  </UpdateSettings>
</AppInstaller>
"@

$outDir = Split-Path -Parent $OutputPath
if ($outDir) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
}
Set-Content -LiteralPath $OutputPath -Value $xml -Encoding utf8
Write-Output "Generated $OutputPath (Publisher: $publisher, Version: $Version, Arch: $Architecture)"
