[CmdletBinding()]
param([Parameter(Mandatory = $true)][ValidateNotNullOrEmpty()][string]$PackagePath)
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$resolvedPackage = (Resolve-Path -LiteralPath $PackagePath).Path
$testPackage = Join-Path $env:RUNNER_TEMP "Reporta_x64_install_test.msix"
$certificatePath = Join-Path $env:RUNNER_TEMP "Reporta.Package.Test.cer"
$publisher = "CN=Reporta Package Test"
$packageName = "Reporta.Package.Test"
$certificate = $null
$installedPackage = $null
$launchedApp = $false
$trustedStores = @("Cert:\LocalMachine\TrustedPeople", "Cert:\LocalMachine\Root")
$dataRoot = Join-Path $env:LOCALAPPDATA "Reporta\AgentData"
$endpointPath = Join-Path $dataRoot "local-api.endpoint.json"
$endpointCandidates = @($endpointPath, (Join-Path $env:ProgramData "PortaAgent\\local-api.endpoint.json"), (Join-Path $env:LOCALAPPDATA "PortaAgent\\local-api.endpoint.json"))
try {
    Copy-Item -LiteralPath $resolvedPackage -Destination $testPackage -Force
    $certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject $publisher -CertStoreLocation "Cert:\CurrentUser\My" -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -NotAfter (Get-Date).AddDays(2)
    Export-Certificate -Cert $certificate -FilePath $certificatePath -Force | Out-Null
    foreach ($store in $trustedStores) { Import-Certificate -FilePath $certificatePath -CertStoreLocation $store | Out-Null }
    $sdkRoot = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    $signTool = Get-ChildItem -LiteralPath $sdkRoot -Filter "signtool.exe" -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match "\\x64\\signtool\.exe$" } | Sort-Object { [version]($_.Directory.Parent.Name -replace "[^0-9.]", "") } -Descending | Select-Object -First 1
    if (-not $signTool) { throw "SignTool.exe was not found in the installed Windows SDK." }
    & $signTool.FullName sign /fd SHA256 /sha1 $certificate.Thumbprint /s My $testPackage
    if ($LASTEXITCODE -ne 0) { throw "Signing the disposable MSIX test copy failed (exit $LASTEXITCODE)." }
    Add-AppxPackage -Path $testPackage -ErrorAction Stop
    $installedPackage = Get-AppxPackage -Name $packageName
    if (-not $installedPackage) { throw "Windows did not register the installed package '$packageName'." }
    if ($installedPackage.Publisher -ne $publisher) { throw "Installed package publisher mismatch. Expected '$publisher', got '$($installedPackage.Publisher)'." }
    $appUserModelId = "$($installedPackage.PackageFamilyName)!App"
    Start-Process -FilePath (Join-Path $env:WINDIR "explorer.exe") -ArgumentList "shell:AppsFolder\$appUserModelId"
    $launchedApp = $true
    $deadline = (Get-Date).AddSeconds(60)
    $controlCenter = $null
    $agent = $null
    $apiReady = $false
    while ((Get-Date) -lt $deadline) {
        $controlCenter = Get-Process -Name "Porta.ControlCenter" -ErrorAction SilentlyContinue | Select-Object -First 1
        $agent = Get-Process -Name "ari" -ErrorAction SilentlyContinue | Select-Object -First 1
        foreach ($candidateEndpointPath in $endpointCandidates) {
            if (Test-Path -LiteralPath $candidateEndpointPath) {
                try {
                    $endpoint = Get-Content -LiteralPath $candidateEndpointPath -Raw | ConvertFrom-Json
                    $response = Invoke-WebRequest -Uri "http://127.0.0.1:$($endpoint.Port)/healthz" -TimeoutSec 3 -UseBasicParsing
                    if ($response.StatusCode -eq 200) { $apiReady = $true; break }
                } catch { }
            }
        }
        if (-not $apiReady) {
            foreach ($port in 17887..17950) {
                try {
                    $response = Invoke-WebRequest -Uri "http://127.0.0.1:$port/healthz" -TimeoutSec 1 -UseBasicParsing
                    if ($response.StatusCode -eq 200) { $apiReady = $true; break }
                } catch { }
            }
        }
        if ($controlCenter -and $agent -and $apiReady) { break }
        Start-Sleep -Seconds 2
    }
    foreach ($process in @($controlCenter, $agent)) {
        if ($null -ne $process) {
            $process.Refresh()
            if ($process.HasExited) {
                if ($process.ProcessName -eq "ari") { $agent = $null } else { $controlCenter = $null }
            }
        }
    }
    if (-not $controlCenter) { throw "The installed Reporta Control Center did not launch or exited within 60 seconds." }
    if (-not $agent) { throw "The installed Reporta background agent did not start or exited within 60 seconds." }
    if (-not $apiReady) { throw "The installed Reporta local API did not return a healthy response within 60 seconds." }
    Write-Host "MSIX install and launch smoke test passed: $($installedPackage.PackageFullName)" -ForegroundColor Green
    Write-Host "Control Center PID: $($controlCenter.Id); agent PID: $($agent.Id); local API health: HTTP 200"
} catch {
    Write-Host "MSIX runtime diagnostics:" -ForegroundColor Yellow
    Write-Host "Data root: $dataRoot"
    foreach ($diagnosticPath in @($endpointPath, (Join-Path $dataRoot "security\local-api.runtime.json"), (Join-Path $dataRoot "logs\local-api-start-error.log"))) {
        if (Test-Path -LiteralPath $diagnosticPath) {
            Write-Host "--- $diagnosticPath ---" -ForegroundColor Yellow
            Get-Content -LiteralPath $diagnosticPath -Raw | Write-Host
        } else { Write-Host "Not present: $diagnosticPath" }
    }
    foreach ($processName in @("Porta.ControlCenter", "ari", "Porta.UserAgent")) {
        $found = Get-Process -Name $processName -ErrorAction SilentlyContinue
        if ($found) { $found | Select-Object ProcessName, Id, StartTime, Responding | Format-Table -AutoSize | Out-String | Write-Host }
        else { Write-Host "Process not running: $processName" }
    }
    foreach ($logName in @("Microsoft-Windows-AppModel-Runtime/Admin", "Microsoft-Windows-AppXDeploymentServer/Operational")) {
        try {
            Write-Host "--- Recent events: $logName ---" -ForegroundColor Yellow
            Get-WinEvent -FilterHashtable @{ LogName = $logName; StartTime = (Get-Date).AddMinutes(-10) } -MaxEvents 20 -ErrorAction Stop | Select-Object TimeCreated, Id, LevelDisplayName, Message | Format-List | Out-String | Write-Host
        } catch { Write-Host "Could not read $($logName): $($_.Exception.Message)" }
    }
    throw
} finally {
    if ($launchedApp) {
        foreach ($processName in @("Porta.ControlCenter", "ari", "Porta.UserAgent")) {
            Get-Process -Name $processName -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill() } catch { }; $_.Dispose() }
        }
        Start-Sleep -Seconds 2
    }
    if ($installedPackage) { Remove-AppxPackage -Package $installedPackage.PackageFullName -ErrorAction SilentlyContinue }
    if ($certificate) {
        foreach ($store in $trustedStores) { Remove-Item -LiteralPath (Join-Path $store $certificate.Thumbprint) -Force -ErrorAction SilentlyContinue }
        Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $testPackage, $certificatePath -Force -ErrorAction SilentlyContinue
}
