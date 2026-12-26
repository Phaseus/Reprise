# Reprise Desktop

## First session

Run `dotnet run --project src/Reprise.Desktop` or open
`Reprise.Desktop.exe` in the Windows x64 publish folder. Choose **Add game**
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
| WwiseConsole | Encode replacement WEMs during export |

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
**Get Wwise** opens Audiokinetic's download page. Install Authoring there
and rescan for WwiseConsole. No executable comes from a profile.

A single matching numeric WEM takes priority over a numeric WAV, followed
by a decoded `<id>.wem.wav` fallback. Ambiguous candidates of equal priority
are left unresolved. WAV fallback names do not prove asset identity.
Preview supports mono and stereo at 8–192 kHz and up to 192 MiB of
decoded PCM per song. Compatible PCM16 files can play directly.
The player decodes on demand and computes a short-window RMS envelope.
Waveform height is scaled for readability. Output volume applies to the
player only.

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
The default repeats just the theme. **Repeat full song** moves the return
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

For a supported replacement intro/theme set, select a **Continuous**
custom loop. The mod plays the opening once and repeats A up to B.
When A is zero, the entire range up to B repeats. Export omits audio
after B and leaves the source file intact. Other custom modes and custom
loops on single sources remain preview only. **Game loop** still uses
the original intro length and the selected preset repeat behavior.

Reprise creates or reuses `Output/Omega Strikers` on export
for a game named Omega Strikers. An existing **Mod output root** replaces
`Output` and also gets a subfolder named after the game. Keep the root
outside the game and extracted audio folders.

Select the replacement on the supported Omega Strikers bank and choose
**Export mod**. Keep the timestamped suggestion or enter a mod name.
For example, `My Mix` creates the conversion folder `My Mix` and
`OmegaStrikers-Windows_My Mix_P.pak` in the game's output directory.
If either exists, choose another name. Reprise uses the existing
[converter](audio-conversion.md) and [package writer](mod-packaging.md).
A failed packaging step can
leave a verified conversion folder. No files are installed or removed from
the game. Test one music override at a time.

Replacements, the per-song repeat choice and custom loops are session
edits. Saving and reopening projects and supporting more complex sets
need additional work. Custom timing is experimental and in-game playback
remains unverified.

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
