[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$PackagePath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$resolvedPackage = (Resolve-Path -LiteralPath $PackagePath).Path
$testPackage = Join-Path $env:RUNNER_TEMP "Reporta_x64_install_test.msix"
$certificatePath = Join-Path $env:RUNNER_TEMP "Reporta.Package.Test.cer"
$publisher = "CN=Reporta Package Test"
$packageName = "Reporta.Package.Test"
$certificate = $null
$installedPackage = $null
$trustedStores = @(
    "Cert:\LocalMachine\TrustedPeople",
    "Cert:\LocalMachine\Root"
)

try {
    Copy-Item -LiteralPath $resolvedPackage -Destination $testPackage -Force

    $certificate = New-SelfSignedCertificate `
        -Type CodeSigningCert `
        -Subject $publisher `
        -CertStoreLocation "Cert:\CurrentUser\My" `
        -KeyAlgorithm RSA `
        -KeyLength 2048 `
        -HashAlgorithm SHA256 `
        -NotAfter (Get-Date).AddDays(2)

    Export-Certificate -Cert $certificate -FilePath $certificatePath -Force | Out-Null
    foreach ($store in $trustedStores) {
        Import-Certificate -FilePath $certificatePath -CertStoreLocation $store | Out-Null
    }

    $sdkRoot = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    $signTool = Get-ChildItem -LiteralPath $sdkRoot -Filter "signtool.exe" -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match "\\x64\\signtool\.exe$" } |
        Sort-Object { [version]($_.Directory.Parent.Name -replace "[^0-9.]", "") } -Descending |
        Select-Object -First 1

    if (-not $signTool) {
        throw "SignTool.exe was not found in the installed Windows SDK."
    }

    & $signTool.FullName sign /fd SHA256 /sha1 $certificate.Thumbprint /s My $testPackage
    if ($LASTEXITCODE -ne 0) {
        throw "Signing the disposable MSIX test copy failed (exit $LASTEXITCODE)."
    }

    Add-AppxPackage -Path $testPackage -ErrorAction Stop
    $installedPackage = Get-AppxPackage -Name $packageName
    if (-not $installedPackage) {
        throw "Windows did not register the installed package '$packageName'."
    }

    if ($installedPackage.Publisher -ne $publisher) {
        throw "Installed package publisher mismatch. Expected '$publisher', got '$($installedPackage.Publisher)'."
    }

    Write-Host "MSIX install smoke test passed: $($installedPackage.PackageFullName)" -ForegroundColor Green
}
finally {
    if ($installedPackage) {
        Remove-AppxPackage -Package $installedPackage.PackageFullName -ErrorAction SilentlyContinue
    }

    if ($certificate) {
        foreach ($store in $trustedStores) {
            Remove-Item -LiteralPath (Join-Path $store $certificate.Thumbprint) -Force -ErrorAction SilentlyContinue
        }
        Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -Force -ErrorAction SilentlyContinue
    }

    Remove-Item -LiteralPath $testPackage, $certificatePath -Force -ErrorAction SilentlyContinue
}
