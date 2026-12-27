# Reprise Desktop

## First session

Run `dotnet run --project src/Reprise.Desktop` or open
`Reprise.exe` in the extracted Windows x64 release. Choose **Add game**
and set the game name and extracted audio folder. This folder can contain
banks and media in different subdirectories. Reprise skips directory links
and limits discovery to 250,000 files. It uses resolved Play routes when
available. A loose media folder can also be browsed by numeric file names.

Choose a game from the profile dropdown to fill the name and JSON path.
Use the gear to edit the selected game's paths. The optional
[title and loop profile](game-specific-settings.md) maps WEM IDs to names
and identifies verified pairs. The game picker switches between saved
configurations. Rescan after changing files. Local game paths are saved
beside the executable in `Reprise.local.json`. Use a writable folder and
keep this file private. Only use trusted executable paths and local settings.
Profile JSON is read as metadata and cannot select executables.

| Setting | Purpose |
| --- | --- |
| Extracted game audio | A read-only source tree containing the original bank and media |
| Title and loop profile | Optional JSON with titles and bank-specific pairs |
| Mod output root | Defaults to `Output`. Clear a custom path and save to restore the default. |
| FFmpeg | Replacement preview for MP3, Ogg Vorbis and other supported WAV layouts, plus conversion |
| vgmstream-cli | Decode original Vorbis WEMs |
| WEM encoder | Automatic, wav2wem (experimental) or Wwise Authoring (advanced) |
| wav2wem | Local executable for export without an Authoring installation |
| WwiseConsole | Alternative encoder from an existing Wwise Authoring installation |

Development builds use the directory containing `Reprise.slnx` for
`Config` and `Output`. Standalone copies use the executable directory.
Profile **Browse** opens `Config`. Other Browse buttons start at the
configured folder or executable's directory when available. Otherwise
they use the default output, extracted audio or tool location. Import
looks for `ReplacementAudio` under a sibling `Reprise-Assets` folder,
then the user's Music folder.

Setup fills blank tool fields from previous game settings, portable
`Tools/FFmpeg/bin` and `Tools/vgmstream` folders, standard Windows program
directories, WinGet links, WWISEROOT and PATH. **Find installed tools**
rescans. Clear a stale path first. Review paths before saving.

Missing FFmpeg and vgmstream have individual, confirmed WinGet install
actions. They request user scope from the winget source with exact IDs
`Gyan.FFmpeg` and `vgmstream.vgmstream`, without upgrading existing tools.
They require Windows App Installer and internet access. If agreements
or installer prompts block unattended setup, install manually and rescan.
**Get Wwise** appears when the advanced option needs a path. It opens
Audiokinetic's download page. Install Authoring there
and rescan for WwiseConsole. No executable comes from a profile.

**Automatic** prefers the configured `wav2wem.exe` when present. Use **Find
installed tools** to locate it in `Tools`, `Tools/wav2wem` or PATH, or browse
to a trusted binary. If the encoder is missing, **Install wav2wem** asks
before downloading [v0.1](https://github.com/pas2k/wav2wem/releases/tag/v0.1)
directly from GitHub. This requires internet access and a writable application
folder. WinGet is unnecessary. Reprise verifies the size and SHA-256 against
the [tested build](audio-conversion.md#phase-9-encoder-checks), installs it
under `Tools/wav2wem/wav2wem.exe` and fills in the path. Choose **Save and scan**
to keep the path. Existing files are never overwritten. Cancel the download
from the footer. A mismatched release requires review before the pin changes.
Without wav2wem, Automatic
only selects WwiseConsole when its Audiokinetic product metadata matches and
the same folder contains `Wwise.exe` and `AKBase.dll`. This check does not run
the console or guarantee that all presets work. Without either tool, browsing
remains available and export prompts for wav2wem. Each game remembers the
selection. Older settings start on Automatic with their saved paths. Open
settings and save to pick up a newly added tool. Explicit choices never
switch silently if a tool is missing or an encode fails.

A single matching numeric WEM takes priority over a numeric WAV, followed
by a decoded `<id>.wem.wav` fallback. Ambiguous candidates of equal priority
are left unresolved. WAV fallback names do not prove asset identity.
Preview supports mono and stereo at 8–192 kHz and up to 192 MiB of
decoded PCM per song. Compatible PCM16 files can play directly.
The player decodes on demand and computes a short-window RMS envelope.
Waveform height is scaled for readability. Output volume applies to the
player only.

## Fades

Set **Fade in (ms)** and **Fade out (ms)** independently from 0 to
60,000 ms. Zero disables a fade. The settings follow the song during
the session, including when switching between original and replacement.
They affect playback and supported replacement exports. The waveform
continues to show the source signal.

Fade-in starts at the beginning. Fade-out ends at B for continuous
loops or at the song end otherwise. It plays on every pass through B.
A return to A skips any fade-in that has already finished by A. For
a seamless loop, start with fade-out off. Each ramp is capped at the
available length. Overlapping linear gains multiply. The split between
intro and theme does not restart the ramps.

## Preview and edit

Select a track. Click the waveform to seek. Space toggles playback when
the timeline has focus, and the arrow keys seek one second at a time.
Import or drop a single MP3, Ogg Vorbis or WAV. Switch between **Original**
and **Replacement** to compare. You can preview a standalone audio file
without a bank if the required decoder is available.

**Set editor** is available from either member of a supported pair.
It joins the original intro and theme in memory if both are available
with matching formats and a valid intro length. Each part button seeks
to its start. **Hear transition** starts three seconds before the handoff.
**Hear repeat** starts up to three seconds before the active loop end.
For **Game loop**, the handoff marker follows the original intro duration rounded to the
nearest frame of the selected audio. The original files stay separate.

For a paired replacement, import the **whole song** from the set editor.
The default repeats just the theme. **Intro → Loop → Intro** moves the return
to the start of the intro. Use **Exit set** to return to the original
theme view. Only explicitly configured, structurally matching two-part
playlists receive this treatment. Names alone never create sets.

Drag the A and B handles, type times such as `0:13.433`, or use **Add loop**.
Hover over A or B and turn the mouse wheel up to move later or down to
move earlier. **Wheel step (ms)** accepts 1–1000 ms and starts at 10 ms
each session. At the other handle, movement stops one frame short.

Pause and click the waveform to position the playhead. Click **+ Place at
playhead**, then **A** or **B**. The keyboard sequence is **+** followed
by **A** or **B** outside text fields. Escape cancels placement.
The editor rejects a placement that puts A at or after B.

Each region stores a start frame, an exclusive end frame and a repeat mode.
Editing a preset creates a custom region. The preset remains available.
Only the selected preview region runs at a time.

| Mode | Result |
| --- | --- |
| Off | Play through the end of the file |
| Continuous | Return from B to A until stopped or skipped |
| Repeat once | Return to A once, then continue through the remaining audio |

Loop positions stay in sample frames. The UI rounds to milliseconds.
A configured playlist boundary or WEM sample loop can provide the initial
region. Other tracks start with repeat off. Select the first region
to restore the preset. The player does not emulate
game commands, speed curves, conditional transitions or encoder artifacts.

## Export

For an eligible single-song playlist, import a replacement, pause where
the opening ends and click **Create intro**. This creates a **Continuous**
region with A at the playhead and B at the end of the song. Adjust A or B
and choose what happens after B. Existing paired sets also offer these
choices on custom continuous loops.

| Repeat choice | Preview and intended game schedule |
| --- | --- |
| Intro → Loop → Loop | Play from the start to B, then repeat A–B |
| Intro → Loop → Intro | Repeat from the start to B, including the opening |

Changing this choice preserves A. If A is zero the choices sound the same.
Export omits audio after B and keeps the input intact. Other custom repeat
modes remain preview only. **Game loop** restores the preset on paired sets.

Single-file intro export is experimental. It produces one WEM and a bank
with the same object layout. In-game playback of the opening depends on
transition behavior. Check both the first pass and the first return before
using a mod. For supported automated single-song playlists, export
neutralizes the original clip curves and uses your fades. Other
automation layouts remain unsupported. See the
[bank findings](omega-strikers.md#single-file-intro-experiment).

Reprise creates or reuses `Output/Omega Strikers` on export
for a game named Omega Strikers. An existing **Mod output root** replaces
`Output` and also gets a subfolder named after the game. Keep the root
outside the game and extracted audio folders.

Choose **Export mod** to review the current game's modified songs, even
while viewing another track. Reprise remembers each song's selected loop.
All eligible songs start checked. Review the titles, media IDs, active loops,
repeat choices and fades. Uncheck songs to leave them out of both files.
Disabled rows explain what needs attention. Paired edits for Juliette and
Vyce use unsupported clip timing and remain preview only. Choose **Confirm
export** to start. The completion window lists the songs saved and the Pak
path. If verification fails, a dialog shows the error and your edits remain
open for another attempt. Temporary folders disappear after either outcome.

Select either a set or its
individual parts if their media IDs overlap.

The selected replacement takes priority over original preview edits.
Without a replacement you can export supported continuous loops and
fades on original audio. Edit paired originals in **Set editor**.
The game uses one active loop per song. Other custom loops for that
source remain available in the project.

Keep the timestamped suggestion or enter a new name. For example, `My Mix`
creates two files in the game's output directory.

- `OmegaStrikers-Windows_My Mix_P.pak` contains the playable mod.
- `OmegaStrikers-Windows_My Mix_P.reprise` contains private editing data
  and full source audio, including audio after B. Keep it for editing.
  Share only the Pak.

Reprise uses the [converter](audio-conversion.md), [package writer](mod-packaging.md)
and Music Reconciler to verify the output before publishing. Existing outputs
are protected. Intermediate conversions are temporary. No files are installed
or removed from the game. Custom timing still needs in-game testing.

## Reopen a mod

Select the same game and matching profile, then choose **Open mod** or drop
a project or Pak into the window. A project works independently of the
original source files. Opening a Pak uses the matching project beside it
when available. A mismatched project is rejected. Reprise asks before
replacing edits on matching songs and keeps other songs in the workspace.
Changes made since the last export are held in memory until you export again.

With only a compatible music Pak, Reprise decodes WEMs using vgmstream
and recovers supported timing from the bank. A theme without its intro
stays a theme-only replacement. Encoded audio has fades baked in and
re-exporting it can reduce quality. Discarded audio, inactive loops and
editor-only choices such as A when repeating from the beginning cannot
be recovered from a Pak alone.

## Missing original audio

If the original media is missing, the waveform shows the required numeric
WEM filename and the configured extracted audio folder. Export that file
from FModel into the folder or its Media subfolder. Click **Rescan game
audio** beside **Add game**. Keep a single copy of each numeric WEM in
the scanned tree. The waveform drop target imports replacement audio.

## Music Reconciler

Select the game with the supported original Omega Strikers bank. Open
**Music Reconciler** below the library and select 2–64 local Pak files
together. Review each WEM ID, track title, duration and source package.
Identical independent audio is included once. For conflicts, choose a
source from the dropdown. A full-song repeat changes shared playlist
settings, so choose its linked intro and theme from the same package.

Choose **Export combined mod** and name the new Pak. Reprise checks the
output against the selected media and rebuilt bank before publishing.
Use the combined Pak on its own. The source mods stay untouched.

A missing `mus.bnk` in a mod is a warning. These files remain selectable.
**Game timing** keeps the original schedule, so a replacement can cut off
or repeat early. **Mod timing** carries verified bank changes. Even if two
WEMs are byte-identical, different timing requires a choice. If no selected
track needs bank edits, the combined Pak contains only WEMs. The original
game bank is still needed to identify supported sources.

The reader accepts uncompressed Pak v3 music overlays mounted at the
Omega Strikers `WwiseAudio/` folder with numeric `Media/*.wem` files and
an optional `Event/mus.bnk`, or directly at `WwiseAudio/Media/` with
numeric WEM filenames. It rejects extra assets, unsupported bank revisions,
unexplained bank edits and compressed or encrypted entries. The list
shows packaged replacements, including any unchanged media bundled by
a mod author. Original WEMs are not required for this check. Playback in
the game remains unverified.

## Planned mod manager

A later, separate component will manage installation, backup, restore
and uninstall. It should keep a per-game history of installed files and
hashes, detect conflicting overrides, verify backups before changes, and
protect unrelated user changes on removal. Keep the file operations
independent of the desktop UI and game profile so other tools can reuse
them. Reprise currently generates mods only.

## Development and distribution

The MVVM window binds to `Workspace`. Core owns profile validation,
library discovery, PCM decoding, waveform analysis and deterministic
loop playback. Windows output uses NAudio.WinMM 2.4.0. The UI uses
Avalonia Desktop, Fluent and Inter 11.3.24. Their package metadata declares
MIT licensing. Review package notices, native dependencies, font licenses
and external tool terms before redistribution. The test build includes
the .NET runtime. Audio executables, personal settings, games and community
catalogs are separate from the source distribution. A clean-machine test
is still required.
