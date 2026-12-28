param(
    [ValidateSet('All', 'Windows', 'Linux')]
    [string]$Target = 'All',
    [string]$Profile = "$PSScriptRoot/../Config/Omega Strikers/OmegaStrikers.Community.json",
    [string]$Version,
    [string]$OutputDirectory = "$PSScriptRoot/../artifacts"
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = "$root/src/Reprise.Desktop/Reprise.Desktop.csproj"
# The checker compares three numeric assembly version components.
$promptForVersion = !$PSBoundParameters.ContainsKey('Version')
do {
    if ($promptForVersion) {
        $answer = Read-Host 'Release version (e.g. 1.2.0)'
        if ($null -eq $answer) { throw 'No input available. Specify -Version to package a release.' }
        $Version = $answer.Trim()
    }
    if ($Version -cmatch '\A(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z' -and
        !($Version.Split('.') | Where-Object { [int]$_ -gt 65534 })) {
        break
    }
    $message = 'Use major.minor.patch (for example 1.2.0), with each number between 0 and 65534.'
    if (!$promptForVersion) { throw $message }
    Write-Warning $message
} while ($true)
$config = 'Config/Omega Strikers/OmegaStrikers.Community.json'
$notices = "$root/src/Reprise.Core/NativeVorbis-NOTICES.txt"
$profilePath = (Resolve-Path -LiteralPath $Profile).Path
$catalog = Get-Content -LiteralPath $profilePath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($catalog.game -ne 'Omega Strikers' -or $catalog.schemaVersion -ne 1 -or !$catalog.titles) {
    throw 'Provide an Omega Strikers community profile with titles.'
}

function New-LinuxArchive($archive, $bundle) {
    # A Windows publish has no Unix mode bits. Set them in the tar header on every host.
    $executable = [IO.UnixFileMode][Convert]::ToInt32('755', 8)
    $dataFile = [IO.UnixFileMode][Convert]::ToInt32('644', 8)
    $files = [ordered]@{ 'Reprise' = $bundle; $config = $profilePath; 'NativeVorbis-NOTICES.txt' = $notices }
    $stream = [IO.File]::Create($archive)
    try {
        $gzip = [IO.Compression.GZipStream]::new($stream, [IO.Compression.CompressionMode]::Compress)
        $writer = [System.Formats.Tar.TarWriter]::new($gzip)
        try {
            $output = [System.Formats.Tar.PaxTarEntry]::new('Directory', 'Output/')
            $output.Mode = $executable
            $writer.WriteEntry($output)
            foreach ($name in $files.Keys) {
                $entry = [System.Formats.Tar.PaxTarEntry]::new('RegularFile', $name)
                $entry.Mode = if ($name -eq 'Reprise') { $executable } else { $dataFile }
                $entry.DataStream = [IO.File]::OpenRead($files[$name])
                try { $writer.WriteEntry($entry) }
                finally { $entry.DataStream.Dispose() }
            }
        } finally { $writer.Dispose() }
    } finally { $stream.Dispose() }

    # Check modes in the archive itself, even when the build host cannot extract Unix permissions.
    $stream = [IO.File]::OpenRead($archive)
    try {
        $gzip = [IO.Compression.GZipStream]::new($stream, [IO.Compression.CompressionMode]::Decompress)
        $reader = [System.Formats.Tar.TarReader]::new($gzip)
        try {
            $output = $reader.GetNextEntry()
            if ($output.Name -cne 'Output/' -or $output.EntryType -ne 'Directory' -or $output.Mode -ne $executable) {
                throw 'Missing or invalid Output directory in Linux archive.'
            }
            foreach ($name in $files.Keys) {
                $entry = $reader.GetNextEntry()
                if ($entry.Name -cne $name -or $entry.EntryType -ne 'RegularFile' -or
                    ($name -eq 'Reprise' -and $entry.Mode -ne $executable) -or
                    (Get-FileHash -InputStream $entry.DataStream).Hash -ne (Get-FileHash -LiteralPath $files[$name]).Hash) {
                    throw "Linux archive verification failed for $name."
                }
            }
            if ($reader.GetNextEntry()) { throw 'Unexpected entry in Linux archive.' }
        } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
}

function New-WindowsArchive($archive, $bundle) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $stage = Join-Path $work 'stage'
    $check = Join-Path $work 'check'
    New-Item -ItemType Directory -Path "$stage/Config/Omega Strikers", "$stage/Output" | Out-Null
    Copy-Item -LiteralPath $bundle -Destination "$stage/Reprise.exe"
    Copy-Item -LiteralPath $profilePath -Destination "$stage/$config"
    Copy-Item -LiteralPath $notices -Destination "$stage/NativeVorbis-NOTICES.txt"
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $archive)
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $check)
    if (!(Test-Path -LiteralPath "$check/Output" -PathType Container) -or
        (Get-ChildItem -LiteralPath "$check/Output" -Force) -or
        @(Get-ChildItem -LiteralPath $check -File -Recurse -Force).Count -ne 3 -or
        (Get-FileHash -LiteralPath "$check/NativeVorbis-NOTICES.txt").Hash -ne (Get-FileHash -LiteralPath $notices).Hash -or
        (Get-FileHash -LiteralPath "$check/Reprise.exe").Hash -ne (Get-FileHash -LiteralPath $bundle).Hash -or
        (Get-FileHash -LiteralPath "$check/$config").Hash -ne (Get-FileHash -LiteralPath $profilePath).Hash) {
        throw 'Windows archive verification failed.'
    }
}

$packages = [ordered]@{}
if ($Target -ne 'Linux') { $packages['win-x64'] = "Reprise-v$Version-win-x64.zip" }
if ($Target -ne 'Windows') {
    if (-not ('System.Formats.Tar.TarWriter' -as [type])) {
        throw 'Use PowerShell 7.3 or later (pwsh) to package Linux, or select -Target Windows.'
    }
    $packages['linux-x64'] = "Reprise-v$Version-linux-x64.tar.gz"
}

$artifacts = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
foreach ($name in $packages.Values) {
    if (Test-Path -LiteralPath "$artifacts/$name") {
        throw "Move the previous release before packaging again: $artifacts/$name"
    }
}

$work = Join-Path $artifacts "package-$([guid]::NewGuid())"
New-Item -ItemType Directory -Path $work | Out-Null
try {
    foreach ($rid in $packages.Keys) {
        $publish = Join-Path $work $rid
        $archive = Join-Path $work $packages[$rid]
        dotnet publish $project -c Release -r $rid --self-contained true "-p:Version=$Version" `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $publish
        if ($LASTEXITCODE) { throw "Desktop publish failed for $rid." }
        $assembly = "$root/src/Reprise.Desktop/bin/Release/net10.0/$rid/Reprise.Desktop.dll"
        $actual = [Reflection.AssemblyName]::GetAssemblyName($assembly).Version.ToString(3)
        if ($actual -ne $Version) { throw "Expected Reprise $Version for $rid but built $actual." }

        # Only include the runtime bundle, selected catalog and notices. Never copy local settings or mods.
        if ($rid -eq 'win-x64') { New-WindowsArchive $archive "$publish/Reprise.Desktop.exe" }
        else { New-LinuxArchive $archive "$publish/Reprise.Desktop" }
    }

    # Finish verification for all requested platforms before publishing any archive.
    foreach ($name in $packages.Values) {
        [IO.File]::Move("$work/$name", "$artifacts/$name")
        Get-FileHash -LiteralPath "$artifacts/$name"
    }
} finally {
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ((Split-Path $resolved) -eq $artifacts -and (Split-Path $resolved -Leaf) -like 'package-*') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
