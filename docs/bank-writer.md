# Phase 5 experimental SoundBank writer

For conversion with matching replacement media, use the separate
[Phase 6 conversion command](audio-conversion.md).

`patch` produces a timing experiment for one little-endian v145 bank.
Use it offline with extracted copies and a separate output directory.
**The resulting bank is incomplete for game use.** Reprise reads the supplied
audio's metadata. It leaves audio bytes, media sizes and the BKHD hash field
unchanged. Runtime hash enforcement and the effect of timing changes remain
unverified. Keep all testing outside the installation.

## Try both loop settings

Run these PowerShell commands from the repository root. Supply an existing
output folder and your own bank, media search root and song paths. Always
start from the original extracted bank for each variant.

```powershell
$pair = @('patch', 'path/to/mus.bnk', '423360369', 'path/to/song.wav',
          '--intro', '128186285', '--media-root', 'path/to/extracted')
dotnet run --project src/Reprise.Cli -- @pair --dry-run
dotnet run --project src/Reprise.Cli -- @pair --loop-full --dry-run --json
dotnet run --project src/Reprise.Cli -- @pair --output "path/to/TestOutput/theme-only.bnk"
dotnet run --project src/Reprise.Cli -- @pair --loop-full --output "path/to/TestOutput/full-song.bnk"
```

The main ID identifies the theme. With `--intro`, the input represents the
whole song. Both options use the same split, rounded to the nearest input
frame at the end of the stored intro. No audio files are split on disk.
These orders describe the intended playlist behavior.

| Option | First pass and repeat | Stored group / intro / theme loops |
| --- | --- | --- |
| Default | Intro → Theme → Theme → … | 1 / 1 / 0 |
| `--loop-full` | Intro → Theme → Intro → Theme → … | 0 / 1 / 1 |

For a single source omit both `--intro` and `--loop-full`. The entire input
duration then applies to that source. Playlist repeats stay unchanged.

```powershell
dotnet run --project src/Reprise.Cli -- patch "path/to/mus.bnk" 423360369 "path/to/theme-only.wav" --dry-run
```

Choose exactly one of `--dry-run` and `--output`. The former computes the
expected byte changes and SHA-256 without creating a file. The latter
requires a new `.bnk` path outside directory links and folders named
`Original`, `Extracted` or `ReplacementAudio`. Neither input can be the
destination. To undo an experiment, set aside the generated copy.

Use `--json` for a one-element array with paths, IDs, split frame, warnings,
field edits, changed byte count and SHA-256 digests. A refused operation
returns exit code 1 and an error message. With JSON it also reports
`hasErrors` and `error`. Invalid command syntax returns 2, cancellation
returns 130 and successful completion returns 0. Review warnings even on
success. Reports may contain personal paths.

## Eligibility and verification

- Supply one supported [replacement audio file](replacement-simulation.md)
  and one bank. Specify `--media-root` to search outside the bank folder.
  Missing original WEMs produce a warning and allow a bank-only experiment.
  Ambiguous, invalid, inconsistent or unsupported target media block it.
- The writer requires a complete HIRC inventory, one resolved Play route
  per target, an isolated segment with a single track, source and clip,
  two ordered marker candidates and a valid timing proposal. It rejects
  shared references, embedded targets, prefetch, unknown codec plug-ins
  and unknown clip automation. [Supported pairs](replacement-simulation.md#paired-clip-normalization)
  can reset clip offsets, trims, entry and exit cues and fades. The single-file conversion
  path can flatten [verified clip envelopes](omega-strikers.md#clip-automation-in-the-14-additional-single-song-playlists)
  with fixed-width float32 edits. Reference checks are local to this bank.
- Pairs additionally require the [validated two-item sequence](replacement-simulation.md#repeating-the-full-song-across-two-segments)
  with the original loop counts and transition rule. Use the original as
  input again to switch modes.
- For ordinary full-span clips the [timing model](replacement-simulation.md) adds the source duration
  difference to the segment duration and final marker position. All three
  values are little-endian 64-bit floating-point milliseconds. The clip
  duration starts 36 bytes into its record. The parser records the segment
  duration offset directly. Marker position starts after its four-byte ID.
  Playlist loops are signed 16-bit integers at record offset 16. File
  offsets in reports are absolute and derived from the parsed records.
- Only changed fields inside their owning HIRC objects are eligible.
  The writer checks for overlaps and verifies the original field bytes.
  It stages a new temporary file next to the destination, compares every
  byte against the expected data and reparses the staged bank. Validation
  checks the bank identity, size, chunks, HIRC inventory, diagnostics,
  route count and every edited value. A no-op copy is byte-identical.
  Publication uses a move without replacement. Failure or cancellation
  before publication triggers temporary file cleanup.

See [the Round One experiment](omega-strikers.md#phase-5-round-one-copies)
for independent verification. Seek, transitions, actual cue semantics and
game-controlled playback still need controlled tests.
