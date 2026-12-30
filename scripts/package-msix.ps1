[CmdletBinding()]
param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [ValidateSet("x64", "arm64", "ARM64", "x86")]
    [string]$Architecture = "x64",
    [ValidateSet("Full", "Lite")]
    [string]$Variant = "Full",
    [string]$CertPath = "",
    [string]$CertPassword = "password",
    [switch]$GenerateCert,
    [switch]$Unsigned,
    [switch]$StoreUpload,
    [switch]$BundleAria2Next,
    [switch]$ReleaseFileName,
    [string]$OutputDir = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "OmniDown\OmniDown.csproj"
$manifestFileName = if ($StoreUpload) { "Package.Store.appxmanifest" } else { "Package.appxmanifest" }
$manifestPath = Join-Path (Split-Path -Parent $projectPath) $manifestFileName
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts\packages"
}
$OutputDir = (New-Item -ItemType Directory -Force -Path $OutputDir).FullName

$publisher = "CN=Jordan_QD"
$thumbprint = "85ED171C2C9371C9E8A40B32FF616B3F62F74ACF"
$skipSigning = $Unsigned -or $StoreUpload
$useSharedCertificate = -not ($skipSigning -or $GenerateCert -or $CertPath)
if ($useSharedCertificate) {
    $certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$thumbprint" -ErrorAction SilentlyContinue
    $now = Get-Date
    if (-not $certificate -or -not $certificate.HasPrivateKey -or $certificate.Subject -ne $publisher -or
        $certificate.NotBefore -gt $now -or $certificate.NotAfter -le $now) {
        throw "A valid $publisher signing certificate with thumbprint $thumbprint is required in CurrentUser\My. Use -CertPath to select another certificate."
    }
} elseif (-not $skipSigning -and $GenerateCert -and -not $CertPath) {
    $CertPath = Join-Path $OutputDir "OmniDown-QD-Test.pfx"
    & winapp cert generate --publisher $publisher --output $CertPath --password $CertPassword --if-exists skip --export-cer
    if ($LASTEXITCODE -ne 0) {
        throw "winapp cert generate failed (exit code $LASTEXITCODE)."
    }
}

[xml]$manifest = Get-Content -Raw -LiteralPath $manifestPath
$version = $manifest.Package.Identity.Version
$archFileTag = $Architecture.ToLowerInvariant()
$platform = if ($archFileTag -eq "arm64") { "ARM64" } else { $archFileTag }

$variantSuffix = if ($StoreUpload) {
    "_Store"
} elseif ($Variant -eq "Lite") {
    "_Lite"
} else {
    ""
}
$signatureSuffix = if ($Unsigned -and -not $StoreUpload) { "_unsigned" } else { "" }

$outputMsix = if ($ReleaseFileName) {
    Join-Path $OutputDir ("OmniDown_{0}_{1}{2}{3}.msix" -f $version, $archFileTag, $variantSuffix, $signatureSuffix)
} else {
    Join-Path $OutputDir ("OmniDown_{0}_{1}_{2}{3}{4}.msix" -f $version, $Configuration, $archFileTag, $variantSuffix, $signatureSuffix)
}

$selfContainedProp = if ($StoreUpload) { "true" } elseif ($Variant -eq "Lite") { "false" } else { "true" }
$buildMode = if ($StoreUpload) { "StoreUpload" } else { "SideloadOnly" }

$buildArgs = @(
    "build", $projectPath, "-c", $Configuration, "--nologo", "-v:minimal",
    "-p:Platform=$platform",
    "-p:RuntimeIdentifier=win-$archFileTag",
    "-p:OmniDownSelfContained=$selfContainedProp",
    "-p:UseProductionPackageIdentity=true",
    "-p:GenerateAppxPackageOnBuild=true",
    "-p:UapAppxPackageBuildMode=$buildMode",
    "-p:AppxBundle=Never",
    "-p:AppxPackageDir=$OutputDir/",
    "-p:AppxPackageOutput=$outputMsix",
    "-p:GenerateTemporaryStoreCertificate=false"
)
if ($StoreUpload) {
    $buildArgs += "-p:OmniDownStoreBuild=true"
}
if ($BundleAria2Next) {
    $buildArgs += "-p:BundleAria2Next=true"
}

$originalPassword = $env:PackageCertificatePassword
$importedThumbprint = $null
try {
    if ($skipSigning) {
        $buildArgs += "-p:AppxPackageSigningEnabled=false"
    } elseif ($useSharedCertificate) {
        $buildArgs += @("-p:AppxPackageSigningEnabled=true", "-p:PackageCertificateThumbprint=$thumbprint")
    } else {
        $CertPath = (Resolve-Path -LiteralPath $CertPath).Path
        $securePwd = ConvertTo-SecureString -String $CertPassword -Force -AsPlainText
        $importedCert = Import-PfxCertificate -FilePath $CertPath -CertStoreLocation "Cert:\CurrentUser\My" -Password $securePwd
        $importedThumbprint = $importedCert.Thumbprint
        Write-Output "Imported signing certificate: $($importedCert.Subject) (Thumbprint: $importedThumbprint)"
        $buildArgs += @("-p:AppxPackageSigningEnabled=true", "-p:PackageCertificateThumbprint=$importedThumbprint", "-p:PackageCertificateKeyFile=")
    }

    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "MSIX packaging failed (exit code $LASTEXITCODE)."
    }
} finally {
    $env:PackageCertificatePassword = $originalPassword
    if ($importedThumbprint) {
        Remove-Item -LiteralPath "Cert:\CurrentUser\My\$importedThumbprint" -ErrorAction SilentlyContinue
    }
}

$package = Get-Item -LiteralPath $outputMsix
if ($useSharedCertificate) {
    $signature = Get-AuthenticodeSignature -LiteralPath $package.FullName
    if ($signature.SignerCertificate.Thumbprint -ne $thumbprint -or $signature.Status -ne "Valid") {
        throw "The finished MSIX did not verify with the shared $publisher certificate: $($signature.StatusMessage)"
    }
} elseif (-not $skipSigning) {
    $signature = Get-AuthenticodeSignature -LiteralPath $package.FullName
    if (-not $signature.SignerCertificate) {
        throw "The finished MSIX is not signed: $($signature.StatusMessage)"
    }
    Write-Output "Signer: $($signature.SignerCertificate.Subject) (Thumbprint: $($signature.SignerCertificate.Thumbprint), Status: $($signature.Status))"
}

Write-Output "Variant: $(if ($StoreUpload) { 'StoreUpload' } else { $Variant })"
Write-Output "Package: $($package.FullName) ($([Math]::Round($package.Length / 1MB, 2)) MiB)"
Write-Output "SHA256: $((Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash)"
