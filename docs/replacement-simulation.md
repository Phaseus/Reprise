# Replacement timing simulation

The Phase 4 commands `audio` and `simulate` are read-only. They inspect
audio metadata and model possible timing changes. The paired simulation
shows a full-song loop proposal. The separate [Phase 5 writer](bank-writer.md)
preserves the original playlist by default. Use `patch --dry-run` with the
same inputs to see its exact edits, adding `--loop-full` for that proposal.

## Commands

```powershell
dotnet run --project src/Reprise.Cli -- audio "path/to/replacements" --json
dotnet run --project src/Reprise.Cli -- simulate "path/to/extracted" 477004663 "path/to/song.wav"
dotnet run --project src/Reprise.Cli -- simulate "path/to/extracted" 423360369 "path/to/song.ogg" --intro 128186285 --json
```

The first path for `simulate` selects a bank or a recursive bank search.
The number is a decimal **source ID**. The audio path accepts one file or
a directory. Directory discovery includes nested MP3, OGG and WAV files
and skips reparse points. A folder compares each file as a separate
alternative for the requested ID. No file pairing is inferred from names.
Use `--media-root` to override the original WEM search location. See
[media discovery](media-inspection.md) for lookup and status rules.

JSON is an array. A simulation result identifies the bank, source, replacement,
main part, optional intro and playlist sequence, warnings and errors. Input
or route errors return exit code 1. Check `proposalBlocked` as well as
`hasErrors`. A valid comparison can lack a timing proposal. An original
WEM marked Missing permits a bank-only estimate. Reprise flags that condition
and withholds changes for conflicting, ambiguous or unsupported originals.
Multiple resolved routes for the requested source in a bank require manual
review. Results from separate banks remain independent.

## Metadata and limits

The readers use .NET file streams with read access only. No decoder is bundled.
All sample counts are frames per channel. The conversion is
`durationMs = frames × 1000.0 / sampleRateHz`. The text report rounds for
display. JSON retains the numeric values. File extensions select the reader
and contents must pass its structural checks.

| Input | How the reader measures it | Limits |
| --- | --- | --- |
| WAV | Checks the RIFF extent, padded chunk boundaries, block alignment, byte rate and optional fact count. Counts complete data frames. | Little-endian PCM 8/16/24/32-bit and IEEE float 32/64-bit, including matching extensible subtypes. One data chunk, up to 4,096 chunks. |
| MP3 | Walks Layer III frame lengths, including variable bitrate and frame padding. Skips a leading ID3v2 tag and trailing ID3v1 tag. Excludes Xing/Info and checks its declared frame count when present. | MPEG-1, 2 and 2.5 with indexed bitrates and fixed rate/channel count. Recognized LAME, Lavc or Lavf delay and end padding are subtracted when available. Otherwise the count includes possible encoder padding. Other tag schemes and free-format streams can fail. |
| OGG | Checks Ogg capture, version, page sequence, continuation, CRC, Vorbis header identifiers and end page. Uses the final granule as a zero-origin frame count. | One complete Vorbis stream. Multiplexed or chained streams, Opus and other codecs are unsupported. Edited streams with nonzero origins can have different decoded lengths. |

These checks do not decode audio, validate every packet or detect musical
boundaries. Sample-rate and channel differences are reported. Conversion
latency, codec padding after re-encoding and musical alignment remain unknown.

Layout references include [WAVEFORMATEX](https://learn.microsoft.com/en-us/windows/win32/api/mmreg/ns-mmreg-waveformatex),
[WAVEFORMATEXTENSIBLE](https://learn.microsoft.com/en-us/windows/win32/api/mmreg/ns-mmreg-waveformatextensible),
[Ogg framing](https://www.rfc-editor.org/rfc/rfc3533), the
[Vorbis I specification](https://xiph.org/vorbis/doc/Vorbis_I_spec.html),
[MPEG frame headers](https://www.datavoyage.com/mpgscript/mpeghdr.htm),
[ID3v2.4](https://mutagen-specs.readthedocs.io/en/latest/id3/id3v2.4.0-structure.html)
and [FFmpeg's MP3 demuxer](https://ffmpeg.org/doxygen/trunk/mp3dec_8c_source.html).
FFprobe is an independent development check and is never invoked by Reprise.

## Fixed-window model

The starting assumption is that the game uses the original clip window,
retains its signed trims and plays the source once at normal speed. Let
`delta` be the replacement part duration minus the bank's clip source
duration. The estimates below describe that assumption only.

```text
potential cutoff  = max(0, delta)
potential silence = min(max(0, -delta), old clip end - old clip start)

new clip source duration = replacement part duration
new clip end             = old clip end + delta
new segment duration     = old segment duration + delta
new entry candidate      = old entry candidate
new exit candidate       = old exit candidate + delta
```

The proposal keeps the clip start, cue lead-in and post-exit tail intact.
An invalid window, nonpositive remaining span, missing/extra markers, shared
sources, conflicting parents, multiple tracks or clips, event clips and repeat
trims prevent an ordinary proposal. Reprise leaves the original fields visible.
It does not simulate beat synchronization, Seek, automation, fades, switch
changes, playback-speed curves or game commands. A duration comparison cannot
establish an audible gap or cutoff.

## Repeating the full song across two segments

`--intro` treats each input as a **complete song**. The intro gets the first
part and the main source gets the remainder. Round the stored intro segment
duration to the nearest replacement frame, with half frames rounded up.
Use adjacent half-open intervals [0, split) and [split, sampleCount).
Each input frame belongs to exactly one part. Both must be nonempty.

The current preview requires the same event, Play action, switch key and
parent playlist. It checks a continuous sequence with exactly two ordered
leaves, fixed loop values, no shuffle and a single wildcard exit-marker rule
with zero fade times and offsets. Ordinary clips use untrimmed full-span segments
and boundary cues. See [paired clip normalization](#paired-clip-normalization) for exceptions.
The exit cue can precede the segment end by less than one 48 kHz reference
frame (1000/48000 ms). The supported Omega Strikers bank has gaps of
about 0.008 ms for Nao's theme and 0.013 ms for Kai's intro. Both the
exit cue and segment duration move by the same delta to preserve the gap.
An exit past the segment end remains unsupported.
Item order comes from the playlist records. The child ID list alone does
not express playback order. Both timing proposals must be available before
a paired change can be proposed.

| Playlist item | Observed loop field | Proposed loop field |
| --- | ---: | ---: |
| Continuous group | 1 | 0 |
| Intro | 1 | 1 |
| Main theme | 0 | 1 |

The [wwiser editor notes](https://github.com/bnnm/wwiser/blob/master/doc/EDITOR.md)
interpret 0 as indefinite repetition and 1 as a single pass. Group sequencing
is also described in [Wwise Project Adventure](https://www.audiokinetic.com/download/documents/WwiseProjectAdventure_en.pdf#page=163).
The hypothesis is that moving repetition to the parent makes the next pass
begin at frame zero. This would replay the opening audio inside the music
playlist. No game event or loading screen is explicitly restarted.

See the [Round One case study](omega-strikers.md#phase-4-round-one) and
the [manual practice-match result](omega-strikers.md#phase-7-practice-match).

## Paired clip normalization

The v145 export path recognizes the following layouts by fields, independent
of song IDs. The original playlist, route, sharing and media checks still apply.

- An unautomated end cut with zero start and entry must end at the segment
  boundary within 0.001 ms. The exit cue must equal the segment duration.
- A terminal type 4 fade (interpolations 9/7/9, values 1/1/0) permits up to
  one 48 kHz frame of end cut with start and entry at zero and exit at the end.
- A padded clip must have a positive play offset canceled by its signed
  begin trim, a positive end trim, a type 3 pre-entry rise (1/9) and a type 4
  terminal fade (9/0/9) containing the exit cue. Both automated layouts
  require the fade endpoint to equal the segment duration in float32 seconds
  and the clip end to agree within one 48 kHz frame.

In the local Omega Strikers bank, playlist 931857062 has a −0.020833 ms
intro trim and a theme with a 166.529 ms offset, −166.529 ms begin trim
and 4.479 ms end trim. Playlist 455966363 pairs an 11.042 ms intro cut
with a terminal theme fade. These measurements describe the original bank.

For affected clips Reprise resets play offset, trims and entry to zero,
sets segment duration and exit to the new part's frame count × 1000 / sample
rate in milliseconds, and flattens recognized fades to unity across that part.
The original recording's overlap and fades are discarded. The replacement
uses the user's audio fades. Both media stay linked for package verification
independently of the repeat mode. In-game transitions remain unverified.
