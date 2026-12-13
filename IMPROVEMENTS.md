# SoundSource: what changed

## 1.6.0: SoundSource

- The app is now **SoundSource**: `SoundSource.exe` (window) and `soundsource` (command line),
  in the repository github.com/heyysora/soundsource-toolkit.
- A fresh start: settings live in `%AppData%\SoundSource`, projects use the `.sndsrc`
  extension, and new voice lines and layers get new ids. Settings, projects and mods from
  earlier versions are not carried over.
- Cyberpunk 2077's mod archive is `archive\pc\mod\SoundSource_audio.archive`.

## 1.4.0: a game library, and three more games

Scope: FMOD and Wwise games only. Nothing is labelled supported that was not run against the
installed game.

- **Launcher scan** (`SoundSource.Logic/Games/LauncherScan.cs`): installed games from Steam
  (`appmanifest_*.acf` in every library), Epic (`.item` manifests), GOG Galaxy, Ubisoft
  Connect, EA app and Battle.net (registry), Riot Client (`*.product_settings.yaml`), the Xbox
  app (`X:\XboxGames\*\Content`), `Games`/`GOG Games`/`Epic Games` folders on every drive,
  and folders added by hand. Redistributables, DLCs and folders that no longer exist are
  dropped, so a launcher's record of an uninstalled game is not listed.
- **Middleware detection** (`MiddlewareProbe.cs`): FMOD and Wwise are recognised by content:
  `RIFF…FEV ` banks, `FSB5`/`FSB4` sound banks, `BKHD` Wwise banks, `AKPK` packages, the
  runtime libraries, the Unreal/Unity plugin folders, REDengine `RDAR` archives, and when
  nothing else answers, Wwise or FMOD symbols inside the executable. Other engines' `.pck` and
  `.bank` files are not mistaken for either. FMOD banks are sampled for encryption.
- **Library** (`GameLibrary.cs`, saved to `%AppData%\SoundSource\library.json`): each game's
  status (Full, Supported, Experimental, or detected but unsupported with the reason), what it
  can do, what is missing, what the scan found and the last validation. Rescanning keeps
  validation results.
- **Validation** (`GamesSelfTest.Validate`): for any openable game, against its install:
  every sound listed and named or numbered, preview, extract, rebuild one container with a
  replacement that decodes as that replacement while an untouched sound stays the same, then
  install twice and restore on a mirror of the affected files, checking the backup, that the
  first backup is kept, and that restore puts originals back and removes added files.
- **Cyberpunk 2077** (`Red4Archive.cs`, `CyberpunkWorkspace.cs`): reads REDengine 4
  `.archive` files (Oodle Kraken segments decompressed with the game's own
  `oo2ext_7_win64.dll`), finds the Wwise banks and the 11,008 streamed sounds of the audio
  archives, names sounds by the banks that use them, and writes one mod archive (raw
  segments, 4 KiB-aligned index, CRC-64/XZ and SHA-1 as the game's own archives carry) to
  `archive\pc\mod`. Replacements are PCM wems in the game's own layout; embedded bank media
  are rebuilt with the existing `BnkBuilder`.
- **Minecraft (Bedrock, Windows)**: a profile over the shared FMOD workflow. Its one-sound
  `.fsb` files are grouped by folder and named by file. Install overwrites them after backup.
- **The game library window** replaces the game picker (`GamePickerWindow.cs`): games on the
  left, details on the right, with Rescan, Add a folder…, Validate and Open.
- **Backups per install**: a shared FMOD/Wwise profile now keys its backups, builds and
  staging by game folder, so two games never share a backup. Restore also removes files an
  install added (Cyberpunk's mod archive) and clears its backups.
- **Vorbis replacements no longer lose their start.** Wwise Vorbis decoding (vgmstream, which
  matches the game on shipped files) begins half a long block into the stream; libvorbis's
  output has no such lead-in, so the first 512–1024 samples (12–23 ms) of every Vorbis
  replacement were dropped, Marvel Rivals included. The encoder now puts that much silence in
  front; the declared length is unchanged. Measured: an impulse now decodes at the same
  sample at 22.05, 32, 44.1 and 48 kHz, mono and stereo.
- **New verbs**: `--scan [--add folder]... [--validate]` and `--library`; `--gamecheck` takes
  `minecraft-bedrock` and `cyberpunk-2077`, and now fails when any validation step fails.
  `--gametest` gains checks for Vorbis timing, the REDengine archive writer, added-file
  install/restore, and the scanner; `--uitest` checks the library window.

## 1.3.0: other games, and a quieter look

The Marvel Rivals workspace is unchanged in what it does; it now sits behind a game switcher.
Other games use a small shared workspace over a simple profile-and-adapter design: no plugin
system.

- **Game profiles** (`SoundSource.Logic/Games/GameProfile.cs`, `GameRegistry.cs`): each game is a
  record naming its audio engine, support level, capabilities and where its audio lives, plus
  install detection (Steam libraries, Epic paths). Marvel Rivals, Dispatch, Civilization VI,
  and two generic folder profiles (any FMOD, any Wwise).
- **FMOD adapter** (`Fsb5.cs`, `FmodWorkspace.cs`): reads FMOD Studio `.bank` (RIFF `FEV `,
  FSB5 in the `SND ` chunk) and loose `.fsb`; names, rates, channels, lengths from FSB5
  headers. Rebuilds a bank's FSB5 as 16-bit PCM with the replaced sounds, re-aligns the `SND `
  chunk and patches the `SNDH` table that points at it. Untouched sounds are decoded and
  stored unchanged in content.
- **Wwise folder adapter** (`WwiseFolderWorkspace.cs`, `WwiseAdpcm.cs`): loose `.bnk` and
  `.wem`, names from `SoundbanksInfo.xml`/`.json`. Replacements are encoded in the codec the
  original used: Vorbis and PCM with the existing encoders, Wwise IMA ADPCM with a new
  encoder. Banks are rebuilt with the existing `BnkBuilder`.
- **Folder check** (`GameDetect.cs`): counts what a folder holds and says what cannot be
  worked with (encrypted FMOD banks, FMOD Ex, Wwise `.pck`, other games' Unreal paks).
- **Install with backups** (`AudioWorkspace.cs`): originals are copied once to
  `%AppData%\SoundSource\backups\<game>` before anything is overwritten; Restore puts them back.
- **UI**: `GamePickerWindow.cs` (list, support level, capabilities, detected install, folder
  check) and `GameWorkspaceView.cs` (banks, sounds, details, staged list; play, original,
  replace, drop to stage, extract, build, install, restore). Staging is saved per game under
  `%AppData%\SoundSource\workspaces`. The window reopens on the last game.
- **Restyle**: a narrower neutral palette with one accent, 4 px corners, hover states on tool
  buttons, smaller muted grid headers, and a steady Setup marker instead of the pulse.
- **New verbs**: `--games`, `--inspect`, `--folderlist`, `--folderbuild`, `--gametest`
  (synthetic, no game needed) and `--gamecheck <game>` (against an install: rebuilds one
  bank into a temp folder and decodes it back; the install is not touched).

What was verified, and what was not:

- `--gametest`: synthetic FSB5 and Wwise banks; replace, rebuild, decode back.
- `--gamecheck dispatch`: 11,726 sounds in 51 banks listed; a rebuilt bank decodes the
  replacement bit-exact and an untouched sound sample-identical. The same rebuilt bank was
  loaded by Dispatch's own `fmodstudio.dll` and `fmod.dll` (FMOD 2.02): the bank and its
  sample data load and the replaced sound reads back as the replacement.
- `--gamecheck civilization-vi`: 15,391 sounds in 74 banks listed; a replaced 6-channel IMA
  ADPCM sound decodes as the replacement (39 dB SNR).
- **Not done**: neither game has been played with a modded bank installed.

## Browsing

- **Smarter filter box** (`SoundSource.Logic/SoundFilter.cs`). One word behaves as before. Several
  words now narrow the list instead of matching nothing (`ult groot`), a quoted phrase is
  matched as written, a leading minus excludes (`ult -rocket`), and the Category column (the
  game's Chinese and the English translation) is searched too. Esc and a ✕ button clear it,
  Down/Enter moves into the list. On lists over 3,000 rows the filter waits for a 200 ms
  pause in typing instead of re-listing on every keystroke.
- **Tree finder** above the hero/skin/.bnk tree: type a name, skin id or character id and
  press Enter (or F3) to select the next match and open the tree down to it; Shift+Enter goes
  back.
- **Keyboard shortcuts** (`SoundSource.UI/MainWindow.Keys.cs`): Space plays the selected sound,
  Shift+Space the game's original, Esc stops playback/autoplay, Ctrl+F / Ctrl+Shift+F focus
  the filter / tree finder, Ctrl+P autoplay, Ctrl+M mute, Ctrl+Shift+C copy media ids,
  Ctrl+S save project, F1 lists them all. Every shortcut calls the same method as its button
  and steps aside while you type in a box or a Notes cell.
- **Status history**: the status line remembers its last 60 messages; hover to read them,
  right-click to copy one or all. Drag-over hints are not recorded.

## Playback feedback

- **Now playing** beside the status line: *▶ Game original* (blue), *▶ Mod's audio*
  (purple) or *▶ Your replacement* (green), with the event or file name. A staged file wins
  an ordinary Play, so this makes it impossible to compare the wrong two sounds. It clears
  when the sound ends or is stopped.
- **Replaced rows say with what**: hovering a green (replaced) row names the staged file.
- **Busy bar**: an animated bar beside the status line while any long work runs (reading a
  skin, staging a folder, building, measuring, translating).
- The window title reads *SoundSource*.

## Replacement workflow

- **Staged files pane** has a right-click menu: *Play staged file* (also Space or
  double-click) to hear your own file before building, *Select its sound in the list* (also
  Enter) with a reason when the row is filtered out or in an unopened bank, *Show in folder*,
  and *Remove* (also Delete).
- **Missing-file check before Build mod**: a staged wem is read from disk at build time; if
  any were moved or deleted since staging, the build now lists them before asking for an
  output folder and offers to unstage them and build the rest, instead of failing midway.

## Reliability

- **Atomic saves** (`SoundSource.Logic/SafeFile.cs`): `settings.json` and `.sndsrc` projects are
  written to a temporary file and moved into place, so a crash or full disk can no longer
  leave them empty or truncated. Each project save keeps the previous one as `.sndsrc.bak`, and
  an unreadable project's error message points at that backup.
- **Corrupt settings are preserved**: an unreadable `settings.json` is copied aside as
  `settings.json.corrupt-<date>` before defaults are used, instead of being silently
  overwritten (which lost the paks folder and AES key).
- **Crash log and global handlers** (`SoundSource.UI/CrashLog.cs`, `App.axaml.cs`): an exception
  nothing caught, on the UI thread or in a fire-and-forget task, is written to
  `%AppData%\SoundSource\logs\errors-<date>.log` and reported on the status line; the window
  stays open with your unsaved work. Failures inside long-running work are logged there too.
- **Headless UI test isolation**: `--uitest` reported 12 failures on any machine whose
  settings had left the Details sub-panel open. It now starts from the staged list without
  touching the saved preference, and passes.

## Packaging

- **Self-contained Windows x64 build**: one `SoundSource.exe` that carries the .NET 10 runtime,
  so users install nothing.
- **GitHub Actions** (`.github/workflows/release.yml`) builds every push, runs the headless
  self-tests against the published exe, and attaches the exe and a zip to a release when a
  `v*` tag is pushed.
- `THIRD-PARTY-NOTICES.md` now names UAssetToolRivals (GPL-3.0), which the executable
  includes; version bumped to 1.2.0.

## Tests

- New verbs `--soundfilter` and `--safefile`, each printing `ALL CHECKS PASSED`.
- `--uitest` gained checks for the filter syntax, the clear button, the tree finder
  (select, open, next, previous), the status history and the now-playing label.

Results on the build machine: `--uitest`, `--soundfilter`, `--safefile`, `--rowfilters`,
`--tags`, `--culture`, `--platform`, `--modset`, `--numbers`, `--variations`, `--mediapath`,
`--decode`, `--ingame`, `--applied`, `--updatetest` and `--layertest` all pass. `--music`
fails 4 checks identically in the untouched original source against the same game install,
so those failures come from the game data, not from these changes.

1.3.0 adds `--gametest` to the CI run, and `--uitest` checks for switching games, listing,
filtering, staging, drop-matching and switching back.

## Building note

`vendor/UAssetToolRivals` is a git submodule pinned at commit `da4d6ed`, the last one
compatible with this source; clone with `--recurse-submodules` (see `docs/BUILDING.md`).
