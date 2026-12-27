# Phase 3 media inspection

The CLI and Core inspect files read-only. They do not decode, convert, modify
or play audio. See the [Omega Strikers evidence](omega-strikers.md#phase-3-offline-baseline)
for an independent decoder comparison and its limits.

## From a bank to a WEM

`MediaInspector.InspectAsync` builds one recursive index per call, then runs
the [music resolver](soundbank-inspection.md#music-hierarchy-and-timing) on
each bank. The index skips reparse points. It accepts case-insensitive WEM
extensions and decimal unsigned 32-bit filename stems. For example, `57.wem`
and `0057.WEM` are candidates for the same ID. Names without a numeric ID
count towards discovery and can be inspected directly. No label, language,
file size or approximate duration substitutes for an ID.

The index is limited to 250,000 files. Use a narrower root if that limit is
exceeded or multiple language folders contain the same ID. Media discovery
does not search other directories implicitly. Each bank has its own embedded
media index. These choices avoid mixing separate games or builds.

The JSON `mediaAnalysis` object contains the root, file counts, matching
totals and two arrays.

- `lookups` contains one record per (source ID, stream type). It includes
  loose paths, eligible embedded offsets, invalid embedded entry count and
  the uniquely selected WEM report, if any. A selected file can still fail
  validation or disagree with the bank.
- `comparisons` links to `music.routes` by zero-based `routeIndex`. Multiple
  clip routes can use the same lookup. Counts refer to routes. Sources that
  the music resolver cannot connect to a Play route are outside these totals.
  The original music diagnostics remain in the bank report.

| Status | Interpretation |
| --- | --- |
| Matched | Unique candidate, compatible codec, duration within tolerance and matching byte size where applicable |
| Missing | No eligible candidate within this search scope |
| Ambiguous | Multiple eligible candidates, including a loose file and a full embedded entry with the same ID |
| Invalid | Invalid embedded range, inaccessible candidate, malformed WEM or unsupported WEM layout |
| Mismatch | Candidate disagrees on duration, known codec or applicable byte size |
| Unsupported | Unknown bank stream type or unsupported source plug-in comparison |

Stream type 0 admits loose files and bank-local DIDX/DATA ranges. Reprise
checks a nonzero in-memory byte size only for this type. For types 1 and 2
(prefetch and streaming), the search considers loose files only. A prefetch
prefix cannot establish the duration of a complete file. An invalid range
blocks selection. The known [codec plug-in IDs](https://github.com/bnnm/wwiser/blob/master/wwiser/parser/wdefs.py)
are `0x00040001` for Vorbis and `0x00010001` for PCM. An unrecognized ID,
a file match or a matching duration alone cannot establish runtime identity.

`durationDeltaMs = WEM durationMs − clip sourceDurationMs`. A positive value
means a longer file. The absolute tolerance is 0.001 ms, chosen for numerical
rounding. Comparisons use unrounded values. Segment duration, signed clip
trims, cue span, Seek and loop settings are separate timeline observations.
A null comparison field means unavailable or inapplicable. Even a Matched
result cannot establish how long the game will play a source.

## WEM reader

Use `WemInspector.InspectFile` or `WemInspector.InspectAsync` independently
of the bank parser. A WEM report includes path, optional numeric media ID,
absolute file offset, range size and either metadata or a diagnostic. For
embedded files, the outer file is the bank. All byte offsets are absolute
within that file. The WEM layout does not indicate a SoundBank version.

The reader requires little-endian RIFF/WAVE and an exact RIFF size within
the supplied range. It limits each container to 4,096 chunks and requires
one format chunk and one nonempty data chunk. Each chunk's declared payload
must fit before seeking. It skips unknown chunks by exact declared length,
including unpadded odd final data chunks. An odd final `data` chunk may
also have one zero pad byte inside the declared RIFF size, as observed in
wav2wem output. That byte does not count toward audio length. It does not attempt
generic RIFF alignment repair. Separate legacy `vorb` chunks, RIFX, RF64
and unsupported codecs produce errors. Audio payloads are skipped.

| Layout | Sample count and validation |
| --- | --- |
| Wwise Vorbis | Format tag 0xFFFF, 66-byte format payload, 48-byte extension, zero bit depth and block alignment. Read a positive signed 32-bit sample count at format payload +0x18. Seek table size at +0x28 must precede audio start at +0x2C inside data. Block exponents at +0x40 and +0x41 must be ordered in 6–13. |
| PCM16 | Format tag 1 with 16 bytes, or 18 bytes and an empty extension. Validate 16 bits, frame alignment of channels × 2, byte rate and complete data frames. Divide data bytes by frame alignment. Synthetic coverage only. |

These fields follow the [vgmstream Wwise reader](https://github.com/vgmstream/vgmstream/blob/master/src/meta/wwise.c),
[Vorbis I specification](https://xiph.org/vorbis/doc/Vorbis_I_spec.html) and
[WAVEFORMATEX frame layout](https://learn.microsoft.com/en-us/windows/win32/api/mmreg/ns-mmreg-waveformatex).
The format checks establish metadata compatibility. They do not validate
codebooks, packet integrity, or whether a decoder can play the full file.

Sample counts are frames per channel. `durationMs = sampleCount × 1000.0 / sampleRateHz`.
The optional `smpl` chunk supports zero or one forward loop. Validate its
36-byte header, 24-byte records and declared extra data. Convert the inclusive
last frame to an exclusive end using 64-bit arithmetic. The reported interval
is [startSample, endSampleExclusive). No loop is inferred from its absence.
The interval is independent of a music playlist loop or segment marker.
