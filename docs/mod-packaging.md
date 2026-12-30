# Phase 7 — Omega Strikers Windows test packages

The `package` command creates a small, standalone Unreal Pak override.
It takes one [conversion folder](audio-conversion.md) and the original
extracted `mus.bnk`. It never searches for an installation or deploys
files. The current evidence covers [one Windows build](omega-strikers.md#phase-7-archive-evidence).

```powershell
dotnet run --project src/Reprise.Cli -- package "path/to/TestOutput/full-song" --original-bank "path/to/Event/mus.bnk" --output "path/to/TestOutput/OmegaStrikers-Windows_Reprise_P.pak" --json
```

Supply a new output path in an existing directory. The conversion folder
must contain only `mus.bnk` and one or two matching numeric WEMs.
Use the original unmodified bank as the reference for every variant.
The generated bank already determines the loop mode. To switch it,
run `convert` again with the desired options and a fresh directory.

Desktop custom export supplies the conversion report to verify the requested
split, total frames, rate, IDs and repeat mode against the generated files.
Standalone CLI packaging still checks the original intro split.

The text or JSON report includes the expected intro and main durations in
milliseconds, repeat choice, archive size, effective entry paths and
SHA-256 hashes. For a single source, playlist behavior stays unchanged.
Durations describe the audio before game commands, transitions and tempo
or playback-speed changes. WEM metadata checks do not decode packets.

## Manual Round One listening test

Use a private, repeatable test environment. Keep a verified backup of
any existing music mod outside the installation. Close the game before
each file change. Leave the original game archive untouched.

1. Establish a baseline with conflicting music mods absent. Record the
   map, mode, game build and the transition from character select.
2. Test the full-song variant alone using the same game state. If replacing
   a prior music mod, replace only its custom Pak. A minimal package carries
   just the Round One bank and two WEMs. Other custom songs from the previous
   mod will be absent during this test.
3. Restart between runs. Swap in the theme-only variant, with the same
   filename and location, and repeat. Never load both together.
4. After testing, restore the previous custom mod from the backup or set
   aside the test Pak. Confirm the baseline returns.

For the supplied WAV, the nominal intro is 13.433 seconds. From the first
audible **theme** frame to the next boundary, expect about **3:00.683**.
From the beginning of the intro that is **3:14.116**. The original event
includes a Seek action, so record actual times from a consistent audible
reference. A game state change before the boundary makes that run inconclusive.

| Observation | Full song | Theme only |
| --- | --- | --- |
| Character select to loading | Intro | Intro |
| First map entry | Theme follows intro | Theme follows intro |
| First theme end | Opening returns | Theme returns directly |
| Next boundary | Theme follows opening | Theme returns directly |

Record whether the replacement played, whether the join clicked or paused,
which section returned, and whether the old roughly 17.7-second silent
interval was audible. Record any cutoff or drift across two repeats. If
the game refuses the package, stop the test and restore the prior setup.
A successful launch alone does not verify timing.

## Validation and format

The profile checks the original bank's SHA-256 against the inspected
revision. For each supplied WEM it requires a single matching bank route
and a supported Vorbis header without sample loops. It reconstructs the
conversion plan using measured WEM frames and sizes. It infers the order
from the original playlist and checks the actual loop fields. The bank must
match the expected edits byte for byte, including preservation of unknown
data. Keep generated sets private because they contain game and user audio.

The writer targets an uncompressed, unencrypted Pak v3 with mount
`../../../OmegaStrikers/Content/WwiseAudio/`. Game entries use
`Event/mus.bnk` and `Media/<id>.wem`. Entry names come from the profile
and numeric IDs. No filesystem paths are taken from an archive.

The layout was checked against the installed Unreal Engine PakFile header,
a local v3 mod and the UnrealPak utility. Each payload follows a 53-byte
header. The local offset is zero. The index repeats the headers with
absolute offsets. Positive length-prefixed ASCII strings include a terminal
zero. The 44-byte footer stores magic 0x5A6F12E1, version 3, 64-bit index
offset and size, and the index SHA-1 checksum. SHA-1 is used for format
compatibility. Reports use SHA-256. No engine binaries are bundled.

Before publishing, Reprise checks the footer and index bounds, names, sizes,
offsets, flags, checksums, and every payload byte against the locked inputs.
It publishes by moving a verified temporary file without overwriting.
Existing destinations, protected asset directories, directory links,
the conversion directory and folders named `Paks` are refused.
General Pak extraction, compression, IoStore, mod merging, deployment
and in-game compatibility checks remain outside this command.

## Optional mod details

The private REPRISE1 manifest has an optional `Metadata` object covered
by the existing index checksum. Desktop Pak exports can include the same
object as UTF-8 JSON in a single final uncompressed entry under the
WwiseAudio mount. Its name is `Reprise/<ID>.json`, where ID is the first
16 bytes of the SHA-256 digest of the JSON in uppercase hexadecimal.
The identifier checks consistency and avoids collisions between different
details. It does not authenticate the author. There is no trailing data
after the Pak footer. The media-only mount does not allow this entry.

Version 1 uses `Version` (the schema number 1), optional `ModVersion`
(an author-supplied release label up to 64 characters, omitted if blank),
`Name`, `Author`, `DownloadSource` (an
HTTPS page or empty string) and `ImageRgba` (null or unpadded Base64url
encoding of 256 × 256 premultiplied RGBA8 pixels, top row first).
Names are limited to 120 characters each, the address to 2048 and the
Pak entry to 384 KiB. Only the public details go in this entry.
Reprise checks the path, bounds and checksums and reads it in memory.
It never stages this file as audio or follows its URL automatically.
Readers that reject unknown JSON properties may require a newer Reprise
build to open a Pak containing `ModVersion`.

Tests compare the game entries including local headers byte for byte
with and without details. A local Omega Strikers test using a synthetic
tone and the supported bank also preserved the bank and both WEMs.
UE 5.1 UnrealPak listed all four entries. These checks do not establish
in-game behavior. Compare the same edit with and without details in
separate game sessions, checking loading, the intro and repeated loops.
