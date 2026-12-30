# Reprise Desktop

## Interactive tutorial

On first launch, choose **Start tutorial** or **Skip**. Reprise remembers
either choice (including closing the prompt) by creating `Reprise.local.json`
beside the executable, even before you add a game. Copies with an existing
settings file go straight to the workspace. Open **Help → Interactive
tutorial** in the lower right at any time to start again.

The guide highlights controls in the real workspace. Choose a topic from
the list or use **Back** and **Next**. You can skip any step. **End tutorial**
and **Finish** leave your edits in place. Normal saves, imports and exports
have their usual effects. Moving between lessons never confirms them for you.

For a first profile, start with the extracted audio folder and **Generic**.
In **Config Editor**, add a title for a numbered file, type one category per
line, validate, and save a copy. Apply the new JSON in **Game settings**.
In **Sound Library**, check the bank and WEM ID before importing a replacement.
The original bank stays untouched. A profile supplies names and optional
playlist information. It cannot add export support for a new game.

To practice without game assets, jump to **Set loop points** and import a
local PCM16 WAV with no game selected. Try **Continuous**, then **Play from A**.
The guide shows the current loop times. Standalone audio is preview-only.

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
| WEM encoder (Windows) | Automatic, wav2wem (experimental) or Wwise Authoring (advanced) |
| wav2wem (Windows) | Local executable for export without an Authoring installation |
| WwiseConsole (Windows) | Alternative encoder from an existing Wwise Authoring installation |

Development builds use the directory containing `Reprise.slnx` for
`Config` and `Output`. Standalone copies use the executable directory.
Profile **Browse** opens `Config`. Other Browse buttons start at the
configured folder or executable's directory when available. Otherwise
they use the default output, extracted audio or tool location. Import
looks for `ReplacementAudio` under a sibling `Reprise-Assets` folder,
then the user's Music folder.

On Windows, setup fills blank tool fields from previous game settings, portable
`Tools/FFmpeg/bin` and `Tools/vgmstream` folders, standard Windows program
directories, WinGet links, WWISEROOT and PATH. **Find installed tools**
rescans. Clear a stale path first. Review paths before saving.

On Windows, missing FFmpeg and vgmstream have individual, confirmed WinGet install
actions. They request user scope from the winget source with exact IDs
`Gyan.FFmpeg` and `vgmstream.vgmstream`, without upgrading existing tools.
They require Windows App Installer and internet access. If agreements
or installer prompts block unattended setup, install manually and rescan.
**Get Wwise** appears when the advanced option needs a path. It opens
Audiokinetic's download page. Install Authoring there
and rescan for WwiseConsole. No executable comes from a profile.

**Automatic** prefers Wwise Authoring and falls back to wav2wem. Use **Find
installed tools** to detect Wwise and locate wav2wem in `Tools`, `Tools/wav2wem` or PATH, or browse
to a trusted binary. If the encoder is missing, **Install wav2wem** asks
before downloading [v0.1](https://github.com/pas2k/wav2wem/releases/tag/v0.1)
directly from GitHub. This requires internet access and a writable application
folder. WinGet is unnecessary. Reprise verifies the size and SHA-256 against
the [tested build](audio-conversion.md#phase-9-encoder-checks), installs it
under `Tools/wav2wem/wav2wem.exe` and fills in the path. Choose **Save and scan**
to keep the path. Existing files are never overwritten. Cancel the download
from the footer. A mismatched release requires review before the pin changes.
Automatic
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

## Linux audio preview

Reprise sends mono or stereo PCM16 to the default PulseAudio output.
Use a running PulseAudio server or the PulseAudio compatibility service
on PipeWire. The client libraries `libpulse-simple.so.0` and `libpulse.so.0`
come from `libpulse0` on Ubuntu. WSLg provides the server, but the Ubuntu
distribution still needs the client libraries. On a minimal Ubuntu 22.04
WSLg installation, also check for `libice6` and `libsm6` if the window
fails to open.

Drop a PCM16 WAV into the editor to test playback without a game or
decoder. For compressed audio, open **Add game** or **Game settings**.
Reprise checks previously saved paths, portable executables in `Tools`
and absolute directories on the Linux `PATH`. Clear stale paths and use
**Find installed tools** to search again. Review the detected paths or
use **Browse** to choose trusted Linux executables.

If a tool is missing, use its install button and confirm the download.

| Action | Preview formats | Linux x64 download | Installed path |
| --- | --- | --- | --- |
| **Install FFmpeg** | MP3, Ogg Vorbis and supported non-PCM16 WAV | [FFmpeg 9.1 LGPL build](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-11-30-12-45), 56 MiB | `Tools/FFmpeg/bin/ffmpeg` |
| **Install vgmstream** | Wwise Vorbis WEM | [vgmstream r2168](https://github.com/vgmstream/vgmstream/releases/tag/r2168), 3.4 MiB | `Tools/vgmstream/vgmstream-cli` |

The downloads require internet access and a writable folder on a filesystem
that permits execution. FFmpeg extraction uses `/usr/bin/tar` and
`/usr/bin/xz` (`xz-utils` on Ubuntu). Allow about 200 MiB of temporary
and installed space for FFmpeg. Reprise checks the size and SHA-256 of
both the archive and the extracted program. It saves only the requested
executable, leaves existing files intact and offers **Cancel download**.
No system packages are installed. If a pinned release becomes unavailable,
use **Browse** to supply a trusted local build.

Choose **Save and scan** to remember the paths for the game. Without
a selected game, MP3 and Ogg preview can use the verified portable FFmpeg
install.

Linux uses **FFmpeg** for both decoding and experimental WEM export.
The portable build includes libvorbis. The editor automatically uses the
native writer, even if a copied configuration specifies a Windows encoder.
For best results use a matching original WEM. The export target must be
mono or stereo at 44.1 or 48 kHz. If a local FFmpeg lacks libvorbis or
produces an unknown setup, clear its path and choose **Install FFmpeg**.
See [offline checks and limitations](audio-conversion.md#native-linux-wem-export)
before testing a Pak in game.

On Ubuntu 22.04 under WSLg, synthetic three-second stereo MP3, Ogg Vorbis
and Wwise Vorbis WEM previews decoded to 144,000 frames at 48 kHz each.
The Reprise output stream reproduced the 400 Hz test tone in all three
cases. This check covers the pinned downloads and synthetic files.

If the player reports a connection error, check the audio service and
default output in the same desktop session, then press **Play** again.
Under WSLg, check that `PULSE_SERVER` points at the WSLg socket.
The Linux player requests 50 ms of buffering. The playhead tracks frames
submitted for playback and can lead the audible output by the device latency.

## Match original volume

With a replacement selected, choose **Match original volume**. Reprise
compares the loudness of the complete original and replacement before
fades or trimming at B. For a paired replacement it measures the joined
original intro and theme. Both parts get the same gain, preserving the
balance between them. A theme-only import uses just the original theme.

The editor shows the gain in dB and the two input loudness readings in
LUFS. A negative gain turns the replacement down. Reprise limits the gain
for peak headroom and caps boosts at 24 dB. If a limit applies, the result
can be quieter than the original. See [measurement and limits](audio-conversion.md#original-volume-matching).
Game mixing, fades, trimming and encoding can also change what you hear.

Matching starts off for each new replacement. Applying or removing a
match pauses playback. Compare **Original** and **Replacement** at the
same player volume. **Remove match** restores the unadjusted level.
The adjustment applies to the replacement in normal playback, loop
auditioning and export. It stays with the private project. The source
files, waveform and player volume slider stay unchanged.

Matching requires FFmpeg with the loudnorm filter and readable originals.
Vorbis WEMs need vgmstream. A missing original, silence, audio shorter
than 400 ms or cancellation leaves the level unchanged. Use the footer
to cancel. If you replace a file on disk, import it again and remeasure.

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

Scroll over the waveform to zoom around the pointer, down to a 20 ms
view on longer clips. Over A or B, hold Ctrl to zoom instead of moving
the point. The **−** and **+** buttons zoom around the playhead when
visible. Drag the pan slider, Shift-drag or middle-drag the waveform,
or use Shift+wheel to move along the track. **Fit** restores the full view.
With the waveform focused, use Ctrl+plus or Ctrl+minus to zoom, Page Up
or Page Down to pan half a view, and Home to fit. Zooming and panning
leave the playhead, loop and saved project unchanged.

**Set editor** is available from either member of a supported pair.
It joins the original intro and theme in memory if both are available
with matching formats and a valid intro length. Each part button seeks
to its start. **Hear transition** starts three seconds before the handoff.
**Hear repeat** starts up to three seconds before the active loop end.
For **Game loop**, the handoff marker follows the original intro duration rounded to the
nearest frame of the selected audio. The original files stay separate.

**Audition loop** repeatedly plays the two seconds leading up to B and
the two seconds after the return to A or the beginning. A brief pause
separates previews. Short loops of four seconds or less play intact.
The editor applies the current fades, crossfade and volume match. Adjusting a
handle restarts the audition at the new boundary. **Stop audition** or
pause to restore the previous position. Seeking resumes normal playback
at the chosen position. Auditioning works in **Continuous** and **Repeat
once** without consuming a repeat or changing the export.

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

## Loop Assistant

Set rough A and B points, then open **Loop Assistant** below the waveform.
The assistant looks near those points. Choose the beat or phrase yourself.

1. Set **Range (ms)** to the maximum distance either side of a handle.
   It starts at 20 ms and accepts 1–250 ms.
2. Choose **Snap A** or **Snap B** to find a nearby zero crossing.
   **Improve loop** searches both ends for a smoother transition in
   the raw audio. If playback returns to the beginning, it keeps A fixed.
   You can combine suggestions. Each search starts at the proposed points.
3. Review the offsets and dashed gold lines. Zoom in for small movements.
   **Click risk** estimates how abruptly the waveform changes at the
   return, including fades, volume matching and crossfade. An arrow
   shows when the rating changes. Even a low rating can sound off beat.
4. Choose **Hear suggestion** to repeat the proposed join. **Stop audition**
   restores the playhead. **Accept** changes the selected loop or creates
   a new loop from a preset. If repeat was off, accepting enables Continuous.
   **Revert** keeps the previous settings.

Only accepted edits affect normal playback, project files and exports.
Closing the panel, editing a handle or switching loops or sources clears
a pending suggestion. Reverting a suggestion leaves other edits intact.

For a difficult join, try **Crossfade (ms)** at 5–20 ms. Zero disables it.
The gold band marks the blend before B. Reprise blends into the audio
immediately before the return point. When the return is at or near zero,
it mirrors the opening to fill missing audio. A long blend can bring a
distinct sound from the intro into every repeat. Listen before accepting.
Fade-out still applies after the blend and can leave a dip at the join.

Each loop remembers its own duration up to 250 ms. The blend is capped at
half the repeating section. Loops shorter than four frames skip blending.
**Repeat once** blends only the pass that jumps back. **Continuous** also
supports crossfades on [export](#export) for supported custom loops.
See [audio processing details](audio-conversion.md#loop-crossfades).

## Undo and redo

In the Sound Library, use **Undo** (Ctrl+Z) or **Redo** (Ctrl+Y or
Ctrl+Shift+Z). Text fields keep their own shortcuts while focused.
Each song has up to 100 steps. A handle drag counts as one edit, and
rapid changes to the same title or spinner are grouped. History covers
imports, reverts, loops, accepted Loop Assistant changes, fades, volume
matching and tracklist titles. Playback and zoom do not add steps.

Switching songs or saving keeps history. Undoing back to the saved version
clears that song's unsaved changes. A new edit clears its redo steps.
Opening a mod resets history for the songs it loads. History stays in
memory and ends when you switch projects or close Reprise. Keep imported
files available so Reprise can reload them when restoring an edit.

## Generate a tracklist

Choose **Tracklist** in the Sound Library to review every modified song,
including preview edits. For an upload, use **Tracklist** in the export
review or completion window to list only the selected songs.

Each row maps a game title to its replacement. Paired intros and themes
share a row. **Include WEM IDs** adds the media numbers. New imports
start with the filename without its folder or extension. Review filenames
before sharing and edit **Tracklist title** on the replacement to add
artist credits or correct a name. Projects remember these titles.
Older projects and reopened Paks can show **Unknown replacement** until
you supply a title. Edits using the game's audio show **Original audio**.

Choose plain text, Markdown or Discord formatting. **Copy** puts the
preview on the clipboard. **Save as…** writes a new UTF-8 `.txt` or
`.md` file. Choose a different name if the file already exists.

## Mod details

After editing a song, choose **Mod details** in the Sound Library or
Projects. The export review also offers this editor. The optional display
name can differ from the output filename. **Mod version** is an optional
release label of up to 64 characters. Projects shows the label beside the
file type for both projects and Paks. Older files can leave it unspecified.
Add the author, a PNG or JPEG
image and an HTTPS download page. Reprise fits the image into a 256 × 256
square with transparent padding. It stores the thumbnail without the
original path or photo metadata. The input limit is 16 MiB, 16,777,216
pixels and 8192 pixels per side.

**Apply** changes the current project. Save to keep those edits. Clear
the fields and remove the image to remove the details. Projects retain
details when **Include details in Pak** is unchecked. The checkbox appears
when details exist and starts checked each time you export. Review public
credits and the entire URL before sharing. Avoid private download tokens.
The Mod Reconciler starts with blank details for a combined export.

In **Projects**, choose **Files…** and then **Mod details…** to inspect
saved details without loading the audio. The button appears only for
files containing details. Open the project or import the Pak to edit
them. Importing into a blank project adopts the mod's details. Merging
songs into an existing project preserves the current attribution.
**Open page** opens a browser on request. Links and credits are supplied
by the author and are unverified.

### Check a mod release

Reprise recognizes these HTTPS download pages and shows a check button
for the matching site. The check runs only when you click the button.

| Button | Download page | What Reprise checks |
| --- | --- | --- |
| **Check GitHub** | Repository or release link | The repository's latest public stable release tag. **View latest** opens that release even when the saved link points to an older tag. |
| **Check GameBanana** | `gamebanana.com/mods/<id>` | The version on the mod page via API v11. Obsolete submissions and missing versions require manual review. Separate `/sounds/` pages use **Open page**. |
| **Check Thunderstore** | `thunderstore.io/c/<community>/p/<publisher>/<package>/` or `thunderstore.io/package/<publisher>/<package>/` | The latest active version of the matching package, even when the saved page points to an older version. Deprecated packages require manual review. |

These checks use public data without a sign-in. Reprise sends the repository
name and owner to GitHub, the mod ID to GameBanana or the publisher
and package name to Thunderstore.
It omits the saved link's query parameters, local version, image and audio.
A page or repository can contain multiple files. Check that the published
version applies to your particular download.

Numeric versions with one to four parts can include a leading `v`.
For example, `v1.10` is newer than `1.9` and matches `1.10.0`.
Different preview or custom labels require manual comparison. For
all other sites, use **Open page** to visit the author's saved link
in your browser. This also works if Thunderstore's experimental API
changes or becomes unavailable. Opening a mod never initiates an
update check. Reprise does not install or update mods.

Older readers that accept only WEMs and a bank may reject Paks with
details. Uncheck **Include details in Pak** for the original layout.
See the [archive verification notes](mod-packaging.md#optional-mod-details).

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

For sets with [recognized trims and fades](replacement-simulation.md#paired-clip-normalization),
export automatically uses the replacement split and your fade settings. The export
review identifies these sets. Keep both parts together when combining mods, even
when repeating from A. Test the first transition and repeat in game.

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
Disabled rows explain what needs attention. Juliette and Vyce support
paired export on the supported Omega Strikers bank. Reprise replaces
their original clip timing and fades with your split and fade settings.
Check the transitions in game after export. Choose **Confirm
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
- `Projects/OmegaStrikers-Windows_My Mix_P.reprise` contains private editing data
  and full source audio, including audio after B. Keep it for editing.
  Share only the Pak.

If the Pak already exists, **Change name** returns to the export form with
the song selection intact. **Overwrite Pak** replaces the file shown in the
prompt after verification. Reprise keeps existing private projects and
adds a number such as ` (2)` to the new project name when needed. The
completion window shows both paths. A failed conversion leaves the old
Pak in place. Mod Reconciler also offers overwrite for previous outputs
and protects the Paks being combined.

Reprise uses the [converter](audio-conversion.md), [package writer](mod-packaging.md)
and Mod Reconciler to verify the output before publishing.
Intermediate conversions are temporary. No files are installed
or removed from the game. Custom timing still needs in-game testing.

## Save and switch projects

Select the game and matching profile. Open **Projects** to see that game's
files, newest first. Reprise looks in the game's output directory and its
`Projects` subfolder. A custom **Mod output root** applies to both. Each
file has its own row and size, even when two files share a name.
**Reprise Project** identifies a `.reprise` file, including older projects
in the output directory. **Unreal Archive** identifies a `.pak`. Choose **Refresh**
after copying files, or **Open from file…** to browse elsewhere.

Choose **Files…** beside a project to see the WEMs targeted by its saved edits,
including paired intros. To inspect a downloaded music Pak, copy it into the
game's mod output directory and choose **Refresh**, then **Files…** on its
**Unreal Archive** row. Reprise lists indexed WEMs and any included music bank
for supported uncompressed Omega Strikers Pak v3 files. Titles come from
the current library. This reads the index without opening the project,
extracting audio or comparing file contents with the original game.

In **Sound Library**, check **Modified only** beside the category filter to
see saved and unsaved edits in the current project. Search and category
filters still apply. Reverting a track removes it from the filtered list.
Starting a new project clears **Modified only**.

The window title shows the Reprise version and current project name. A
pencil-and-paper icon beside the project name above the library search
means you have unsaved changes. Saving or restoring the last saved settings
clears the icon. Saved edits still appear under **Modified only**.

- **Revert track…** removes the selected entry’s replacement, loops and fades after confirmation.
  Choose the individual intro in the library to remove an accidental intro edit while keeping the set.
  **Revert set…** clears the theme and its set edits together. Saved files stay unchanged.
  **Original** only switches the preview.
- **Save** in the Sound Library updates the open project in place. Untitled
  projects open **Save as…**. **Ctrl+S** works in the Sound Library and
  Projects. The Config Editor has its own save controls.
- **Save as…** writes all edited songs to a private file such as
  `Output/Omega Strikers/Projects/My draft.reprise`. It includes source
  audio, all custom loops for the active source, the selected loop, repeat
  settings, loop crossfades, fades and volume matches. It needs the supported original music bank and any
  required audio decoders. It does not run an encoder or create a Pak.
  An existing project name prompts for confirmation and shows the destination.
  Reprise verifies the new file before replacing the previous project.
  Choose a fresh name to keep both versions. Saving leaves exported Paks
  unchanged. A project can share a name with an existing Pak.
- **Import** on an archive starts a new, unsaved project from its encoded
  audio. To resume editing with the full sources, open the project instead.
- **Open** checks the file, game profile and audio before switching the
  current game's edits and returning to the Sound Library. **New project**
  starts with the original tracks. Neither action changes saved files.
  If you have unsaved changes, choose **Keep current edits** to go back
  and save a copy first. A dot beside the project name indicates unsaved edits.
- **Export mod** creates a playable Pak and a project for only the checked
  songs. Exporting a copy leaves the open project's Save destination unchanged.
  A partial export leaves other edits in memory.

On exit Reprise reviews unsaved projects one game at a time, starting
with the current game. **Save** verifies the project before continuing.
**Discard** permits closing without saving that game's changes. **Cancel**
or Escape keeps the app open. A canceled or failed save also stops the
exit. Earlier successful saves remain on disk, and any projects marked
for discard are still available in memory if you cancel. Reverting every
track leaves no songs to save. The previous project file stays intact.
Standalone previews have no project. There is no autosave or crash recovery.

Projects support 1–64 non-overlapping songs from one supported bank.
Drafts can include loop modes that cannot be exported. If a replacement
or set also has separate preview loops on the original track, clear those
preview loops before saving. Reprise refuses to silently drop them.

## Reopen a mod

To merge songs, choose **Open mod** in the Sound Library or drop a project
or Pak there. Reprise asks before replacing edits on matching songs and
keeps other songs in the workspace. A project works independently of the
original source files. Importing a Pak always reads the archive itself,
even when a project has the same name.

For a compatible audio Pak, Reprise decodes WEMs using vgmstream
and recovers supported timing from the bank. A theme without its intro
stays a theme-only replacement. Encoded audio has fades, crossfades and volume changes baked in and
re-exporting it can reduce quality. Discarded audio, inactive loops and
editor-only choices such as A when repeating from the beginning cannot
be recovered from a Pak alone.

## Missing original audio

If the original media is missing, the waveform shows the required numeric
WEM filename and the configured extracted audio folder. Export that file
from FModel into the folder or its Media subfolder. Click **Rescan game
audio** beside **Add game**. Keep a single copy of each numeric WEM in
the scanned tree. The waveform drop target imports replacement audio.

## Mod Reconciler

Choose **Help → Mod Reconciler tutorial** to jump to the final lesson.
With one supported original bank loaded, **Open reconciler** starts a guide
inside Mod Reconciler. It tracks unresolved choices, points out linked
parts and explains when to export. **Show tutorial** and **Hide tutorial**
toggle the guide without changing your selections.

Select the game with the supported original Omega Strikers bank. Open
**Mod Reconciler** below the library and select 2–64 local Pak files
together. Review each WEM ID, track title, duration and source package.
Identical independent audio is included once. For conflicts, choose a
source from the dropdown. A full-song repeat changes shared playlist
settings, so choose its linked intro and theme from the same package.

Choose **Preview** beside a version to hear the WEM from that Pak.
Pause, seek, change preview volume or stop using the player below the
list. Previewing another version stops the previous one. The player
starts at the editor's volume and has its own slider. Listening does
not change any dropdown selection. The preview plays a single WEM
without simulating the bank schedule or linked transitions. It needs
vgmstream configured in **Game settings**. Merging still works without it.

Choose **Export combined mod** and name the new Pak. Reprise checks the
output against the selected media and rebuilt bank before publishing.
Use the combined Pak on its own. The source mods stay untouched.

A missing `mus.bnk` in a mod is a warning. These files remain selectable.
**Game timing** keeps the original schedule, so a replacement can cut off
or repeat early. **Mod timing** carries verified bank changes. Even if two
WEMs are byte-identical, different timing requires a choice. If no selected
track needs bank edits, the combined Pak omits the bank. The original
game bank is still needed to identify supported sources.

The reader accepts uncompressed Pak v3 audio overlays mounted at the
Omega Strikers `WwiseAudio/` folder with numeric `Media/*.wem` files and
an optional `Event/mus.bnk` and optional Reprise details, or directly at `WwiseAudio/Media/` with
numeric WEM filenames. It rejects extra assets, unsupported bank revisions,
unexplained bank edits and compressed or encrypted entries. The list
shows packaged replacements, including any unchanged media bundled by
a mod author. Original WEMs are not required for this check. Playback in
the game remains unverified.

## Mod installation

Reprise creates and inspects mods. Installation, backup, restoration and
removal depend on the game and belong in a separate program.

## Development and distribution

The MVVM window binds to `Workspace`. Core owns profile validation,
library discovery, PCM decoding, waveform analysis and deterministic
loop playback. Windows output uses NAudio.WinMM 2.4.0. Linux loads the
system PulseAudio client on demand. Ubuntu lists the client under
LGPL-2.1-or-later. The release archives omit the PulseAudio libraries and
server. The UI uses
Avalonia Desktop, Fluent and Inter 11.3.24. Their package metadata declares
MIT licensing. Review package notices, native dependencies, font licenses
and external tool terms before redistribution. The test build includes
the .NET runtime. Audio executables, personal settings, games and community
catalogs are separate from the source distribution. A clean-machine test
is still required.
