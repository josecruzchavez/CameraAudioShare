param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$')]
    [string]$Version
)

$ErrorActionPreference = "Stop"

$projectPath = Join-Path $PSScriptRoot "ShareCameraAudioSender.csproj"
$outputDirectory = Join-Path $PSScriptRoot "publish\$Version"
$releaseDirectory = Join-Path $PSScriptRoot "releases\$Version"
$executableName = "GDW_Camera_Audio_Share.exe"
$releaseFileName = "GDW-CameraAudioShare-Windows-x64.exe"

& dotnet publish $projectPath `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:PublishTrimmed=false `
    "-p:Version=$Version" `
    --output $outputDirectory

if ($LASTEXITCODE -ne 0) {
    throw "No se pudo publicar GDW Camera & Audio Sender."
}

$executablePath = Join-Path $outputDirectory $executableName
if (-not (Test-Path -LiteralPath $executablePath -PathType Leaf)) {
    throw "No se encontró el ejecutable publicado: $executablePath"
}

if (Test-Path -LiteralPath $releaseDirectory -PathType Container) {
    $unexpectedItems = Get-ChildItem -LiteralPath $releaseDirectory -Force |
        Where-Object { $_.Name -ne $releaseFileName }
    if ($unexpectedItems) {
        throw "La carpeta de release contiene archivos ajenos al EXE final. Revísala antes de continuar: $releaseDirectory"
    }
}

$null = New-Item -ItemType Directory -Path $releaseDirectory -Force
Copy-Item -LiteralPath $executablePath `
    -Destination (Join-Path $releaseDirectory $releaseFileName) `
    -Force
