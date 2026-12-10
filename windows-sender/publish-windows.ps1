param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$')]
    [string]$Version
)

$ErrorActionPreference = "Stop"

$projectPath = Join-Path $PSScriptRoot "ShareCameraAudioSender.csproj"
$outputDirectory = Join-Path $PSScriptRoot "publish\$Version"
$releaseDirectory = Join-Path $PSScriptRoot "releases\$Version"
$packageId = "GDW.CameraAudioShare.Sender"

Push-Location $PSScriptRoot
try {
    & dotnet tool restore
    if ($LASTEXITCODE -ne 0) {
        throw "No se pudo restaurar la herramienta Velopack."
    }
}
finally {
    Pop-Location
}

& dotnet publish $projectPath `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:PublishTrimmed=false `
    "-p:Version=$Version" `
    --output $outputDirectory

if ($LASTEXITCODE -ne 0) {
    throw "No se pudo publicar GDW Camera & Audio Sender."
}

$legacyExecutables = @(
    (Join-Path $outputDirectory "GDW-ShareCameraAudio.exe")
)

foreach ($legacyExecutable in $legacyExecutables) {
    if (Test-Path -LiteralPath $legacyExecutable -PathType Leaf) {
        try {
            Remove-Item -LiteralPath $legacyExecutable -Force
        }
        catch {
            Write-Warning "No se pudo quitar '$legacyExecutable'. Cierra la aplicación antigua y vuelve a ejecutar este script."
        }
    }
}

$null = New-Item -ItemType Directory -Path $releaseDirectory -Force
Push-Location $PSScriptRoot
try {
    & dotnet tool run vpk pack `
        --packId $packageId `
        --packVersion $Version `
        --packTitle "GDW Camera &amp; Audio Sender" `
        --packDir $outputDirectory `
        --mainExe "GDW_Camera_Audio_Share.exe" `
        --runtime "win-x64" `
        --noPortable `
        --outputDir $releaseDirectory

    if ($LASTEXITCODE -ne 0) {
        throw "No se pudo crear el instalador y los paquetes de actualización de Velopack."
    }
}
finally {
    Pop-Location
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
