[CmdletBinding()]
param([Parameter(Mandatory = $true)][ValidateNotNullOrEmpty()][string]$PackagePath)
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$resolvedPackage = (Resolve-Path -LiteralPath $PackagePath).Path
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($resolvedPackage)
try {
    $manifestEntry = $archive.GetEntry("AppxManifest.xml")
    if (-not $manifestEntry) { throw "The MSIX package does not contain AppxManifest.xml." }
    $reader = [System.IO.StreamReader]::new($manifestEntry.Open())
    try { [xml]$packageManifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
} finally { $archive.Dispose() }

$publisher = [string]$packageManifest.Package.Identity.Publisher
$packageName = [string]$packageManifest.Package.Identity.Name
if ([string]::IsNullOrWhiteSpace($publisher) -or [string]::IsNullOrWhiteSpace($packageName)) {
    throw "The MSIX manifest must declare Package/Identity Name and Publisher."
}
$testPackage = Join-Path $env:RUNNER_TEMP "Reporta_x64_install_test.msix"
$certificatePath = Join-Path $env:RUNNER_TEMP "Reporta.Package.Test.cer"
$certificate = $null
$installedPackage = $null
$launchedApp = $false
$trustedStores = @("Cert:\LocalMachine\TrustedPeople", "Cert:\LocalMachine\Root")
$dataRoot = Join-Path $env:LOCALAPPDATA "Reporta\AgentData"
$endpointPath = Join-Path $dataRoot "local-api.endpoint.json"
$endpointCandidates = @($endpointPath, (Join-Path $env:ProgramData "PortaAgent\local-api.endpoint.json"), (Join-Path $env:LOCALAPPDATA "PortaAgent\local-api.endpoint.json"))

function Get-ReportaProcess([string]$Name) {
    return Get-Process -Name $Name -ErrorAction SilentlyContinue | Select-Object -First 1
}

function Test-LoopbackPort([int]$Port) {
    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $pending = $client.BeginConnect("127.0.0.1", $Port, $null, $null)
        if (-not $pending.AsyncWaitHandle.WaitOne(150)) { return $false }
        $client.EndConnect($pending)
        return $client.Connected
    } catch {
        return $false
    } finally {
        $client.Dispose()
    }
}

function Find-WindowsSdkSignTool {
    $command = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if ($command -and (Test-Path -LiteralPath $command.Source)) {
        return Get-Item -LiteralPath $command.Source
    }

    $sdkRoots = @(
        (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"),
        (Join-Path $env:ProgramFiles "Windows Kits\10\bin")
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }

    $candidates = foreach ($root in $sdkRoots) {
        Get-ChildItem -LiteralPath $root -Filter "signtool.exe" -File -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.DirectoryName -match "[\\/]x64$" }
    }

    return $candidates |
        Sort-Object {
            $versionText = $_.Directory.Parent.Name
            try { [version]$versionText } catch { [version]"0.0" }
        } -Descending |
        Select-Object -First 1
}

try {
    Copy-Item -LiteralPath $resolvedPackage -Destination $testPackage -Force
    $certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject $publisher -CertStoreLocation "Cert:\CurrentUser\My" -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -NotAfter (Get-Date).AddDays(2)
    Export-Certificate -Cert $certificate -FilePath $certificatePath -Force | Out-Null
    foreach ($store in $trustedStores) { Import-Certificate -FilePath $certificatePath -CertStoreLocation $store | Out-Null }

    $signTool = Find-WindowsSdkSignTool
    if (-not $signTool) {
        $searchedRoots = @(
            (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"),
            (Join-Path $env:ProgramFiles "Windows Kits\10\bin")
        ) -join "; "
        throw "SignTool.exe was not found. Searched PATH and Windows SDK roots: $searchedRoots"
    }
    Write-Host "Using Windows SDK SignTool: $($signTool.FullName)"
    & $signTool.FullName sign /fd SHA256 /sha1 $certificate.Thumbprint /s My $testPackage
    if ($LASTEXITCODE -ne 0) { throw "Signing the disposable MSIX test copy failed (exit $LASTEXITCODE)." }
    Add-AppxPackage -Path $testPackage -ErrorAction Stop
    $installedPackage = Get-AppxPackage -Name $packageName
    if (-not $installedPackage) { throw "Windows did not register the installed package '$packageName'." }
    if ($installedPackage.Publisher -ne $publisher) { throw "Installed package publisher mismatch. Expected '$publisher', got '$($installedPackage.Publisher)'." }
    $appUserModelId = "$($installedPackage.PackageFamilyName)!App"
    Start-Process -FilePath (Join-Path $env:WINDIR "explorer.exe") -ArgumentList "shell:AppsFolder\$appUserModelId"
    $launchedApp = $true

    $deadline = (Get-Date).AddSeconds(90)
    $apiReady = $false
    $apiPort = $null
    $lastPortScan = [DateTime]::MinValue
    while ((Get-Date) -lt $deadline) {
        $controlCenter = Get-ReportaProcess "Porta.ControlCenter"
        $agent = Get-ReportaProcess "ari"
        $userAgent = Get-ReportaProcess "Porta.UserAgent"

        foreach ($candidateEndpointPath in $endpointCandidates) {
            if (Test-Path -LiteralPath $candidateEndpointPath) {
                try {
                    $endpoint = Get-Content -LiteralPath $candidateEndpointPath -Raw | ConvertFrom-Json
                    $candidatePort = [int]$endpoint.Port
                    if ($candidatePort -gt 0 -and (Test-LoopbackPort $candidatePort)) {
                        $response = Invoke-WebRequest -Uri "http://127.0.0.1:$candidatePort/healthz" -TimeoutSec 3 -UseBasicParsing
                        if ($response.StatusCode -eq 200) { $apiReady = $true; $apiPort = $candidatePort; break }
                    }
                } catch { }
            }
        }

        if (-not $apiReady -and ((Get-Date) - $lastPortScan).TotalSeconds -ge 8) {
            $lastPortScan = Get-Date
            foreach ($port in 17887..17950) {
                if (-not (Test-LoopbackPort $port)) { continue }
                try {
                    $response = Invoke-WebRequest -Uri "http://127.0.0.1:$port/healthz" -TimeoutSec 2 -UseBasicParsing
                    if ($response.StatusCode -eq 200) { $apiReady = $true; $apiPort = $port; break }
                } catch { }
            }
        }

        if ($controlCenter -and $agent -and $userAgent -and $apiReady) { break }
        Start-Sleep -Seconds 2
    }

    $controlCenter = Get-ReportaProcess "Porta.ControlCenter"
    $agent = Get-ReportaProcess "ari"
    $userAgent = Get-ReportaProcess "Porta.UserAgent"
    if (-not $controlCenter) { throw "The installed Reporta Control Center is not running after package activation." }
    if (-not $agent) { throw "The installed Reporta background agent is not running after package activation." }
    if (-not $userAgent) { throw "The installed Reporta user-session agent is not running after package activation." }
    if (-not $apiReady) { throw "The installed Reporta local API did not return HTTP 200 from /healthz within 90 seconds." }

    Write-Host "MSIX install and runtime smoke test passed: $($installedPackage.PackageFullName)" -ForegroundColor Green
    Write-Host "Control Center PID: $($controlCenter.Id); agent PID: $($agent.Id); user-agent PID: $($userAgent.Id); local API port: $apiPort (HTTP 200)"
} catch {
    Write-Host "MSIX runtime diagnostics:" -ForegroundColor Yellow
    Write-Host "Data root: $dataRoot"
    $diagnosticPaths = @(
        $endpointPath,
        (Join-Path $dataRoot "security\local-api.runtime.json"),
        (Join-Path $dataRoot "logs\local-api-start-error.log"),
        (Join-Path $dataRoot "control-center.log"),
        (Join-Path $dataRoot "user-agent.log"),
        (Join-Path $env:LOCALAPPDATA "PortaAgent\control-center.log"),
        (Join-Path $env:LOCALAPPDATA "PortaAgent\user-agent.log"),
        (Join-Path $env:ProgramData "PortaAgent\control-center.log"),
        (Join-Path $env:ProgramData "PortaAgent\user-agent.log")
    )
    foreach ($diagnosticPath in $diagnosticPaths) {
        if (Test-Path -LiteralPath $diagnosticPath) {
            Write-Host "--- $diagnosticPath ---" -ForegroundColor Yellow
            Get-Content -LiteralPath $diagnosticPath -Tail 120 | Write-Host
        } else { Write-Host "Not present: $diagnosticPath" }
    }
    foreach ($processName in @("Porta.ControlCenter", "ari", "Porta.UserAgent")) {
        $found = Get-Process -Name $processName -ErrorAction SilentlyContinue
        if ($found) {
            foreach ($item in $found) {
                try {
                    $details = Get-CimInstance Win32_Process -Filter "ProcessId = $($item.Id)" -ErrorAction Stop
                    Write-Host "Process: $($item.ProcessName) PID=$($item.Id) Started=$($item.StartTime) Path=$($details.ExecutablePath) ParentPID=$($details.ParentProcessId) CommandLine=$($details.CommandLine)"
                } catch {
                    Write-Host "Process: $($item.ProcessName) PID=$($item.Id) Started=$($item.StartTime)"
                }
            }
        } else { Write-Host "Process not running: $processName" }
    }
    foreach ($logName in @("Application", "Microsoft-Windows-AppModel-Runtime/Admin", "Microsoft-Windows-AppXDeploymentServer/Operational")) {
        try {
            Write-Host "--- Recent events: $logName ---" -ForegroundColor Yellow
            Get-WinEvent -FilterHashtable @{ LogName = $logName; StartTime = (Get-Date).AddMinutes(-10) } -MaxEvents 30 -ErrorAction Stop |
                Where-Object { $logName -ne "Application" -or $_.ProviderName -match "Application Error|.NET Runtime|Windows Error Reporting" } |
                Select-Object TimeCreated, ProviderName, Id, LevelDisplayName, Message | Format-List | Out-String | Write-Host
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
