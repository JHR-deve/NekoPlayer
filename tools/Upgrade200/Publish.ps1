param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$OriginalPortableZip
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$original = (Resolve-Path -LiteralPath $OriginalPortableZip).Path
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a fresh output directory.' }
$out = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$source = Join-Path $out 'v102-source'
$bridge = Join-Path $out 'bridge'
$archive = Join-Path $out 'v102-source.zip'
git -C $repo archive --format=zip "--output=$archive" a31548a6d5f6f4a20f3fd0fc73c532b331526a08
if ($LASTEXITCODE) { throw 'Cannot export the released v1.0.2 source.' }
[IO.Compression.ZipFile]::ExtractToDirectory($archive, $source)
git -C $source apply --ignore-space-change --unidiff-zero (Join-Path $PSScriptRoot 'bootstrap.patch')
if ($LASTEXITCODE) { throw 'Cannot apply the bridge entry points.' }
$app = Join-Path $source 'src/NekoPlayer.App'
Copy-Item -Path (Join-Path $PSScriptRoot 'Upgrade200*.cs') -Destination $app
# Import the exact 2.0.0 migration and schema types in addition to the genuine v1.0.2 runtime.
foreach ($name in @('Model/KugouAccount.cs','Model/KugouTrackInfo.cs','Services/Kugou/KugouPlaylistStore.cs','Services/LibraryDatabaseMigration.cs')) {
    $text = git -C $repo show "ef8499b48743bbe4307b284fc1ae360ace5d641d:src/NekoPlayer.App/$name"
    if ($LASTEXITCODE) { throw "Cannot read $name from v2.0.0." }
    $text = ($text -join "`r`n") + "`r`n"
    $file = Split-Path -Leaf $name
    if ($file -eq 'LibraryDatabaseMigration.cs') {
        $file = 'V200LibraryMigration.cs'
        $text = $text.Replace('class LibraryDatabaseMigration','class V200LibraryMigration')
    }
    [IO.File]::WriteAllText((Join-Path $app $file), $text)
}
& (Join-Path $source 'tools/Publish-Portable.ps1') -OutputDirectory $bridge
if ($LASTEXITCODE) { throw 'Bridge build failed.' }
python (Join-Path $PSScriptRoot 'package.py') (Join-Path $bridge 'portable') $original (Join-Path $out 'NekoPlayer-v2.0.0-win-x64.zip')
if ($LASTEXITCODE) { throw 'Update ZIP generation failed.' }
