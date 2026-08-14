param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$project = Join-Path $repositoryRoot "sidecars\cos-capture\windows\src\CoS.Capture.Cli\CoS.Capture.Cli.csproj"
$publishDirectory = Join-Path $repositoryRoot "work\cos-capture-publish"
$binaryDirectory = Join-Path $repositoryRoot "apps\desktop\src-tauri\binaries"
$destination = Join-Path $binaryDirectory "cos-capture-x86_64-pc-windows-msvc.exe"
$dotnet = Join-Path $env:ProgramFiles "dotnet\dotnet.exe"
$nugetPackages = Join-Path $repositoryRoot "work\nuget-packages"

if (-not (Test-Path -LiteralPath $dotnet)) {
    throw ".NET 8 SDK was not found at $dotnet"
}

$env:NUGET_PACKAGES = $nugetPackages
& $dotnet publish $project `
    --configuration $Configuration `
    --runtime win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    --output $publishDirectory

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

New-Item -ItemType Directory -Force -Path $binaryDirectory | Out-Null
Copy-Item -LiteralPath (Join-Path $publishDirectory "CoS.Capture.Cli.exe") -Destination $destination -Force
Write-Host "Built $destination"
