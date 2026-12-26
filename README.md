# Reprise
A Wwise audio bank manager for video game modding.

Reprise is an independent, open-source project aimed at making music replacement
accessible while preserving looping and interactive playback. Phase 2 adds
music hierarchy and timing analysis to the **read-only SoundBank inspector**.
It does not play, convert, modify or export audio. The Avalonia desktop
interface is planned.

## Build and test

Use the [Windows x64 .NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
and Git. Open `Reprise.slnx` in Rider or run these commands from the repository root.
The initial restore needs access to NuGet for xUnit and the test runner.

```powershell
dotnet --version
dotnet build Reprise.slnx
dotnet test Reprise.slnx
```

If the shell still selects an older SDK and a local SDK exists in `.dotnet`,
select it for the current PowerShell session before running those commands.

```powershell
$env:DOTNET_ROOT = (Resolve-Path .\.dotnet).Path
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
```

Core and CLI use only .NET libraries. Tests generate their own temporary data.
Game assets and external inspection tools are optional. This development build
requires .NET. A self-contained portable release and clean-machine verification
are future work.

## Inspect a file or directory

Replace the quoted paths with your own. No game installation is required.

```powershell
dotnet run --project src/Reprise.Cli -- inspect "path/to/mus.bnk"
dotnet run --project src/Reprise.Cli -- inspect "path/to/mus.bnk" --music
dotnet run --project src/Reprise.Cli -- inspect "path/to/extracted" --music --json
dotnet run --project src/Reprise.Cli -- inspect "path/to/extracted" --json
```

A single file can have any extension. A directory search includes nested
`.bnk` files, ignores case and skips reparse points. Press Ctrl+C to cancel.
The inspector opens files for reading and writes reports to standard output.
If saving a report, use a new destination outside the source directory.

JSON is an array even for one file. Each report includes the path, file size,
version, bank ID, chunks, embedded media ranges, HIRC objects, track sources,
clips, bank names, diagnostics and `hasErrors`. Unavailable IDs and unresolved
absolute ranges are null. A failed file can have partial results. File errors
do not stop inspection of other banks. Directory traversal errors go to stderr
and can stop discovery.

## Trace music and compare timing

Use `--music` for a focused text view of event actions, possible Play routes,
segment markers, playlists and transitions. Add `--json` to retain the full
inventory and include `events`, `actions`, `nodes`, `tracks` and `routes`
under the report's `music` property. For example, in PowerShell after building,
filter by a source ID to see its segment and timing in milliseconds.

```powershell
$json = dotnet run --no-build --project src/Reprise.Cli -- inspect "path/to/mus.bnk" --music --json
$banks = ($json -join "`n") | ConvertFrom-Json
$banks.music.routes | Where-Object SourceId -EQ 477004663 | Format-List
```

Each route is one possible path from an event through a Play action to a
declared clip source. Reprise lists Seek separately. It resolves references
inside each bank and does not search for external audio or predict the game's
selection. Compare the source length, calculated clip window, stored segment
duration and candidate cue span independently. See the
[v145 hierarchy and timing notes](docs/soundbank-inspection.md#music-hierarchy-and-timing).

| Exit code | Meaning |
| --- | --- |
| 0 | Inspection finished, possibly with warnings |
| 1 | At least one error, unsupported bank, or no banks found |
| 2 | Invalid arguments |
| 130 | Cancelled |

## Compatibility and project layout

Only **little-endian generator version 145** has a supported layout. Reprise
identified both available Omega Strikers banks and their object inventories.
In-game playback, timing behavior and compatibility with other builds remain
unverified. See the [format notes](docs/soundbank-inspection.md) and
[Omega Strikers investigation](docs/omega-strikers.md).

- `src/Reprise.Core` contains the parser, report models and file discovery.
- `src/Reprise.Cli` formats text and JSON reports.
- `tests/Reprise.Core.Tests` contains xUnit tests and synthetic fixtures.

Keep proprietary assets, generated inventories and reference tools outside Git.
The project license has yet to be selected. External tools, game assets and
community reference data have separate redistribution terms.
