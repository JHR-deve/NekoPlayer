param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$PortableZipPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repo = Split-Path -Parent $PSScriptRoot
$appProj = Join-Path $repo 'src/NekoPlayer.App/NekoPlayer.App.csproj'
$installerProj = Join-Path $repo 'src/NekoPlayer.Installer/NekoPlayer.Installer.csproj'
$portableScript = Join-Path $PSScriptRoot 'Publish-Portable.ps1'

[xml]$appXml = Get-Content -Raw -LiteralPath $appProj
$version = [string]$appXml.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Expected a three-part application version in $appProj, got '$version'."
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$resolvedOutput = (Resolve-Path -LiteralPath $OutputDirectory).Path

$portableWork = Join-Path $resolvedOutput '_portable-work'
$stubDir = Join-Path $resolvedOutput '_installer-stub'
if (Test-Path -LiteralPath $portableWork) { Remove-Item -LiteralPath $portableWork -Recurse -Force }
if (Test-Path -LiteralPath $stubDir) { Remove-Item -LiteralPath $stubDir -Recurse -Force }

try {
    $portableZipName = "NekoPlayer-v$version-win-x64.zip"
    if (-not [string]::IsNullOrWhiteSpace($PortableZipPath) -and (Test-Path -LiteralPath $PortableZipPath)) {
        Write-Host "[1/3] Reusing prebuilt NekoPlayer v$version portable package: $PortableZipPath"
        $portableZipPath = (Resolve-Path -LiteralPath $PortableZipPath).Path
    }
    else {
        Write-Host "[1/3] Publishing NekoPlayer v$version portable package..."
        & $portableScript -OutputDirectory $portableWork
        if ($LASTEXITCODE -ne 0) {
            throw "Publish-Portable.ps1 failed with exit code $LASTEXITCODE."
        }

        $portableZipPath = Join-Path $portableWork $portableZipName
        if (-not (Test-Path -LiteralPath $portableZipPath)) {
            throw "Expected portable archive missing: $portableZipPath"
        }
    }

    Write-Host "[2/3] Publishing NekoPlayer.Installer single-file stub..."
    dotnet publish $installerProj `
        -c Release `
        -p:Platform=x64 `
        -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeAllContentForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:PublishTrimmed=false `
        -p:Version=$version `
        -p:AssemblyVersion="$version.0" `
        -p:FileVersion="$version.0" `
        -o $stubDir `
        -v:q
    if ($LASTEXITCODE -ne 0) {
        throw "Installer stub publish failed with exit code $LASTEXITCODE."
    }

    $stubExePath = Join-Path $stubDir 'NekoPlayer.Setup.exe'
    if (-not (Test-Path -LiteralPath $stubExePath)) {
        throw "Expected installer stub executable missing: $stubExePath"
    }

    Write-Host "[3/3] Assembling standalone setup executable & checksums..."
    $setupExeName = "NekoPlayer-v$version-win-x64-setup.exe"
    $setupExePath = Join-Path $resolvedOutput $setupExeName
    $finalZipPath = Join-Path $resolvedOutput $portableZipName
    $tmpSetupPath = "$setupExePath.tmp"
    if (Test-Path -LiteralPath $tmpSetupPath) { Remove-Item -LiteralPath $tmpSetupPath -Force }

    $buffer = New-Object byte[] 131072
    $hash = [System.Security.Cryptography.IncrementalHash]::CreateHash([System.Security.Cryptography.HashAlgorithmName]::SHA256)
    try {
        $outStream = [System.IO.File]::Open($tmpSetupPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        try {
            $stubStream = [System.IO.File]::OpenRead($stubExePath)
            try {
                while (($read = $stubStream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                    $outStream.Write($buffer, 0, $read)
                }
            }
            finally {
                $stubStream.Dispose()
            }

            [int64]$payloadOffset = $outStream.Position
            [int64]$payloadLength = 0

            $zipStream = [System.IO.File]::OpenRead($portableZipPath)
            try {
                while (($read = $zipStream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                    $hash.AppendData($buffer, 0, $read)
                    $outStream.Write($buffer, 0, $read)
                    $payloadLength += $read
                }
            }
            finally {
                $zipStream.Dispose()
            }

            [byte[]]$sha256 = $hash.GetHashAndReset()
            [byte[]]$magic = [System.Text.Encoding]::ASCII.GetBytes('NEKOPLAY_PKG_V01')
            [byte[]]$offsetBytes = [System.BitConverter]::GetBytes($payloadOffset)
            [byte[]]$lengthBytes = [System.BitConverter]::GetBytes($payloadLength)
            if (-not [System.BitConverter]::IsLittleEndian) {
                [Array]::Reverse($offsetBytes)
                [Array]::Reverse($lengthBytes)
            }

            $outStream.Write($magic, 0, 16)
            $outStream.Write($offsetBytes, 0, 8)
            $outStream.Write($lengthBytes, 0, 8)
            $outStream.Write($sha256, 0, 32)
            $outStream.Flush()
        }
        finally {
            $outStream.Dispose()
        }
    }
    finally {
        $hash.Dispose()
    }

    [System.IO.File]::Move($tmpSetupPath, $setupExePath, $true)
    Copy-Item -LiteralPath $portableZipPath -Destination $finalZipPath -Force

    $setupHash = (Get-FileHash -LiteralPath $setupExePath -Algorithm SHA256).Hash.ToLowerInvariant()
    $zipHash = (Get-FileHash -LiteralPath $finalZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $sumsPath = Join-Path $resolvedOutput 'SHA256SUMS.txt'
    [System.IO.File]::WriteAllText($sumsPath, "$setupHash *$setupExeName`r`n$zipHash *$portableZipName`r`n", [System.Text.UTF8Encoding]::new($false))

    Write-Output "Setup EXE : $setupExePath ($([Math]::Round((Get-Item $setupExePath).Length / 1MB, 2)) MiB)"
    Write-Output "Update ZIP: $finalZipPath ($([Math]::Round((Get-Item $finalZipPath).Length / 1MB, 2)) MiB)"
    Write-Output "Checksums : $sumsPath"
}
finally {
    if (Test-Path -LiteralPath $portableWork) { Remove-Item -LiteralPath $portableWork -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $stubDir) { Remove-Item -LiteralPath $stubDir -Recurse -Force -ErrorAction SilentlyContinue }
}
