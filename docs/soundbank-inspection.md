# SoundBank inspection

## Supported subset and evidence

Reprise decodes selected fields of **little-endian v145** standalone SoundBanks.
The evidence for the layout comes from the version branches in the
[wwiser bank parser](https://github.com/bnnm/wwiser/blob/master/wwiser/parser/wparser.py)
and [type definitions](https://github.com/bnnm/wwiser/blob/master/wwiser/parser/wdefs.py),
checked against synthetic fixtures and the [two available banks](omega-strikers.md).
wwiser is an independent implementation. Its interpretation can change with
new evidence. It is a development reference and is neither shipped nor invoked
by Reprise.

| Structure | Support in Reprise | Checked on extracted banks |
| --- | --- | --- |
| BKHD | Version, ID and minimum layout length | Both, including padding |
| DIDX / DATA | Media index and range bounds | Synthetic only |
| HIRC | Object envelopes, type labels and selected track fields | Both for envelopes, music bank for tracks |
| STID | Type 1 bank name table | Synthetic only |
| INIT, STMG, ENVS, PLAT | Identify and skip with a warning | Init bank |
| Other tags | Report raw tag, offset and size, then skip | Synthetic only |

The reader treats other versions as unsupported. For an unfamiliar bank,
the chunk scan and leading version word are tentative observations under
little-endian framing. No ID, object or media layout is selected for it.
A byte-swapped v145 version word is rejected. Add support for a new version
only after obtaining independent layout evidence and version-specific tests.

## Byte layout

All sizes and offsets below are bytes. File offsets are zero-based.
Unsigned little-endian integers are written as `u32` or `u8`. A `double`
is a little-endian IEEE 754 binary64 value.

- A chunk has a four-byte tag, a `u32` payload length and that many payload
  bytes. The chunk offset points at the tag. Nonprintable tags display as hex.
  Unknown payloads and DATA are skipped by seeking. The leading chunk must
  be BKHD. A duplicate of a decoded chunk makes that payload ambiguous.
- **BKHD** has a minimum 40-byte payload in v145. Version and bank ID are
  the first two `u32` values. The remaining fixed fields and any padding are
  skipped. The reference is wwiser's `ProcessBankHeader`.
- **DIDX** consists of 12-byte entries with media ID, offset and size, all
  `u32`. The absolute start is `DATA.payloadOffset + entry.offset`. The
  exclusive end must be at most the DATA payload end. Arithmetic uses 64-bit
  positions. A missing or ambiguous DATA, empty range or out-of-bounds range
  produces an error and a null file offset. The index does not prove that the
  bytes are a valid WEM. See `LoadMediaIndex`.
- **STID** type 1 has a `u32` type and `u32` count followed by bank ID
  (`u32`), byte length (`u8`) and name bytes for each entry. Reprise tries
  strict UTF-8 and warns on invalid text. Name encoding has yet to be checked
  on game data. These strings identify banks. They do not label individual
  media IDs. See `ProcessStringMappingChunk`.
- **HIRC** begins with a `u32` count. Each object has a type byte, a `u32`
  size including the four-byte object ID, and the indicated payload. The
  object offset points at the type. Types 10, 11, 12 and 13 identify music
  segments, tracks, switch containers and random/sequence playlists. Unknown
  types retain their numeric values. See `ProcessHircChunk` and
  `AkBank__AKBKHircType_128`.

### Music tracks

Following the object ID, v145 uses a flags byte and `u32` source count.
For each source the inspector reads plug-in ID (`u32`), stream type (`u8`),
source ID (`u32`), in-memory size (`u32`) and flags (`u8`). Only codec
records (low nibble 1) are followed further. Other plug-ins can have different
parameter blocks, so the inspector skips the rest of that object.

Stream types 0, 1 and 2 indicate data, prefetch streaming and streaming in
the reference definitions. A source ID alone cannot prove where a game
obtains its bytes. A clip referring to a nonzero source absent from its own
track generates a warning. Absence of a corresponding DIDX entry alone does
not establish missing media. No external files are opened to resolve IDs.

The next `u32` counts 44-byte clips. Each has a sub-track index, source ID
and event ID (three `u32` fields), then play position, begin trim, end trim
and source duration (four `double` values in milliseconds). Negative play
positions are valid. Times retain binary64 precision. A nonempty list has a
following `u32` sub-track count. The remaining object data is skipped.
See `CAkMusicTrack__SetInitialValues` and `CAkBankMgr__LoadSource`.
Source duration is distinct from segment length, cue time, loop behavior and
observed playback duration. The CLI currently leaves those unresolved.

## Validation boundaries and research

Counts must fit the containing region at the minimum record size before
iteration. Objects cannot read into the next object. Each bank is limited to
4,096 chunks and 250,000 combined index entries, objects, sources, clips and
names. At most 256 diagnostics plus a limit error are retained. These are
inspector resource limits, independent of the file format. Errors indicate
incomplete or unreliable results. A malformed track can be skipped at its
known object boundary. A corrupt chunk length stops the outer scan because
there is no trusted next offset.

The inspector validates only decoded fields. It leaves object bodies other
than the track prefix opaque. The next research step is to follow event
actions through switches and playlists to segment children, decode duration
and marker records, and test unresolved references, shared objects and
transitions. Separate controlled playback observations are needed to establish
which values govern audible boundaries.
