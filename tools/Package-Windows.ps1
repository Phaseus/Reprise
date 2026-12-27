param([string]$Profile = "$PSScriptRoot/../Config/Omega Strikers/OmegaStrikers.Community.json")

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path $PSScriptRoot
$profilePath = (Resolve-Path -LiteralPath $Profile).Path
$catalog = Get-Content -LiteralPath $profilePath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($catalog.game -ne 'Omega Strikers' -or $catalog.schemaVersion -ne 1 -or !$catalog.titles) {
    throw 'Provide an Omega Strikers community profile with titles.'
}

$destination = Join-Path $root 'artifacts/Reprise-win-x64.zip'
if (Test-Path -LiteralPath $destination) {
    throw "Move the previous release before packaging again: $destination"
}
$work = Join-Path $root "artifacts/package-$([guid]::NewGuid())"
$stage = Join-Path $work 'stage'
$publish = Join-Path $work 'publish'
$archive = Join-Path $work 'release.zip'
$config = 'Config/Omega Strikers/OmegaStrikers.Community.json'
New-Item -ItemType Directory -Path "$stage/Config/Omega Strikers", "$stage/Output" | Out-Null
dotnet publish "$root/src/Reprise.Desktop" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $publish
if ($LASTEXITCODE) { throw 'Desktop publish failed.' }

# Only stage the runtime bundle and the selected catalog. Never copy local settings or mods.
Copy-Item -LiteralPath "$publish/Reprise.Desktop.exe" -Destination "$stage/Reprise.exe"
Copy-Item -LiteralPath $profilePath -Destination "$stage/$config"
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $archive)
$check = Join-Path $work 'check'
[IO.Compression.ZipFile]::ExtractToDirectory($archive, $check)
if (!(Test-Path -LiteralPath "$check/Output" -PathType Container) -or
    (Get-ChildItem -LiteralPath "$check/Output" -Force) -or
    @(Get-ChildItem -LiteralPath $check -File -Recurse -Force).Count -ne 2 -or
    (Get-FileHash "$check/Reprise.exe").Hash -ne (Get-FileHash "$publish/Reprise.Desktop.exe").Hash -or
    (Get-FileHash "$check/$config").Hash -ne (Get-FileHash $profilePath).Hash) {
    throw 'Release archive verification failed.'
}
[IO.File]::Move($archive, $destination)
Get-FileHash $destination
