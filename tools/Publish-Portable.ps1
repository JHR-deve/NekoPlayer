param(
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$app = Join-Path $repo 'src/NekoPlayer.App/NekoPlayer.App.csproj'
$launcher = Join-Path $repo 'src/NekoPlayer.Launcher/NekoPlayer.Launcher.csproj'
[xml]$appProject = Get-Content -Raw -LiteralPath $app
$version = [string]$appProject.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part application version.' }

$layout = Join-Path $OutputDirectory 'portable'
if (Test-Path -LiteralPath $layout) { throw 'Use a fresh output directory.' }
$payload = Join-Path $layout "versions/v$version"
$launcherOutput = Join-Path $OutputDirectory 'launcher'

dotnet publish $app -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:PublishTrimmed=true -o $payload -v:q
if ($LASTEXITCODE -ne 0) { throw 'Application publish failed.' }
dotnet publish $launcher -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:PublishTrimmed=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $launcherOutput -v:q
if ($LASTEXITCODE -ne 0) { throw 'Launcher publish failed.' }
Copy-Item -LiteralPath (Join-Path $launcherOutput 'NekoPlayer.exe') -Destination $layout

$library = Get-Content -Raw -LiteralPath (Join-Path $repo 'src/NekoPlayer.App/Services/LibraryDatabaseMigration.cs')
$song = Get-Content -Raw -LiteralPath (Join-Path $repo 'src/NekoPlayer.App/Model/SongRecord.cs')
$libraryVersion = [regex]::Match($library, 'const int CurrentVersion = (\d+);').Groups[1].Value
$songVersion = [regex]::Match($song, 'const int CurrentVersion = (\d+);').Groups[1].Value
if (!$libraryVersion -or !$songVersion) { throw 'Could not find the compiled library schema versions.' }

[IO.File]::WriteAllText((Join-Path $payload 'portable-schema.txt'), "${libraryVersion}:$songVersion")
# Target first, then one supported input schema per line. Only declare additional
# inputs once the matching migration and rollback are tested in the package controller.
$schema = "${libraryVersion}:$songVersion"
[IO.File]::WriteAllLines((Join-Path $payload 'portable-update-v1.txt'), [string[]]@($schema, $schema))
[IO.File]::WriteAllText((Join-Path $layout 'current.txt'), "v$version")
$archive = Join-Path $OutputDirectory "NekoPlayer-v$version-win-x64.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($layout, $archive, [IO.Compression.CompressionLevel]::Optimal, $false)
Write-Output $archive
