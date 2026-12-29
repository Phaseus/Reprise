# Replacement conversion

`convert` creates a new folder containing a copy of one v145 SoundBank and
one or two loose Vorbis WEMs named by source ID. This is an **offline test
set**. Keep it outside the installation. The [packaging command](mod-packaging.md)
uses this folder as input. The [Round One practice test](omega-strikers.md#phase-7-practice-match)
confirmed the full-song return point by ear. Exact timing and BKHD hash
handling remain unverified.

## Run a conversion

Use the .NET 10 SDK and trusted local executables. On Windows x64, the tested
tools are FFmpeg 9.1 with either wav2wem or WwiseConsole 2024.1.5.8803
with its Windows factory conversion presets. Supply exactly one of
`--wav2wem` and `--wwise-console`. The CLI does not download tools. The
[desktop editor](desktop.md) offers a confirmed download. Supply the exact
executable paths. Reprise never opens an existing authoring project.

On Linux x64 the CLI uses the native writer automatically. Supply only
`--ffmpeg` with the path to a build that includes libvorbis. For example,
from the repository root in a Linux shell, run

```sh
dotnet run --project src/Reprise.Cli -- convert path/to/mus.bnk 423360369 path/to/song.wav \
  --intro 128186285 --media-root path/to/extracted --ffmpeg /path/to/ffmpeg --output path/to/new-folder
```

From the repository root in PowerShell, set the paths to your own files.
Create the parent test folder first. Leave the individual export names free.

```powershell
$tools = @('--ffmpeg', 'path/to/ffmpeg.exe', '--wav2wem', 'path/to/wav2wem.exe')
$pair = @('convert', 'path/to/mus.bnk', '423360369', 'path/to/song.wav',
          '--intro', '128186285', '--media-root', 'path/to/extracted')
dotnet run --project src/Reprise.Cli -- @pair @tools --output "path/to/TestOutput/theme-only"
dotnet run --project src/Reprise.Cli -- @pair @tools --output "path/to/TestOutput/full-song" --loop-full --json
dotnet run --project src/Reprise.Cli -- inspect "path/to/TestOutput/full-song/mus.bnk" --media
```

- Supply the whole song for a pair. Both CLI settings split at the original
  intro duration. Default playback order is Intro → Theme → Theme. With
  `--loop-full` the requested order is Intro → Theme → Intro → Theme.
  Playlist counts control the intended repeat. The WEM audio is the same.
- For one source, omit `--intro` and `--loop-full` and supply only its audio.
- Set `--media-root` to the extracted original media tree. Without it,
  discovery starts in the bank's directory. Keep previous exports outside
  this tree to avoid ambiguous IDs.
- `--json` returns a one-element array with input and decoded PCM metadata,
  the format choice, frame ranges, file sizes, SHA-256 digests and a nested
  bank edit report. Keep reports containing paths private. The normal CLI
  exit codes apply. Check warnings even on success.
- `patch --dry-run` remains a timing estimate based on the input. Actual
  resampling and encoded file sizes are only known during conversion.

## Conversion and validation

1. Apply the [bank writer checks](bank-writer.md#eligibility-and-verification)
   and require Vorbis track sources. Reject sample loops in matched media.
   Use the matched original's channel count and sample rate for the entire
   song. Two different matched formats block conversion. A single match
   supplies both parts. With no match, use the replacement's format and
   report the assumption. Missing WEMs still require a resolved bank route.
2. Decode MP3, Ogg Vorbis or WAV once with FFmpeg into interleaved signed
   PCM16. Only mono and stereo between 8 and 192 kHz are accepted. The
   planned PCM size is limited to 2 GiB. Allow disk space for both the PCM
   and the split WAVs, the temporary project and encoded output.
3. Count complete frames from bytes divided by twice the channel count.
   Compare with the input frame count times the rate ratio, rounded to
   nearest frame. Resampling permits one frame of rounding difference.
   Without resampling the count must match exactly. The measured count
   drives the bank edit and split. No silence is appended or trimmed.
4. Write and inspect PCM16 WAV ranges [0, split) and [split, end) in one
   forward pass. The split rounds the intro duration in milliseconds times
   output Hz divided by 1000 to the nearest frame, ties up. Both parts
   must be nonempty. Single replacements use [0, end).
   For desktop custom loops, scale source frames A and B to the output rate
   with nearest-frame rounding, ties up. B at EOF uses the measured tail.
   Eligible single-file loops encode [0, B) and set the entry cue to A or zero.
   Paired sets encode [0, A) and [A, B), omitting the rest. For A = 0, split at half
   the exported frame count rounded down and repeat the whole playlist.
   Both media must still contain at least one frame.
   Optional linear PCM fades use absolute frame positions across all parts.
   Milliseconds round to the nearest output frame, ties up. A supported
   single-file loop can replace an original WEM whose only discrepancy
   is its stored size when there is one loose Vorbis file with the exact
   expected duration. Final size and timing checks remain mandatory.
5. With wav2wem, encode each staged part using `wav2wem input.wav -o output.wem`
   at the tool's default quality. With WwiseConsole, run `create-new-project` and `convert-external-source`
   with the Windows platform and **Vorbis Quality High** preset in a
   temporary directory. Linux uses the native writer described below.
   All three paths stage `Windows/<source-id>.wem` for the target game.
   Validate RIFF framing, supported Vorbis layout, rate, channels, exact
   frame count and absence of a sample loop. Reprise checks metadata.
   Independent decoding is a separate [development check](omega-strikers.md#phase-6-round-one-conversion).
6. Update clip, segment and final marker timing using the measured frames.
   For v145 stream type 0 with a nonzero in-memory size, the unsigned
   32-bit field nine bytes into the track source becomes the complete WEM
   file length in bytes. The preceding fields are the four-byte codec ID,
   one-byte stream type and four-byte media ID. Zero size fields and
   streaming sizes stay unchanged. The evidence is specific to the
   [inspected bank](omega-strikers.md#phase-6-round-one-conversion).
7. Verify the proposed bytes and reparse the bank. Reinspect the new bank
   against only the generated WEMs and require each target to match.
   Unrelated media are absent from this folder by design. Remove working
   files before moving the staged directory to its final name. Existing
   paths, protected source folders and directory links are refused.
   Failure or cancellation triggers staging cleanup. A process crash can
   leave a temporary directory ending in `.tmp`.

## Loop crossfades

The desktop editor stores the requested crossfade in whole milliseconds
on each custom loop. Missing or zero values disable it. Preview and
conversion round the duration once at their respective PCM rates, with
half frames rounded up. The overlap N is capped at `(B − R) / 2` frames,
where R is the actual return frame. Fewer than two overlap frames disable the effect.

The final N frames before the exclusive B blend into the N frames just
before R. A negative incoming frame index i maps to −i−1, reflecting the
opening when the available lead-in is shorter than the blend. Overlap
progress t runs from 0 to 1 inclusive. The incoming weight is
`t²(3 − 2t)` and the outgoing weight is its complement. Both channels use
the same weights. The mixer rounds to PCM16 before applying fades and
the volume adjustment. Conversion reads a bounded window of resampled
audio before writing the parts. The blend preserves the sample count,
playlist split and return point. Encoded WEMs contain the blended tail.

The assistant compares the sample step from B−1 to R with the step on
each side. The largest absolute difference across the channels, divided
by 32768, estimates the discontinuity. The preview labels values under
0.01 low, under 0.05 medium and the remainder high. These are heuristic
thresholds before encoding. The search uses raw PCM and slightly favors
smaller moves. It keeps the original return route and limits changes
in repeat length to 50% during **Improve loop**.

## Original volume matching

The optional desktop action measures the original and replacement PCM16
with FFmpeg's loudnorm filter. It reads the EBU R128 integrated input
loudness in LUFS and true peak in dBTP from the JSON report. Mono is
measured as dual mono. Processing uses the complete sources before
fades, loop trims or output resampling. The filter's audio output is
discarded. The app stages one decoded input at a time in a temporary
directory and removes it after analysis.

The requested gain in dB equals original LUFS minus replacement LUFS.
The applied gain is the smallest of that difference, 24 dB and
−1 dBTP minus the replacement true peak. The ceiling leaves headroom
and the boost cap limits amplification of near-silent audio. Silent or
unmeasurable sources and clips shorter than 400 ms cannot be matched.
Preview and export multiply by `10^(gainDb / 20)` together with the
linear fades, then round to PCM16 with saturation. The same scalar
applies across channels and the intro/theme split. Export uses the
decoded target format. Resampling, channel mixing and lossy encoding
can affect the final loudness and peak.

Each matched project entry stores its three input measurements alongside
the unprocessed source. Entries without those fields use unity gain.
Reopening a project restores the match without running the analysis again.
An imported Pak contains only the processed audio.

In a local Round One test, a 28-second synthetic stereo clip measured
−32.56 LUFS against the original pair's −8.74 LUFS. Reprise applied
+23.82 dB, split the clip at 6 seconds and trimmed it at 26 seconds.
The two native Vorbis WEMs decoded from the exported Pak measured
−8.65 LUFS together. This checks one export before in-game mixing.

## Native Linux WEM export

Reprise runs FFmpeg with `-c:a libvorbis -q:a 9` on each staged PCM16 WAV.
The C# writer adapts the packet conversion in
[kamus1/wem-encoder](https://github.com/kamus1/wem-encoder/blob/0b1ad96eb55dd6aab27c922694a0f8f80d2c304f/wem.py).
It needs no separate encoder executable, Python, compiler or Wine.
See [third-party notices](../src/Reprise.Core/NativeVorbis-NOTICES.txt).

Only mono and stereo targets at 44.1 and 48 kHz with 256/2048-frame
blocks are accepted. The writer checks the complete Vorbis setup packet
by SHA-256 before using a precomputed stripped setup. To reproduce each
profile, encode neutral PCM at the specified quality and extract packet
index 2 with upstream `ogg_packets`. The two `.setup` test fixtures contain
only those headers. Upstream `strip_setup(packet, channels).stripped`
produces the corresponding embedded bytes. Both modes are required in
short, long order. An unknown setup stops export.

The stripped bytes match inspected Omega Strikers media. The following
fields come from matching original WEMs in the v145 test set. The channel
configuration is at fmt + 0x14 and the decoder allocations are at
fmt + 0x34 and + 0x38. They differ from the upstream defaults.

| Channels | Setup bytes | FNV-1 | Channel configuration | Decoder bytes (32 / 64 bit) |
| --- | ---: | ---: | --- | --- |
| Mono | 226 | 1539623572 | `0x4101` | 21480 / 21976 |
| Stereo | 228 | 2786080167 | `0x3102` | 19776 / 20272 |

The first audio packet primes the decoder. Subsequent packets contribute
one quarter of the sum of adjacent block sizes in frames. A seek entry
records the accumulated frames once they reach 16,384 and the byte delta
to that packet's start, initially relative to the setup length prefix.
The final Ogg granule determines the sample count and trailing trim.
This reproduced the seek entries and trim of the inspected intro, single
track and mono reference. The writer emits only `fmt ` and `data` chunks.
It does not copy original authoring metadata.

Ubuntu 22.04 under WSL with the portable FFmpeg 9.1 and vgmstream r2168
passed the following offline checks using a 30.123-second synthetic tone.

| Input and target | Decoded frames per channel |
| --- | ---: |
| WAV, Round One intro and theme at 48 kHz stereo | 644,800 and 801,104 |
| WAV, source 477004663 with a full-track loop at 48 kHz stereo | 1,445,904 |
| MP3, Neon Lobby at 44.1 kHz stereo | 1,328,425 |
| Mono Ogg Vorbis, no matched media at 48 kHz | 1,445,904 |

The desktop export verified a combined two-song Pak and companion project.
For source 477004663 the native WEM matched upstream `ogg_to_wem` byte
for byte outside the channel configuration and allocation fields.
In-game loading, playback, seeking and loop transitions remain unverified.
These checks do not establish support for other games or Wwise versions.

## Phase 9 encoder checks

The local Windows [wav2wem](https://github.com/pas2k/wav2wem) build
(SHA-256 `5A10738A73D5451EDE6A526A7AA0BFE7F42B41FAFFE78C9B62EC9F223F91D736`)
encoded a 30.123-second stereo test tone against the Omega Strikers v145
bank. Independent vgmstream decoding produced these PCM frame counts.

| Target | Rate | Frames per channel |
| --- | ---: | ---: |
| Round One intro | 48,000 Hz | 644,800 |
| Round One theme | 48,000 Hz | 801,104 |
| Neon Lobby | 44,100 Hz | 1,328,425 |

Both Paks passed offline verification. WwiseConsole 2024.1.5.8803 produced
the same Round One frame counts with different encoded sizes. Batch export
also verified a two-song Pak and companion project with a custom pair loop.
Game playback, seeking and loop transitions with wav2wem remain unverified.
The earlier practice test used WwiseConsole.

## Tooling and distribution

Building, inspecting and running synthetic tests do not need external audio tools.
Conversion launches external processes through explicit argument lists
with no shell. Versions, available presets and output layout may differ on
other installations. Review [FFmpeg's licensing guidance](https://ffmpeg.org/legal.html)
for the specific build and the applicable Audiokinetic terms before any
redistribution decision. This implementation grants no redistribution
rights and adds no binary dependencies to the repository. The upstream
wav2wem project identifies its license as GPLv2. Review its license,
embedded tools, notices and corresponding source requirements before
redistributing a build. The release script excludes local tools.
