# Omega Strikers — SoundBank evidence

**Round One passed a manual full-song loop test in practice mode.** Both
packaged variants passed offline checks. The bank stores clip lengths,
segment lengths and markers separately. Their individual contributions
to reported cutoffs and silence remain unresolved.

## Scope and method

The two available banks report generator version 145 and project ID 10979. Findings apply to this extraction only. Byte offsets below are decimal from the beginning of `mus.bnk`. File sizes and short SHA-256 prefixes identify the samples.

| Bank | Bytes | SHA-256 prefix | Bank ID | Chunks in file order | HIRC objects |
| --- | ---: | --- | ---: | --- | ---: |
| `Init.bnk` | 7,818 | `230d093425a2` | 1355168291 | BKHD, INIT, STMG, HIRC, ENVS, PLAT | 62 |
| `mus.bnk` | 20,681 | `e9b18fc6d151` | 712897226 | BKHD, HIRC | 129 |

[wwiser](https://github.com/bnnm/wwiser) v20260808 provided the field names and object hierarchy via its XML dump. Direct little-endian reads at the reported offsets confirmed the numeric references and timing values below. [vgmstream-cli](https://github.com/vgmstream/vgmstream) r2168-73-gcd98dc33 in metadata-only mode (`-m -I`) supplied sample counts and rates. Both bank hashes matched before and after inspection. These are development observations beyond the Phase 1 CLI's object inventory. The tools, dumps and game data are outside the repository.

## Observed links in the music bank

1. Event **712897226** at ID offset 20668 lists Play **862354897** and Seek **588416214** at 20673 and 20677. Both target music switch container **391551614** at 20609 and 20641. The bank ID, event ID and switch group ID happen to share the same number. Their roles remain distinct.
2. The switch has 36 children comprising 35 music random/sequence containers (playlists) and one direct segment. Its decision tree maps 37 keys to 37 distinct targets. One target, **616159328** at 20314, has no matching HIRC object in either bank. Its meaning is unresolved.
3. The playlists reference 44 segments. Their nonzero playlist segment IDs match their child lists, and each child's parent ID points back. Segment **797692208** points directly to the switch. Each of the 45 segments has one track with a matching parent reference. Each track has one source and one clip referring to the same source ID.
4. None of the 45 distinct source IDs can be located through a DIDX/DATA pair in these banks. All 45 source records have stream type zero, labeled `Data/bnk` by wwiser. Among 2,223 extracted WEMs, **15** filenames match a source ID. All 15 file sizes match the corresponding in-memory media sizes. The other 30 IDs have no numeric filename match in this extraction. Packaging, loading and runtime availability remain open questions.

## Example with different source and segment lengths

Switch key **1245246567** at 20322 maps to playlist **95821429** at 20326. The playlist references segment **284276005** at 2416. That segment lists track **395982098** at 2163. Its source and clip both reference media **477004663** at 1979 and 1996.

| Field | Offset | Time in milliseconds, rounded for display |
| --- | ---: | ---: |
| Clip play position | 2004 | −555.063282 |
| Begin trim | 2012 | 555.063282 |
| End trim | 2020 | 0 |
| Clip source duration | 2028 | 107493.375 |
| Segment duration | 2194 | 106938.311718 |
| First marker | 2210 | 523.204893 |
| Last marker | 2223 | 100695.652174 |

The matching WEM reports 5,159,682 samples at 48,000 Hz. Computing `samples × 1000 / sampleRateHz` gives 107493.375 ms. The same comparison agrees with the clip source duration within 0.001 ms for all 15 matches, including a 44,100 Hz source. Comparisons use unrounded values with a 0.001 ms tolerance to exclude floating-point noise.

Across all 45 segments, 18 segment durations differ from the corresponding clip source duration. Each segment has two ordered markers. Two first markers occur after zero and 18 final markers precede the segment end. All 35 playlist source synchronization rules are labeled `ExitMarker`, while the six switch rules are labeled `Immediate`.

## Reprise cross-check and community names

The Phase 1 CLI independently reports the bank IDs, sizes and HIRC counts
above. It reads 45 track sources and 45 clips. Its clip for track 395982098
starts at byte 1992 and agrees with all four clip times in the example.
The separate reference inspection supplied the original event chain, segment
timing, markers and transitions. Phase 2 now reads these from the bank.

### Phase 2 cross-check

On the same extraction, `inspect --music --json` resolves 45 Play routes to
45 distinct source IDs. It reports 81 music nodes, 45 tracks, 90 markers,
79 playlist records, 37 switch choices and 41 transition rules. The unlisted
switch target **616159328** is flagged at byte 20314 and excluded from routes.
The path for source **477004663** includes playlist item **393278731**.
The calculated clip window runs from approximately 0 to 106938.311718 ms.
The span between the candidate cues is 100172.447281 ms.

An independent comparison with the saved wwiser dump matched 781 numeric
fields by byte offset and field name. These include 81 node IDs, 45 segment
durations, 180 marker IDs and positions, 237 playlist fields, 74 switch fields
and 164 transition fields. The comparison used an absolute tolerance of
0.00000001 for numeric differences. Both file hashes remained unchanged.

The calculated clip end differs from the segment end by at most 0.010372 ms
across all 45 paths, despite 18 source durations differing from their segment
durations by more than 0.001 ms. One calculated clip start, source **828749025**,
is approximately 794.70 ms after segment zero. The other 44 start within
0.001 ms of zero. This supports the signed clip window calculation on this
sample. Which portion plays in game remains an open question.

The [community WEM ID guide, Music tab](https://docs.google.com/spreadsheets/d/1j8Oh-3xbl9yhFDyw2dRM01wlNAyMZsMWFUWjQUThu4s/edit#gid=44209485)
identifies its reference version as Omega Strikers 4.3. Comparing both numeric
ID columns with the 45 source IDs gives **44 matches**, including all 15 with
local WEM matches. Source **1010671212** has no match in that tab. The guide
labels **477004663** as *Ice Cream Odyssey (Juno's Theme)*. This is community
metadata. No listening test confirmed the label, and the game build of the
extraction has not been established from that spreadsheet.

A future desktop audio browser should let users identify recordings, maintain
local ID catalogs and share metadata separately from game audio. Keep each
catalog scoped by game, build, language and ID kind. Preserve the source of
each label and surface conflicting mappings when importing. Keep community
data out of the generic parser and check redistribution rights before sharing
third-party catalogs. The inspector has no database, importer or network dependency.

## Phase 3 offline baseline

The read-only [media inspector](media-inspection.md) finds 2,223 numeric WEM
files in the extraction. All have the supported Wwise Vorbis format layout.
Codec, channels, sample rate, frame count and loop bounds agree with
vgmstream-cli r2168-73-gcd98dc33 in metadata-only mode for all 2,223 files.
One four-channel file outside the music routes has a forward sample loop
from frame 81,552 to exclusive end 1,819,200. None of the 15 matched music
files has a reported sample loop.

Of 45 Play routes, 15 have unique local files matching the ID, codec,
in-memory byte size and clip source duration. All 15 are stereo. Fourteen
use 48,000 Hz and one uses 44,100 Hz. The maximum absolute duration
difference is below 0.000001 ms. The other 30 routes have no eligible file
in this extraction. No unrelated WEM has the same byte size as any of those
sources. This leaves their storage and runtime availability unresolved.

For the local control, use the unmodified bank and WEMs, retain their SHA-256
hashes and record route IDs, clip timing, candidate cues and file metadata.
For each matched file, independently run vgmstream-cli twice with
`-i -p -w` to ignore loops and stream one pass with a WAVE header. Count
the emitted PCM payload bytes and divide by frame alignment, discarding
the stream. Verify channels and sample rate as well as frame count. Both
passes agreed with Reprise on each source, totaling 68,975,391 frames per
pass across the 15 files. The mixed sample rates require per-file duration
conversion. No decoded audio was retained. The per-source JSON baseline
is local test output and stays out of Git.

This control measures file decoding. It does not exercise Wwise scheduling,
the game, audio output latency or interactive transitions. Source 477004663
is a useful first runtime test because its file, segment and cue span differ.

## Phase 4 Round One

The reported gameplay sequence starts the Intro during the transition from
character selection, continues into Map Theme, then repeats only Map Theme.
The extracted bank contains the following matching records. The game state
and audible transition have not been independently observed.

Event 712897226 and Play action 862354897 lead through switch 391551614,
key 435424341, to playlist **461482661**. Its children array lists the theme
first. Its playlist records explicitly sequence the intro first.

| Role | Item ID | Source ID | Segment ID | Record offset | Stored loop |
| --- | ---: | ---: | ---: | ---: | ---: |
| Continuous group | 302844681 | — | — | 8001 | 1 |
| Intro | 1048285168 | 128186285 | 746645113 | 8031 | 1 |
| Map Theme | 608444530 | 423360369 | 249751223 | 8061 | 0 |

The rule at 7933 uses ExitMarker synchronization, entry type 0 and zero
fade durations and offsets. Both clips have zero play and trim offsets.
Their first markers are at zero and final markers match segment duration.
The Intro WEM confirms 644,800 frames at 48 kHz, or 13,433.333333 ms.
The theme clip and segment each store 198,400 ms. The original theme WEM
has no numeric filename match in this extraction.

The [paired simulation](replacement-simulation.md#repeating-the-full-song-across-two-segments)
proposes playing each leaf once and repeating the group. For the three
supplied stereo files at 44.1 kHz the original boundary maps to input frame
592,410. FFprobe frame counts agree with the metadata readers on these files.

| Test input | Frames | Proposed theme duration (ms) | Potential gap in unchanged theme slot (ms) |
| --- | ---: | ---: | ---: |
| MP3 | 8,560,512 | 180,682.585 | 17,717.415 |
| 32-bit float WAV | 8,560,512 | 180,682.585 | 17,717.415 |
| Ogg Vorbis | 8,588,288 | 181,312.426 | 17,087.574 |

Equal frame counts do not prove that two files have identical sound.
These values assume no resampling or encoder drift. The simulation itself
changes no files. Confirm the original theme asset
and record the intro-to-theme and first repeat boundaries in an unmodified
session before a separate test with generated copies. Verify that the game
does not switch away, issue another Seek or restart the event at either
boundary. Check for clicks, silence, repeated opening audio and timing drift
over multiple cycles.

The [planned per-song setting](game-specific-settings.md#per-song-loop-behavior)
keeps the original theme-only loop available for songs with a distinct intro.

## Phase 5 Round One copies

The [experimental writer](bank-writer.md) used the 44.1 kHz WAV as a
timing reference. The split at frame 592,410 leaves 7,968,102 frames
for the theme. Its clip source duration (7429), segment duration (7559)
and final marker position (7588) all change from 198,400 ms to
180,682.5850340136 ms. The intro timing stays unchanged. Neither target
track has clip automation.

| Copy | Group / intro / theme loops | Fields changed | Bytes changed | SHA-256 prefix |
| --- | --- | ---: | ---: | --- |
| Repeat theme only | 1 / 1 / 0 | 3 | 21 | `d065b43b3e61` |
| Repeat full song | 0 / 1 / 1 | 5 | 23 | `698b1d8a428b` |

The second copy also changes the group loop at 8017 from 1 to 0 and the
theme loop at 8077 from 0 to 1. The intro loop at 8047 stays 1. Both
20,681-byte copies match the dry-run hashes and retain 45 resolved routes.
An independent wwiser XML comparison checked 7,411 fields with offsets
per bank. Only the listed values changed. These offsets describe this
specific extraction. Reprise derives the positions from each input bank.

The original theme WEM is still missing from the numeric lookup. These
copies leave all media and the BKHD hash unchanged. Whether the game accepts
the bank, follows the proposed loop and plays through the split seamlessly
remains unknown.

## Phase 6 Round One conversion

The [converter](audio-conversion.md) used the original intro's stereo
48 kHz format for both parts. The theme format remains an assumption
because the original numeric WEM is missing. FFmpeg 9.1 decoded each
replacement once per export. WwiseConsole 2024.1.5.8803 encoded both
sections with the Windows Vorbis Quality High preset.

| Input | Loop tested | Intro frames | Theme frames | Theme duration (ms) |
| --- | --- | ---: | ---: | ---: |
| WAV | Theme only and full song | 644,800 | 8,672,765 | 180,682.604167 |
| MP3 | Full song | 644,800 | 8,672,765 | 180,682.604167 |
| Ogg Vorbis | Full song | 644,800 | 8,702,997 | 181,312.437500 |

The WAV converts to 9,317,565 frames, about 0.019 ms longer than the
Phase 5 estimate. The new timing fields reflect the measured frame count.
The WAV intro and theme WEMs occupy 204,152 and 3,186,857 bytes respectively.
The reference dump identifies the source sizes at 7620 and 7384 as
`uInMemoryMediaSize`. The 15 matched originals all agree with the full
file length. Phase 6 sets these two fields to the generated lengths.

Each export retained 45 routes and both generated media matched the
reparsed bank. An independent wwiser comparison checked 7,411 fields per
copy. Only the two sizes, three theme timing values and optional two loop
counts changed. The two WAV exports contain byte-identical WEMs, with
bank differences only at 8017 and 8077. vgmstream-cli decoded all eight
WEMs to stereo 48 kHz PCM16 using `-i -p -W 1`. Counting the emitted
payload bytes confirmed the frame counts above. This check is separate
from Reprise's built-in metadata verification.

The original intro data starts at offset 152 and the generated WAV-based
intro data starts at 118. Decoding both layouts offline leaves engine
compatibility unresolved. The original BKHD hash field is still present.
Phase 6 itself did not package or install any assets.

## Phase 7 archive evidence

The local Steam installation reports build 27208241. Its UFS manifest
contains `OmegaStrikers/Content/WwiseAudio/Event/mus.bnk` and numeric
`Media/<id>.wem` paths under that same audio directory for all 45
resolved source IDs. UnrealPak's base archive listing shows a `../../../`
mount. The archive SHA-1 entries for the bank and intro match the extracted
files. The existing S4 music mod uses Pak v3 with a mount ending in
`WwiseAudio/Media/`. Its 25 entries include the Round One theme.

**The missing original theme is present in the base Pak.** Its uncompressed
13,059,599-byte entry matches the bank's media size. Reading the header
and checking the payload against the archive checksum confirms the original
Vorbis format, stereo at 48 kHz with 9,523,200 frames (198,400 ms).
This supports the format chosen in Phase 6. The separate extraction still
lacks the numeric theme WEM.

The [package writer](mod-packaging.md) produced two 3,412,169-byte Pak v3
archives from the WAV conversion. UnrealPak from UE 5.1 reported both
healthy with all three files checked. The listed paths match the base
manifest after mount resolution. Extracted bytes matched each Phase 6 file
by SHA-256. Rebuilding produced identical archives. Only the loop fields
differ between the payload banks. The two WEMs are identical across variants.

These checks establish archive integrity and the intended paths. They do
not establish mount priority, acceptance of the changed bank, game-issued
Seek behavior or audible loop quality.

## Phase 7 practice match

The tester reported that the replacement intro played in an Omega Strikers
practice match. They let the theme play through its first pass and heard
the opening return. This matches **Intro → Map Theme → Intro** and supports
the full-song playlist proposal for Round One.

This listening test establishes the audible return point for one repeat.
It does not measure frame accuracy, drift over multiple repeats or the
effect of each individual bank edit. The next comparison is the theme-only
package in the same practice setup. Its first repeat should skip the intro
while keeping both encoded WEMs identical.

## Single-file intro experiment

The supported bank has 26 one-child playlists with a single repeating
leaf. All 26 pass the experimental desktop eligibility check, including
the 14 with supported clip automation. The outer switch and inner playlist rules both enable
pre-entry. The playlist has a wildcard exit-marker rule with no fades.
The game also has one direct segment outside these playlists.

The experimental export cuts the replacement at B, clears original clip
placement and trims, and sets segment duration and exit to the encoded
duration. For an opening that plays once, it sets the entry marker to A
in milliseconds and disables the playlist's PlayPreEntry flag. The parser
records that byte immediately before MatchCueName and the transition
segment flag. The enclosing switch stays unchanged. Repeating the full
song uses a zero entry marker and keeps pre-entry enabled.

Offline verification on Asher (892944663) used a synthetic signal at
48 kHz, A at 1 second and B at 3 seconds. Both packages contained the
same WEM bytes and a 20,681-byte bank. Reconciliation recovered return
frames 48,000 and 0 respectively. This establishes the encoded timing,
not game playback. The hypothesis is that the incoming switch permits
the opening and subsequent playlist transitions skip it. Test for a
missing first second, an overlapping opening and an incorrect return.

## Clip automation in the 14 additional single-song playlists

All curves target clip index zero. Ten tracks have one two-point type 3
fade-in. X, Era and Luna add a three-point type 4 fade-out. Virtual
Victory uses a four-point type 0 volume envelope. Era's final type 4
point at approximately 109.2414 seconds matches its trimmed clip length,
not the source duration of 127.3707 seconds. The observed points and
[wwiser's envelope interpretation](https://github.com/bnnm/wwiser/blob/master/wwiser/generator/txtp/hnode_envelope.py)
support seconds on the time axis and unity at 1 for fades or 0 for volume.

For these shapes Reprise preserves the record count and interpolation
codes, distributes points evenly across the replacement duration, and
sets every value to unity. User fades are applied separately in PCM.
Other shapes remain unsupported for export.

Offline tests used one three-second replacement with a 1-second entry,
200 ms fade-in and 300 ms fade-out. All 14 conversions passed bank and
Pak verification. Reconciliation produced one bank and 14 WEMs. The
original bank hash stayed unchanged. For Virtual Victory (828749025),
the extracted WEM was 84 bytes shorter than the bank's size field with
exactly matching duration and codec. Only the full single-file conversion
allows this isolated size discrepancy and verifies the new byte count.

## Interpretation and next test

The first and last markers are plausible entry and exit cues. [Audiokinetic's description of pre-entry and post-exit regions](https://www.audiokinetic.com/download/documents/WwiseProjectAdventure_en.pdf#page=157) explains why transition settings matter. The bytes alone cannot establish which regions play. Additional variables include the event's relative seek value of approximately 0.95 at 20649 and a playback-speed curve on the switch driven by real-time parameter **238447171**. The actual switch key, parameter values, transition choices and game-issued commands during playback are unknown.

For a controlled playback study, establish an unmodified baseline for one known switch selection, recording start, seek, loop and transition times across repeat runs. Compare the observed boundaries with the clip end, segment end and marker positions. Only in a separately authorized modification phase, vary source length alone in isolated copies and repeat with the same game state. Preserve all original files.
