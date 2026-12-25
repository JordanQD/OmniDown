[CmdletBinding()]
param(
    [ValidateSet("Release")]
    [string]$Configuration = "Release",
    [ValidateSet("x64", "arm64", "x86")]
    [string]$Architecture = "x64",
    [string]$CertPath = "",
    [string]$CertPassword = "password",
    [switch]$GenerateCert,
    [switch]$Unsigned,
    [switch]$BundleAria2Next,
    [string]$OutputDir = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "OmniDown\OmniDown.csproj"
$manifestPath = Join-Path (Split-Path -Parent $projectPath) "Package.appxmanifest"
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts\packages"
}
$OutputDir = (New-Item -ItemType Directory -Force -Path $OutputDir).FullName

$publisher = "CN=Jordan_QD"
$thumbprint = "85ED171C2C9371C9E8A40B32FF616B3F62F74ACF"
$skipSigning = $Unsigned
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
$signatureLabel = if ($useSharedCertificate) { "Jordan_QD" } elseif ($skipSigning) { "unsigned" } else { "Jordan_QD" }
$outputMsix = Join-Path $OutputDir ("OmniDown_{0}_{1}_{2}_{3}.msix" -f $version, $Configuration, $Architecture, $signatureLabel)
$platform = if ($Architecture -eq "arm64") { "ARM64" } else { $Architecture }
$buildArgs = @(
    "build", $projectPath, "-c", $Configuration, "--nologo", "-v:minimal",
    "-p:Platform=$platform",
    "-p:UseProductionPackageIdentity=true",
    "-p:GenerateAppxPackageOnBuild=true",
    "-p:UapAppxPackageBuildMode=SideloadOnly",
    "-p:AppxBundle=Never",
    "-p:AppxPackageDir=$OutputDir/",
    "-p:AppxPackageOutput=$outputMsix",
    "-p:GenerateTemporaryStoreCertificate=false"
)
if ($BundleAria2Next) {
    $buildArgs += "-p:BundleAria2Next=true"
}
$originalPassword = $env:PackageCertificatePassword
try {
    if ($skipSigning) {
        $buildArgs += "-p:AppxPackageSigningEnabled=false"
    } elseif ($useSharedCertificate) {
        $buildArgs += @("-p:AppxPackageSigningEnabled=true", "-p:PackageCertificateThumbprint=$thumbprint")
    } else {
        $CertPath = (Resolve-Path -LiteralPath $CertPath).Path
        $env:PackageCertificatePassword = $CertPassword
        $buildArgs += @("-p:AppxPackageSigningEnabled=true", "-p:PackageCertificateThumbprint=", "-p:PackageCertificateKeyFile=$CertPath")
    }

    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "MSIX packaging failed (exit code $LASTEXITCODE)."
    }
} finally {
    $env:PackageCertificatePassword = $originalPassword
}

$package = Get-Item -LiteralPath $outputMsix
if ($useSharedCertificate) {
    $signature = Get-AuthenticodeSignature -LiteralPath $package.FullName
    if ($signature.SignerCertificate.Thumbprint -ne $thumbprint -or $signature.Status -ne "Valid") {
        throw "The finished MSIX did not verify with the shared $publisher certificate: $($signature.StatusMessage)"
    }
}

Write-Output "Package: $($package.FullName)"
Write-Output "SHA256: $((Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash)"
