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
| HIRC | Object inventory and opt-in event, action and music hierarchy decoding | Both for envelopes, music bank for hierarchy |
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
not establish missing media. Bank and music inspection alone opens no
external media. The optional [media scan](media-inspection.md) resolves
eligible candidates separately.

The next `u32` counts 44-byte clips. Each has a sub-track index, source ID
and event ID (three `u32` fields), then play position, begin trim, end trim
and source duration (four `double` values in milliseconds). Negative play
positions are valid. Times retain binary64 precision. A nonempty list has a
following `u32` sub-track count. The default inventory stops there.
See `CAkMusicTrack__SetInitialValues` and `CAkBankMgr__LoadSource`.
Source duration is distinct from segment length, cue time, loop behavior and
observed playback duration.

## Music hierarchy and timing

`inspect --music` or `SoundBankInspector.InspectFile(path, includeMusic: true)`
enables a second level of v145 decoding. The ordinary inventory remains
available even if an optional layout is unsupported. Only complete, supported
objects enter the music graph. Malformed objects produce errors. Unsupported
variants produce warnings. Both stop at the object's declared boundary.

### References and containers

- Events use a variable-length action count (high-order seven-bit groups first)
  followed by action IDs. Play (`0x0403`) and targeted Seek (`0x1E02`,
  `0x1E03`) have an opcode, target ID, flags, property bundles and action
  parameters. Seek reports its raw value, relative flag, range and snap setting.
  The inspector does not apply it to a route. Other opcodes, bus targets and
  Seek exception lists are outside this subset.
- A normal track has clip automation records after its clips. Each automation
  references a clip index and contains a type and a counted array of 12-byte
  points. Each point records its byte offset, finite float32 time in seconds,
  finite float32 value and uint32 interpolation code. Unknown types remain
  available for inspection. The reader then obtains the direct
  parent, track type and signed look-ahead. Parameter nodes support empty FX,
  metadata and state lists, simple positioning (0 or 3 followed by 8), zero
  auxiliary flags, ordinary and ranged properties, and counted control curves.
  Node curves retain control and parameter IDs, scaling and points. No runtime
  values are applied. Track curves are consumed to locate the remaining fields.
- Segments, playlists and switches carry a child count and IDs, grid period
  and offset, tempo, meter and flags. Meter values are local stored fields.
  Inheritance is unresolved. Stingers are unsupported.
- Transition rules preserve source and destination ID lists, signed fade
  durations and offsets in milliseconds, curve IDs, synchronization, cue filters,
  jump and entry fields, and pre-entry/post-exit flags. The observed wildcard
  value is retained as unsigned 4294967295. Sync 0 is Immediate and 7 is
  ExitMarker. Dedicated transition segments are unsupported.
- Playlist entries are 30-byte preorder records. The parser checks outstanding
  child slots without recursion and retains group and leaf IDs, loop fields,
  weights and shuffle settings. It enumerates possible segment leaves once
  per route without expanding loops or simulating random choices.
- A supported switch has one decision level. The tree size must match one
  12-byte root and its contiguous 12-byte choices. Each choice contains a key,
  target, weight and probability. The root child index must be one. Other tree
  depths are skipped.

The resolver indexes events, actions and audio nodes separately and checks
forward references after scanning HIRC. It follows declared switch choices and
playlist items only when they refer to listed children. It reports parent
disagreements and excludes ambiguous IDs. Each route ends at a track-local
source matching the clip ID. Event-only clips, unsupported nodes, missing
targets and external banks cannot supply inferred media. Shared objects can
occur along multiple paths. The active traversal path detects cycles.

### Timing evidence

After the meter and empty stinger list, segment duration is a double in
milliseconds followed by the marker count and records of ID, double position
in milliseconds and a NUL-terminated name (strict UTF-8). The supported subset
requires finite, ordered positions from zero through the segment duration.
With at least two markers, the first and last are **candidate** entry and exit.
Their difference gives `cueSpanMs`. Otherwise the cue fields are null.

For each route, calculate the nominal clip window on the segment timeline
using unrounded milliseconds.

```text
clipStartMs = playAtMs + beginTrimMs
clipEndMs   = playAtMs + sourceDurationMs + endTrimMs
```

The signed trim convention follows [wwiser's clip timing model](https://github.com/bnnm/wwiser/blob/master/wwiser/generator/txtp/hnode_misc.py).
Non-finite or reversed calculated windows are reported as null with a warning.
The [Omega Strikers comparison](omega-strikers.md) tests these calculations
against stored segment lengths. No wall-clock duration is predicted from
seek, transitions, loop counts, playback speed or game state.

Layout references include the v145 branches of `CAkEvent`, `CAkAction`,
`CAkMusicNode`, `CAkMusicSegment`, `CAkMusicTransAware`,
`CAkMusicSwitchCntr` and `CAkMusicRanSeqCntr` in the linked bank parser,
and the [variable integer reader](https://github.com/bnnm/wwiser/blob/master/wwiser/parser/wmodel.py).

## Validation boundaries and research

Counts must fit the containing region at the minimum record size before
iteration. Objects cannot read into the next object. Each bank is limited to
4,096 chunks and 250,000 combined index entries, objects, sources, clips and
names, including counted music records and curve points in music mode.
At most 256 diagnostics plus a limit error are retained. These are
inspector resource limits, independent of the file format. Errors indicate
incomplete or unreliable results. A malformed track can be skipped at its
known object boundary. A corrupt chunk length stops the outer scan because
there is no trusted next offset.

Marker names have limits of 4,096 bytes per name and 1 MiB per bank. Music
traversal stops a branch at depth 32 or a cycle with a warning. A limit of
250,000 traversal visits or 10,000 output routes bounds repeated expansion
of shared objects. Reaching the expansion limit with work remaining produces
an error. Inspection validates only decoded fields. Separate controlled
playback observations are needed to establish which values govern audible
boundaries.
