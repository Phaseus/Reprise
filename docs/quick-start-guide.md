# Reprise quick start for Windows

## 1. Extract the game audio with FModel

> **Omega Strikers players:** Before using FModel, get the UE mappings file
> (`.usmap`) for your game version from `#resources` in the
> [Omega Strikers Modding Discord](https://discord.gg/3MWZDfvExh).

1. Open [FModel](https://github.com/4sval/FModel/releases) and select the game's
   `Content/Paks` folder. For Omega Strikers, look under `OmegaStrikers/Content/Paks`.
2. Open **Settings → General**. If your game needs mappings, enable **Local Mapping File**
   and select the `.usmap`. Set **Output Directory** to a separate, empty folder
   outside the game installation. Save your settings.
3. Click **Load**. In **Folders**, look for `.wem` files (audio) and `.bnk`
   files (SoundBanks that control playback). For Omega Strikers, select
   `OmegaStrikers/Content/WwiseAudio`.
4. Right-click the audio folder and export **Raw Data**. If FModel opens an
   **Export Session**, run the export. Keep the original filenames and subfolders.
5. Check the exported folder in File Explorer. For Omega Strikers, you should
   see numbered `.wem` files in `Media` and `mus.bnk` in `Event` under the same
   `WwiseAudio` folder. Keep this copy unchanged.

## 2. Add your game to Reprise

1. Extract the [Windows release](https://github.com/Phaseus/Reprise/releases)
   into a writable folder and run `Reprise.exe`.
2. Click **Add game**. Choose **Omega Strikers** or another matching profile.
   If none exists, choose **Generic** and enter the game name.
3. For **Extracted game audio**, select the folder containing both the audio
   and banks. For Omega Strikers, choose the exported `WwiseAudio` folder.
4. Click **Find installed tools**. Use the install buttons for any missing tools.
   **vgmstream** plays original Vorbis WEMs, **FFmpeg** converts replacements,
   and **wav2wem** encodes them for export. Leave the encoder on **Automatic**.
5. Choose **Save and scan**.

## 3. Replace a track and preview the loop

1. In **Sound Library**, search by title, category, or WEM ID. Play **Original** to
   confirm the track. If the song has an intro and a main section, open
   **Set editor** first so you can replace both with one full song.
2. Drag a WAV, MP3 or Ogg Vorbis file into the editor or click **Import audio**.
   Play **Replacement** to check it.
3. For repeating music, choose **Continuous**. Drag **A** to where the repeat
   starts and **B** to where it ends. The section before A plays once and then never again unless you change .
   Choose **Audition loop** to hear the jump from B back to A.
4. Press **Ctrl+S** to save your project.

## 4. Export and test

Choose **Export mod**, check the songs and loop settings, enter a new name
and click **Confirm export**. The completion window shows the output path.

- **`.pak`** is the playable mod. Close the game, follow its community's
  installation instructions, then launch the game and listen through a loop.
  Keep the original game archives intact. For Omega Strikers, this is just a matter of placing the .pak file in ~\OmegaStrikers\OmegaStrikers\Content\Paks
- **`.reprise`** is your editable project. Keep it private because it includes
  the full source audio.

**Export disabled?** Check the reason beside the track. Reprise can preview
loose WEMs, but export requires a supported bank and track. A custom profile
adds labels without enabling new export formats.

For a guided walkthrough, open **Help → Interactive tutorial**.
