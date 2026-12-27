# Game-specific settings

The desktop editor accepts a separate JSON profile per game. The game name
must match the name in **Game settings**. Titles are active on scan.
Omit the profile for a generic library. Unlabeled tracks show their numeric
source ID. Keep executable paths and personal folders in local settings.

The Windows release ZIP includes `Config/Omega Strikers/OmegaStrikers.Community.json`.
Ordinary desktop builds and raw publishes include `Config/Omega Strikers/OmegaStrikers.json`.
Development builds find `Config` beside `Reprise.slnx`. Standalone copies
use `Config` beside the executable. Saving or opening a game creates its
subfolder. Reopen **Add game** or **Game settings** to scan `Config` and
its immediate subfolders for JSON presets. Move older presets from
`Profiles` to `Config` for discovery. Profile **Browse** starts in
`Config`. Selecting a profile fills the game name and profile
path. The filename distinguishes multiple catalogs for one game. Generic
clears the profile. Browse still supports catalogs outside the application.
Put custom profiles under separate filenames to avoid update conflicts.
The smaller development profile covers the tested Round One pair. Community catalogs
and personal paths stay outside the repository.

Here is a minimal example for the verified Omega Strikers music bank.

```json
{
  "schemaVersion": 1,
  "game": "Omega Strikers",
  "titles": {
    "128186285": "Round One! (Intro)",
    "423360369": "Round One! (Map Theme)"
  },
  "bankSha256": "E9B18FC6D15173AFEF6859190C460BCF95C6C75C1A6E4E7097C6C20CEE101A01",
  "pairs": [
    { "name": "Round One!", "introId": 128186285, "themeId": 423360369 }
  ]
}
```

Use decimal, nonzero media IDs. A titles-only profile can omit the bank
hash and pairs. For pairs, supply the SHA-256 of the original bank and
use distinct IDs. Profiles are limited to 4 MiB. A changed bank disables
its presets. The title mapping can remain useful across builds, so check
the source of a community catalog before relying on its labels.

## Per-song loop behavior

**Set editor** appears on both tracks when the profile, bank hash, routes
and ordered intro/theme playlist match. The dropdown beside **After the
{song name}** selects the repeat behavior. The first supported set is
[Round One in Omega Strikers](omega-strikers.md#phase-4-round-one).
The repeat label uses the configured set name, falling back to the track title.

| Choice | Playback order | When to use it |
| --- | --- | --- |
| Repeat map theme only (original) | Intro → Map Theme → Map Theme → … | The opening is distinct and the theme loops cleanly on its own. |
| Repeat full song | Intro → Map Theme → Intro → Map Theme → … | The opening belongs at the start of every pass. |

Default to the original behavior. Both choices play the opening on the
first pass. The choice controls where the music returns after the theme
ends. It does not request another character-selection or loading event.

The selection belongs to the song during the current session and applies
to conversion and package export. A continuous custom region on a
supported replacement pair overrides preset timing until you select
**Game loop** again.
Saving edits to a project and revalidating them on reopen are planned.
