[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$PackageIdentityName,

    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$Publisher,

    [string]$PublisherDisplayName = "Reporta",

    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$packageRoot = Join-Path $repoRoot "artifacts\msix"
$layout = Join-Path $packageRoot "layout"
$publishRoot = Join-Path $packageRoot "publish"
$manifestTemplate = Join-Path $PSScriptRoot "Package.appxmanifest"
$iconSource = Join-Path $repoRoot "src\Porta.ControlCenter\Assets\PortaAppIcon.png"

function Invoke-DotNetPublish {
    param([string]$Project, [string]$OutputDirectory, [string]$ExpectedExe)

    dotnet publish (Join-Path $repoRoot $Project) -c $Configuration -r win-x64 --self-contained -o $OutputDirectory /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true /p:DebugType=None /p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for $Project (exit $LASTEXITCODE)."
    }

    $exe = Join-Path $OutputDirectory $ExpectedExe
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw "Expected publish output was not created: $exe"
    }
}

function New-PackageImage {
    param(
        [string]$Source,
        [string]$Destination,
        [int]$Width,
        [int]$Height
    )

    $sourceImage = [System.Drawing.Image]::FromFile($Source)
    $bitmap = New-Object System.Drawing.Bitmap($Width, $Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([System.Drawing.Color]::FromArgb(255, 27, 31, 42))
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

        $scale = [Math]::Min($Width / [double]$sourceImage.Width, $Height / [double]$sourceImage.Height)
        $drawWidth = [int][Math]::Round($sourceImage.Width * $scale)
        $drawHeight = [int][Math]::Round($sourceImage.Height * $scale)
        $x = [int](($Width - $drawWidth) / 2)
        $y = [int](($Height - $drawHeight) / 2)
        $graphics.DrawImage($sourceImage, $x, $y, $drawWidth, $drawHeight)
        $bitmap.Save($Destination, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
        $sourceImage.Dispose()
    }
}

if (-not (Test-Path -LiteralPath $manifestTemplate)) { throw "Package manifest template is missing." }
if (-not (Test-Path -LiteralPath $iconSource)) { throw "Existing Reporta application icon is missing: $iconSource" }

$makeAppx = Get-ChildItem (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin") -Filter "MakeAppx.exe" -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "\\x64\\MakeAppx\.exe$" } |
    Sort-Object { [version]($_.Directory.Parent.Name -replace "[^0-9.]", "") } -Descending |
    Select-Object -First 1
if (-not $makeAppx) { throw "MakeAppx.exe was not found. Install the Windows 10/11 SDK (free) and retry." }

if (Test-Path $packageRoot) { Remove-Item $packageRoot -Recurse -Force }
New-Item -ItemType Directory -Path $layout, $publishRoot -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $layout "Assets") -Force | Out-Null

Write-Host "Publishing the existing three Reporta executables..." -ForegroundColor Cyan
Invoke-DotNetPublish "src\Porta.ControlCenter\Porta.ControlCenter.csproj" (Join-Path $publishRoot "control-center") "Porta.ControlCenter.exe"

# .NET single-file publishing creates a native apphost executable. Embed the
# DPI manifest into that EXE explicitly; the C# project manifest setting alone
# does not guarantee the manifest is present in the native apphost inspected by WACK.
$controlCenterExe = Join-Path $publishRoot "control-center\Porta.ControlCenter.exe"
$controlCenterManifest = Join-Path $repoRoot "src\Porta.ControlCenter\app.manifest"
$manifestTool = Get-ChildItem (Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin") -Filter "mt.exe" -Recurse -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match "\\\\x64\\\\mt\\.exe$" } |
    Sort-Object { [version]($_.Directory.Parent.Name -replace "[^0-9.]", "") } -Descending |
    Select-Object -First 1
if (-not $manifestTool) { throw "The x64 Windows SDK Manifest Tool (mt.exe) was not found." }

& $manifestTool.FullName "-manifest" $controlCenterManifest "-outputresource:$controlCenterExe;#1"
if ($LASTEXITCODE -ne 0) { throw "Embedding the DPI manifest failed (exit $LASTEXITCODE)." }

$manifestCheck = Join-Path $env:TEMP "Reporta.ControlCenter.embedded.manifest.xml"
& $manifestTool.FullName "-inputresource:$controlCenterExe;#1" "-out:$manifestCheck"
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $manifestCheck)) {
    throw "Could not verify the embedded Control Center manifest."
}
$embeddedManifestText = Get-Content -LiteralPath $manifestCheck -Raw
if ($embeddedManifestText -notmatch "PerMonitorV2") {
    throw "The Control Center executable does not contain the PerMonitorV2 DPI declaration."
}
Write-Host "Verified PerMonitorV2 manifest embedded in Control Center executable." -ForegroundColor Green

Invoke-DotNetPublish "src\Porta.Agent.Service\Porta.Agent.Service.csproj" (Join-Path $publishRoot "agent") "ari.exe"
Invoke-DotNetPublish "src\Porta.UserAgent\Porta.UserAgent.csproj" (Join-Path $publishRoot "user-agent") "Porta.UserAgent.exe"

Copy-Item (Join-Path $publishRoot "control-center\Porta.ControlCenter.exe") $layout
Copy-Item (Join-Path $publishRoot "agent\ari.exe") $layout
Copy-Item (Join-Path $publishRoot "user-agent\Porta.UserAgent.exe") $layout

Write-Host "Generating package logo assets from the existing app icon..." -ForegroundColor Cyan
Add-Type -AssemblyName System.Drawing
New-PackageImage $iconSource (Join-Path $layout "Assets\Square44x44Logo.png") 44 44
New-PackageImage $iconSource (Join-Path $layout "Assets\Square150x150Logo.png") 150 150
New-PackageImage $iconSource (Join-Path $layout "Assets\StoreLogo.png") 50 50
New-PackageImage $iconSource (Join-Path $layout "Assets\SplashScreen.png") 620 300

[xml]$project = Get-Content (Join-Path $repoRoot "src\Porta.ControlCenter\Porta.ControlCenter.csproj")
$versionText = [string]$project.Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($versionText)) { throw "Could not read the app version from Porta.ControlCenter.csproj." }
try {
    $version = [version]$versionText
    $packageVersion = "{0}.{1}.{2}.{3}" -f $version.Major, $version.Minor, $version.Build, ([Math]::Max(0, $version.Revision))
}
catch {
    throw "The app version '$versionText' is not a valid MSIX version."
}

$manifestText = Get-Content -LiteralPath $manifestTemplate -Raw
$manifestText = $manifestText.Replace("__PACKAGE_IDENTITY_NAME__", $PackageIdentityName)
$manifestText = $manifestText.Replace("__PACKAGE_PUBLISHER__", $Publisher)
$manifestText = $manifestText.Replace("__PACKAGE_VERSION__", $packageVersion)
$manifestText = $manifestText.Replace("__PUBLISHER_DISPLAY_NAME__", $PublisherDisplayName)
$resolvedManifest = Join-Path $layout "AppxManifest.xml"
Set-Content -LiteralPath $resolvedManifest -Value $manifestText -Encoding UTF8

# Fail early on unresolved tokens and malformed XML before MakeAppx sees the layout.
if ($manifestText -match "__[A-Z0-9_]+__") { throw "The package manifest still contains unresolved identity tokens." }
$null = [xml]$manifestText

$packagePath = Join-Path $packageRoot "Reporta_x64.msix"
Write-Host "Creating unsigned MSIX package..." -ForegroundColor Cyan
& $makeAppx.FullName pack /d $layout /p $packagePath /o
if ($LASTEXITCODE -ne 0) { throw "MakeAppx failed (exit $LASTEXITCODE)." }


# Partner Center recommends an .msixupload container. It is a ZIP containing the
# package(s); a public-symbol package (.appxsym) is optional and omitted in this first pass.
$uploadZipPath = Join-Path $packageRoot "Reporta_x64.msixupload.zip"
$uploadPath = Join-Path $packageRoot "Reporta_x64.msixupload"
if (Test-Path -LiteralPath $uploadZipPath) { Remove-Item -LiteralPath $uploadZipPath -Force }
if (Test-Path -LiteralPath $uploadPath) { Remove-Item -LiteralPath $uploadPath -Force }
Compress-Archive -LiteralPath $packagePath -DestinationPath $uploadZipPath -CompressionLevel Optimal
Move-Item -LiteralPath $uploadZipPath -Destination $uploadPath

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($uploadPath)
try {
    $entry = $archive.Entries | Where-Object { $_.FullName -eq "Reporta_x64.msix" }
    if (-not $entry) { throw "The .msixupload container does not contain Reporta_x64.msix." }
}
finally {
    $archive.Dispose()
}

Write-Host ""
Write-Host "MSIX created: $packagePath" -ForegroundColor Green
Write-Host "Partner Center upload container created: $uploadPath" -ForegroundColor Green
Write-Host "The package is unsigned; Microsoft Store signing is handled after submission. The optional .appxsym symbol file is omitted."
