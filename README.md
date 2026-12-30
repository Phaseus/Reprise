# Reprise
A Wwise audio bank manager for video game modding.

Reprise is an independent, open-source project aimed at making music replacement
accessible while preserving looping and interactive playback. Browse tracks by title or ID, audition
replacement audio, edit loops and export selected songs as one Omega Strikers
Pak. Use **Save** or **Ctrl+S** to update the open project or name an untitled draft.
Reprise prompts for each game's unsaved edits when closing.
Use **Projects** to save under another name, start fresh or
switch between saved projects. Each **Reprise Project** and **Unreal Archive**
shows its own file size. **Import** starts a new, unsaved project from
the archive's audio. **Open mod** merges songs from a project
or compatible Pak into the current workspace. Keep projects private because
they contain full audio sources. Installation remains manual.

## Before You Begin

Follow the [Reprise quick start](docs/quick-start.md) to extract Unreal Engine
audio with FModel, replace a track, set a loop and export your first mod.
**Omega Strikers requires a UE mappings file (`.usmap`) before you use FModel.**
Get it from `#resources` in the [Omega Strikers Modding Discord](https://discord.gg/3MWZDfvExh).

To create a mod, install FFmpeg in **Game settings**. Reprise decodes
supported MP3, Ogg Vorbis and WAV replacements before encoding. Windows
also needs [wav2wem](https://github.com/pas2k/wav2wem) or Wwise Authoring.
Linux uses the built-in experimental WEM writer with FFmpeg's libvorbis encoder.

## Checking for updates

Reprise checks GitHub for the latest stable release when the desktop app opens.
If a newer version is available, select **Update available** beside Help.
Use **Help → Check for Updates** to check again or see connection errors.
Offline startup stays quiet.

Open **Update available** to read GitHub release notes for each stable
version newer than yours, newest first. Notes load as plain text when the
dialog opens. **View releases** includes screenshots, links and the full
history if some notes cannot be loaded.

**Download update** opens the matching Windows x64 or Linux x64 archive in
your browser. If no package matches, use [View releases](https://github.com/Phaseus/Reprise/releases).
Extract the archive into a new folder. Keep the old folder until you have
verified your settings and projects. Reprise does not install or migrate files automatically.

## Windows x64 release

Extract `Reprise-v1.2.0-win-x64.zip` into a writable folder and run `Reprise.exe`.
Start the optional tutorial or skip it and use **Help → Interactive tutorial**
later. In **Add game**, choose a matching profile or leave **Generic**
selected and choose your extracted audio directory. The ZIP includes the
.NET runtime, the Omega Strikers preset
under `Config/Omega Strikers` and an empty `Output` folder. Game data and
external audio tools are separate.

## Experimental Linux x64 release

Extract `Reprise-v1.2.0-linux-x64.tar.gz` into a writable folder on a Linux
filesystem and launch `./Reprise`. The archive includes .NET, the same
profile and an empty `Output` folder. It targets glibc-based Linux x64
with a graphical desktop. Avalonia uses system X11 libraries. On Ubuntu
22.04 under WSLg, the welcome window opened with `libice6` and `libsm6`
supplied separately. A minimal WSL installation may lack these libraries.

Audio preview uses the system PulseAudio client (`libpulse0` on Ubuntu)
and a PulseAudio-compatible server. Drop a PCM16 WAV into the editor to
try playback, seeking and looping without a game or decoder.

In **Add game** or **Game settings**, choose **Install FFmpeg** for MP3
and Ogg Vorbis or **Install vgmstream** for Wwise Vorbis WEMs. Confirm
each download and choose **Save and scan**. The installers write to
`Tools` beside Reprise without administrator access. You can also use
existing Linux executables. See [Linux audio setup](docs/desktop.md#linux-audio-preview)
for requirements and troubleshooting.

**Install FFmpeg** also enables native WEM export for mono and stereo
targets at 44.1 or 48 kHz. No Wine, Python or separate encoder installation
is required. [Offline tests](docs/audio-conversion.md#native-linux-wem-export)
cover Omega Strikers. In-game playback and loop transitions are unverified.

## Build and test

Use the [Windows x64 .NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
and Git. Open `Reprise.slnx` in Rider or run these commands from the repository root.
The initial restore needs access to NuGet for xUnit and the test runner.

```powershell
dotnet --version
dotnet build Reprise.slnx
dotnet test Reprise.slnx
dotnet run --project src/Reprise.Desktop
```

If the shell still selects an older SDK and a local SDK exists in `.dotnet`,
select it for the current PowerShell session before running those commands.

```powershell
$env:DOTNET_ROOT = (Resolve-Path .\.dotnet).Path
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
```

Core and CLI use only .NET libraries. Desktop uses Avalonia with NAudio
WinMM on Windows and the system PulseAudio client on Linux.
Windows conversion uses FFmpeg plus either [wav2wem](https://github.com/pas2k/wav2wem)
(experimental) or an existing Wwise Authoring installation. WEM playback
can require vgmstream-cli. Builds and synthetic tests need no game assets
or external audio tools.

## Use the desktop editor

Select **Config Editor** beside **Sound Library** in the main header to create or share a game profile.
Add missing tracks from the current library, edit titles and optional
intro/theme pairs, or edit the JSON directly. **Save a copy** writes a new
file. See [creating and sharing profiles](docs/game-specific-settings.md#creating-and-sharing-profiles).

Select **Add game**, choose a bundled [game profile](docs/game-specific-settings.md)
or use Generic, then enter the extracted audio folder. Setup detects local
audio tools and offers WinGet installs on Windows or portable decoder
downloads on Linux. For Windows export without Wwise, choose **Install wav2wem** in **Game settings**
when the encoder is missing. Confirm the GitHub download, then choose
**Save and scan**. You can also browse to your own trusted copy.
Automatic selection prefers a detected Wwise Authoring installation and falls back to wav2wem. See the
[encoder checks](docs/audio-conversion.md#phase-9-encoder-checks) before testing in game.
Search by title or WEM ID.
Select either part of a configured song and click **Set editor** to hear
both together. Drop one complete MP3, Ogg Vorbis or WAV file to replace
the pair. **Match original volume** uses FFmpeg to compare the whole
replacement with the original and applies one gain change to preview and export.
Use **Hear transition** to check the handoff and **Audition loop** to
hear the return at B repeatedly.

Scroll on the waveform to zoom, Shift-drag to pan and choose **Fit**
to see the whole track. Drag **A** and **B**, scroll over a handle for
fine adjustments, or use **+ Place at playhead**.
Open [**Loop Assistant**](docs/desktop.md#loop-assistant) to snap either
point to a zero crossing, try **Improve loop** or preview a short
crossfade. Use **Hear suggestion**, then **Accept** or **Revert**.

For supported single-song replacements, pause at A and select **Create
intro** to try experimental single-WEM looping. Choose whether to repeat
A–B or include the opening on each pass. Existing pairs also support
both choices. Choose **Game loop** to restore paired preset timing.
Reprise scans `Config` and its game subfolders for presets. Name each mod
when exporting to `Output/<game>`. Reprise saves private `.reprise` files
under `Output/<game>/Projects` and still finds older projects beside their
Paks. These folders live in the solution root
during development and beside the executable in standalone copies. See the
[desktop guide](docs/desktop.md) for tool paths, output and limitations.

Use **Mod Reconciler** in the library to combine compatible Omega
Strikers Pak v3 audio mods. Use **Preview** with vgmstream to hear
each version before choosing which one to keep for a conflicting WEM.
See [compatibility and usage](docs/desktop.md#mod-reconciler).

## Package desktop releases

Pass the numeric version with `-Version` (for example, `1.2.3`). This sets
the application version and names both archives. Use a GitHub tag like
`v1.2.3` so older checkers can find the downloads. The current checker
also accepts numeric tags like `1.2.3`. If you omit `-Version`, both packaging scripts
prompt for a version and let you retry invalid entries. For unattended
builds, always pass `-Version`. To override the version for a local build without packaging, run
`dotnet build src/Reprise.Desktop -c Release -p:Version=1.2.0`.

Use PowerShell 7.3 or later for Linux packaging. You can build both
archives on Windows without WSL. The first publish may need NuGet access
for the target runtime packs. Supply the local community catalog at
`Config/Omega Strikers/OmegaStrikers.Community.json` or pass its path with
`-Profile`. For a packaging test, you can use the smaller checked-in
`Config/Omega Strikers/OmegaStrikers.json`. From the repository root, run

```powershell
./tools/Package-Release.ps1 -Version 1.2.0
```

The script verifies the archive contents and prints SHA-256 hashes for
`artifacts/Reprise-v1.2.0-win-x64.zip` and `artifacts/Reprise-v1.2.0-linux-x64.tar.gz`.
Existing files are protected. Use `-OutputDirectory ./artifacts/v1.2.0`
to build in a separate folder. To build just one, use
`-Target Windows` or `-Target Linux`. The original `./tools/Package-Windows.ps1`
command still builds only the Windows ZIP.

Each target gets its own .NET runtime and native graphics libraries.
Avalonia.Desktop supplies shared managed platform assemblies for both
builds. Only Windows includes NAudio WinMM. Neither package includes
external audio tools, local settings or mods.
Clean-machine testing and release licensing review are pending.

## Inspect a file or directory

Replace the quoted paths with your own. No game installation is required.

```powershell
dotnet run --project src/Reprise.Cli -- inspect "path/to/mus.bnk"
dotnet run --project src/Reprise.Cli -- inspect "path/to/mus.bnk" --music
dotnet run --project src/Reprise.Cli -- inspect "path/to/extracted" --music --json
dotnet run --project src/Reprise.Cli -- inspect "path/to/extracted" --json
```

The bank inspector accepts a single file of any extension. A directory search includes nested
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
| 1 | At least one error, unsupported file layout, or no files of the requested kind found |
| 2 | Invalid arguments |
| 130 | Cancelled |

## Find matching WEM audio

`--media` includes the music analysis and compares each Play route with
available audio. For a directory, Reprise searches that directory recursively
for both banks and WEMs. For a single bank, it searches the containing
directory and its descendants. Use `--media-root` when audio is elsewhere,
such as a sibling Media folder. This option also enables media analysis.

```powershell
dotnet run --project src/Reprise.Cli -- inspect "path/to/extracted" --media
dotnet run --project src/Reprise.Cli -- inspect "path/to/Event/mus.bnk" --media-root "path/to/Media" --json
dotnet run --project src/Reprise.Cli -- wem "path/to/Media/477004663.wem"
dotnet run --project src/Reprise.Cli -- wem "path/to/Media" --json
```

`wem` reads one file or a directory of WEMs independently. It reports codec,
channels, sample rate, sample count, duration and any supported sample loop.
Wwise Vorbis with the observed 66-byte format layout and classic PCM16 are
supported. In media mode the inspector reads only candidates needed by routes.

Check `mediaAnalysis.comparisons` in JSON or the status under each route in
text output. Missing, ambiguous, unsupported bank comparisons and mismatches
are findings and can return exit code 0. Invalid selected files produce errors.
Review [media matching and format limits](docs/media-inspection.md) before
interpreting a match. Keep reports private if they include local paths.

## Preview a replacement

Use `audio` to inspect MP3, Ogg Vorbis or WAV input. Use `simulate` with
a source ID from `inspect --media` to compare a replacement against its
existing slot. Both accept an audio file or a directory of alternatives.

```powershell
dotnet run --project src/Reprise.Cli -- audio "path/to/replacement-audio"
dotnet run --project src/Reprise.Cli -- simulate "path/to/extracted" 477004663 "path/to/song.wav"
dotnet run --project src/Reprise.Cli -- simulate "path/to/extracted" 423360369 "path/to/song.ogg" --intro 128186285 --json
```

The last example models Round One. It divides one song at the original
intro duration and previews repeating the entire two-part sequence. The
first source ID is the map theme. The `--intro` value identifies its opening.
Read the [timing assumptions and supported layouts](docs/replacement-simulation.md)
before interpreting predicted cutoff or silence. Simulation writes no changes.

## Create a timing-only bank copy

Use one bank and one audio file. Start with `--dry-run` to see the exact
edits. For a supported intro/theme pair, `patch` preserves the original
theme-only loop by default. Add `--loop-full` to request the full-song loop
shown by `simulate --intro`.

```powershell
dotnet run --project src/Reprise.Cli -- patch "path/to/mus.bnk" 423360369 "path/to/song.wav" --intro 128186285 --media-root "path/to/extracted" --dry-run
dotnet run --project src/Reprise.Cli -- patch "path/to/mus.bnk" 423360369 "path/to/song.wav" --intro 128186285 --media-root "path/to/extracted" --loop-full --output "path/to/TestOutput/full-song.bnk" --json
```

Select a new filename in an existing test folder. The writer verifies
the bytes and reparses the copy before publishing it. **Keep these banks
out of the game installation.** They contain timing edits only. WEM audio,
media byte sizes and the BKHD hash field remain unchanged. See the
[writer guide](docs/bank-writer.md) for supported layouts and verification.

## Convert replacement audio and generate WEMs

Use a supported bank, one WAV, MP3 or Ogg Vorbis file and a new output
directory. Provide the paths to trusted local executables. The example
uses the default Round One loop. Add `--loop-full` to repeat the entire
song or omit `--intro` to replace just one source. On Linux, supply only
`--ffmpeg /path/to/ffmpeg` in place of the Windows tool arguments.

```powershell
$tools = @('--ffmpeg', 'path/to/ffmpeg.exe', '--wav2wem', 'path/to/wav2wem.exe')
dotnet run --project src/Reprise.Cli -- convert "path/to/mus.bnk" 423360369 "path/to/song.wav" --intro 128186285 --media-root "path/to/extracted" @tools --output "path/to/TestOutput/round-one" --json
dotnet run --project src/Reprise.Cli -- inspect "path/to/TestOutput/round-one/mus.bnk" --media
```

Reprise checks the generated WEMs and updates the bank copy using measured
frame counts and applicable media byte sizes. **Use these files offline.**
Use the packaging command below for an in-game test. See the
[conversion guide](docs/audio-conversion.md) for requirements and limits.

## Package a test mod

Use a complete conversion folder, the original extracted music bank and a
new filename outside the installation. The current profile accepts the
verified Omega Strikers bank revision only. The writer uses .NET directly.

```powershell
dotnet run --project src/Reprise.Cli -- package "path/to/TestOutput/round-one" --original-bank "path/to/Event/mus.bnk" --output "path/to/TestOutput/OmegaStrikers-Windows_Reprise_P.pak" --json
```

Reprise checks the generated bank against the original and verifies all
archive entries before publishing. It never installs the mod. See the
[packaging guide and manual listening test](docs/mod-packaging.md).

The Sound Library supports [per-song undo and redo](docs/desktop.md#undo-and-redo).
Use the [tracklist generator](docs/desktop.md#generate-a-tracklist) to
copy or save song credits for your upload. Juliette and Vyce support
paired intro and theme export on the supported Omega Strikers bank.

## Sharing mods

[Mod details](docs/desktop.md#mod-details) let you credit the author,
label each release with a mod version, add a cover image and link to a
download page. GitHub, GameBanana and Thunderstore links support an
[on-demand release check](docs/desktop.md#check-a-mod-release).
You can keep the details
in the project and omit them from the Pak. Game-specific installation,
backup and removal belong in a separate program.

## Compatibility and project layout

Only **little-endian generator version 145** has a supported layout. Reprise
identified both available Omega Strikers banks and their object inventories.
In a [Round One practice match](docs/omega-strikers.md#phase-7-practice-match),
the tester heard the replacement intro, theme and return to the intro.
The theme-only variant, other songs and other builds still need in-game
testing. See the [format notes](docs/soundbank-inspection.md).

- `src/Reprise.Core` handles inspection, simulation, conversion, bank writing and packaging.
- `src/Reprise.Cli` formats text and JSON reports.
- `src/Reprise.Desktop` contains the Avalonia interface, view model and platform audio outputs.
- `tests/Reprise.Core.Tests` contains xUnit tests and synthetic fixtures.

Keep proprietary assets, generated inventories and reference tools outside Git.
The project license has yet to be selected. External tools, game assets and
community reference data have separate redistribution terms.

## Credits and Thanks
This project would not have been possible without the documentation of the Omega Strikers modding community.
I'd also like to thank [blals](https://github.com/WWYDF) for maintaining documentation of the Omega Strikers audio files so it was easy to test and verify everything works.

I'd also like to thank my employer, [GreatDaneGames](https://greatdanegames.com/), for allowing me to use company tools for this project.

Optional audio conversion powered by [wav2wem](https://github.com/pas2k/wav2wem) by Pavel Khlebovich ([pas2k](https://github.com/pas2k)), licensed under the GNU General Public License v2.0.
