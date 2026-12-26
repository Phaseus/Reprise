# Planned game-specific settings

The future desktop editor will show game-specific settings only when a
valid, non-generic configuration file is available for the selected game.
A generic profile, missing configuration or incompatible game build leaves
the section hidden. Keep game and song identifiers in the profile, separate
from the shared SoundBank reader.

## Per-song loop behavior

For a song with a supported intro and theme pair, offer a **Loop behavior**
dropdown in the song editor. Show it only when the game configuration
identifies that pair and the inspected playlist matches. The first target
is [Round One in Omega Strikers](omega-strikers.md#phase-4-round-one).

| Choice | Playback order | When to use it |
| --- | --- | --- |
| Repeat map theme only (original) | Intro → Map Theme → Map Theme → … | The opening is distinct and the theme loops cleanly on its own. |
| Repeat full song | Intro → Map Theme → Intro → Map Theme → … | The opening belongs at the start of every pass. |

Default to the original behavior. Both choices play the opening on the
first pass. The choice controls where the music returns after the theme
ends. It does not request another character-selection or loading event.

Keep the selection with that song in the project. Switching songs must not
carry the choice across. Show the resulting playback order in the preview
and use the same selection for export. If a saved selection no longer
matches the active profile or playlist, explain the mismatch before export.

The desktop control, profile loader and project persistence are planned.
