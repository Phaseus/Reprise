# Reprise project context

Reprise is an independent desktop editor for replacing music in games that use
Wwise. Its first target is **Omega Strikers on Windows x64**. The editor works
from extracted audio, lets users audition and edit replacements, and generates
an Unreal Pak for manual installation. Linux x64 support is experimental.

This snapshot covers the working tree based on `2695bb2`, including local
changes. See [README](README.md) for usage and [AGENTS.md](AGENTS.md) for
development rules.

## Architecture

[Reprise.slnx](Reprise.slnx) contains five C# projects targeting .NET 10 with
nullable reference types. Both front ends call Core directly. Core and the CLI
use only .NET libraries.

| Project | Responsibility and starting points |
| --- | --- |
| [Reprise.Core](src/Reprise.Core/) | Binary parsing, music routes, media matching, simulation, conversion, bank edits, projects and Pak validation. Independent of the UI. |
| [Reprise.Cli](src/Reprise.Cli/) | Developer commands for individual pipeline stages, with text and JSON reports. |
| [Reprise.Desktop](src/Reprise.Desktop/) | Avalonia and MVVM. `MainWindow` hosts the editor. The partial `Workspace` view model manages per-game and per-song state, playback, projects and cancellable exports. |
| [Core tests](tests/Reprise.Core.Tests/) | xUnit fixtures for binary formats, malformed input, timing, conversion, source preservation and output verification. |
| [Desktop tests](tests/Reprise.Desktop.Tests/) | xUnit coverage for workspace and project behavior, playback, waveform interaction, setup and update checks. |

## How a replacement becomes a mod

1. **Discover and inspect.** `GameLibrary` uses extracted assets and optional
   [JSON profiles](docs/game-specific-settings.md) for titles and intro/theme
   pairs. Generic libraries can show numeric IDs. `SoundBankInspector` and
   `BankParser` read bank structures. `MusicResolver` traces possible paths from
   events through Play actions to clips. `MediaInspector` matches sources to WEMs.
2. **Plan the edit.** `ReplacementSimulator` compares a candidate song with
   existing timing. The desktop editor can split a song into an intro and theme,
   then repeat the theme or the complete sequence. Audio length, clip placement,
   segment duration, cues and playlist rules each affect what the player hears.
3. **Convert and patch.** `ReplacementConverter` prepares PCM audio and encodes
   WEMs. Measured frame counts, sample rates and byte sizes drive bank edits.
   `BankPatchPlan` describes intended changes. `SoundBankWriter` verifies bytes
   and reparses the copy. The CLI's timing-only `patch` leaves the audio unchanged.
4. **Package and save.** `ModBatch` snapshots selected sources and coordinates
   multi-song export. `OmegaStrikersPackage` checks the original bank revision
   and expected edits. `PakV3` writes and verifies an uncompressed, unencrypted
   archive. `MusicReconciler` combines compatible mods and identifies conflicts.
   Keep the editable `.reprise` project private because it contains source audio.

## Design decisions and limits

- **Protect originals.** Treat game files, extracted data and replacement audio
  as read-only. Stage changes separately and verify outputs before publishing.
  Desktop overwrite confirmation applies to a specific existing output Pak.
  Installation, backup and removal stay separate from generation.
- **Limit support to known layouts.** The bank parser supports little-endian
  generator version 145. Bound reads to their containing structures, preserve
  unknown bytes and reject ambiguous edits. Full mod export checks the SHA-256
  of one verified Omega Strikers `mus.bnk`. Adding a catalog does not enable
  another game's export format.
- **Keep timing explicit.** Distinguish bank, hierarchy object and media IDs.
  Use sample frames and sample rate for audio, milliseconds for bank timing
  and seconds for the observed automation curves. Game commands, seeks and
  transitions can change actual playback.
- **Keep local data separate.** Development uses `Config/` and `Output/` in the
  solution root. Portable builds use folders beside the executable. New projects
  live under `Output/<game>/Projects/`. Keep personal paths, proprietary assets,
  community catalogs and generated mods out of Git.

## Implemented features

- **CLI** supports `inspect` with music and media analysis, `wem`, `audio`,
  `simulate`, `patch` with dry runs, `convert` and `package`. See the
  [bank](docs/soundbank-inspection.md), [media](docs/media-inspection.md),
  [simulation](docs/replacement-simulation.md) and [writer](docs/bank-writer.md) guides.
- **Desktop** includes setup and a tutorial, profile editing, library search,
  drag-and-drop audio, waveform editing, loop audition and suggestions, fades,
  volume matching, project save and reopen, compatible Pak import, multi-song
  export, conflict resolution and application update checks.
- **Local changes in this snapshot** include per-song undo and redo, tracklist
  generation, optional mod credits and artwork, on-demand mod release checks,
  and paired exports for Juliette and Vyce. See the [desktop guide](docs/desktop.md).

## Development and distribution

Run from the repository root with the .NET 10 SDK. Ordinary builds and synthetic
tests require no game assets or external audio tools.

```powershell
dotnet build Reprise.slnx
dotnet test Reprise.slnx
dotnet run --project src/Reprise.Desktop
```

[Conversion](docs/audio-conversion.md) uses FFmpeg for MP3, Ogg Vorbis and WAV.
Windows prefers detected Wwise Authoring and can use experimental wav2wem.
Linux uses an experimental native WEM writer with FFmpeg's libvorbis.
Preview uses NAudio WinMM on Windows and PulseAudio on Linux. WEM decoding
may require vgmstream-cli. [Package-Release.ps1](tools/Package-Release.ps1)
produces self-contained Windows and Linux x64 archives with the .NET runtime.
Game data and external audio tools remain separate.

## Evidence and outstanding work

The [Round One practice match](docs/omega-strikers.md#phase-7-practice-match)
confirmed one audible intro → theme → intro cycle. Offline checks establish
file structure and encoded timing. Frame accuracy, repeat drift and behavior
across game states remain open.

1. **Next playback test.** Follow the [listening procedure](docs/mod-packaging.md#manual-round-one-listening-test)
   with the same two WEMs and the theme-only playlist. Check that the opening
   plays once, then listen for gaps, cutoffs and drift over two repeats.
2. **Validate experimental paths.** Test single-WEM intros, automated clips,
   additional pairs and Linux-generated audio in game. Record the game build,
   encoder, loop mode and observed transitions alongside the existing findings.
3. **Expand compatibility with evidence.** Verify bank layouts, timing and
   archive rules independently for each new revision or game. Add synthetic
   regression cases before extending writer support.
4. **Prepare distribution.** Verify portable packages on clean machines,
   document remaining platform dependencies, review redistribution rights for
   tools and community data, and leave project license selection to the developer.
