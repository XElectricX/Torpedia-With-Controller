<#
.SYNOPSIS
    Builds Torpedia With Controller in Release mode and packages dist\TorpediaWithController-<version>.zip for GitHub Releases.
.PARAMETER Version
    Version tag to put in the archive filename (defaults to trimmed version from mod.toml, e.g. v1).
.PARAMETER SdkDir
    Optional override path to Torpedo Loader's sdk\ folder.
#>
param(
    [string]$Version = "",
    [string]$SdkDir = ""
)

$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot

try {
    if ([string]::IsNullOrWhiteSpace($Version)) {
        $match = Select-String -Path "mod.toml" -Pattern '^\s*version\s*=\s*"([^"]+)"' | Select-Object -First 1
        $raw = if ($match) { $match.Matches[0].Groups[1].Value } else { "1" }
        # Trim trailing ".0" segments so "1.0.0" -> "v1" and "1.1.0" -> "v1.1"
        while ($raw -match '^(.+)\.0$') { $raw = $Matches[1] }
        $Version = "v$raw"
    }

    $buildArgs = @("build", "TorpediaWithController.csproj", "-c", "Release")
    if (-not [string]::IsNullOrWhiteSpace($SdkDir)) {
        $buildArgs += "-p:TorpediaSdkDir=$SdkDir"
    }

    dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE"
    }

    $stageDir = Join-Path $PSScriptRoot "dist\torpedia_with_controller"
    if (-not (Test-Path $stageDir)) {
        throw "Expected staged mod directory not found: $stageDir"
    }

    # Include license & README alongside the mod files inside the release zip
    Copy-Item "LICENSE" (Join-Path $stageDir "LICENSE.txt") -Force
    Copy-Item "README.md" (Join-Path $stageDir "README.md") -Force

    $zipPath = Join-Path $PSScriptRoot "dist\TorpediaWithController-$Version.zip"
    if (Test-Path $zipPath) {
        Remove-Item $zipPath -Force
    }

    # Create a clean cross-platform zip (forward-slash entry names, no Write-Progress issues)
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipStream = [System.IO.File]::Open($zipPath, [System.IO.FileMode]::Create)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            $rootLen = $stageDir.TrimEnd('\', '/').Length + 1
            Get-ChildItem -Path $stageDir -Recurse -File | ForEach-Object {
                $relPath = $_.FullName.Substring($rootLen).Replace('\', '/')
                $entryName = "torpedia_with_controller/$relPath"
                [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive, $_.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal
                ) | Out-Null
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    finally {
        $zipStream.Dispose()
    }

    Write-Host "Packaged release archive: $zipPath"
}
finally {
    Pop-Location
}
