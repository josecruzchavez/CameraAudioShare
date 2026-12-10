$ErrorActionPreference = "Stop"

$projectPath = Join-Path $PSScriptRoot "ShareCameraAudioSender.csproj"
$outputDirectory = Join-Path $PSScriptRoot "publish"
& dotnet publish $projectPath `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:PublishTrimmed=false `
    --output $outputDirectory

if ($LASTEXITCODE -ne 0) {
    throw "No se pudo publicar GDW-ShareCameraAudio."
}

$previousOutputDirectories = @(
    (Join-Path $outputDirectory "win-x64"),
    (Join-Path $outputDirectory "win-x64-micfix"),
    (Join-Path $outputDirectory "win-x64-ui")
)

foreach ($directory in $previousOutputDirectories) {
    if (Test-Path -LiteralPath $directory -PathType Container) {
        try {
            Remove-Item -LiteralPath $directory -Recurse -Force
        }
        catch {
            Write-Warning "No se pudo limpiar '$directory'. Cierra la aplicación si está abierta y vuelve a ejecutar este script."
        }
    }
}
