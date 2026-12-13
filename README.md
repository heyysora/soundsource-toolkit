# SoundSource

**A sound modding toolkit for Marvel Rivals and other FMOD and Wwise games.** Find any sound
in the game, hear it, replace it with your own audio, and get a finished mod back, ready to
install. No Wwise, no FModel exports, no repak.

It has fast searching and navigation, clear playback feedback, safe saves, a staged-file
workflow you can audit, crash logging, a self-contained Windows build that needs no .NET
install, and **a game library that finds the FMOD and Wwise games installed on your PC**
and opens the ones it can mod (see [Other games](#other-games) for exactly which, and how
far). Changes by version are in [IMPROVEMENTS.md](IMPROVEMENTS.md).

SoundSource is not affiliated with Rogue Amoeba's macOS app of the same name, or with the
games it works with.

![Browsing a hero's voice bank, with the details panel](docs/screenshots/browse.png)

### Highlights

- **Search that narrows**: several words, quoted phrases and `-exclusions` in the filter
  box, plus categories in either language; a finder over the hero/skin/.bnk tree.
- **Know what you are hearing**: a now-playing label says *Game original*, *Mod's audio* or
  *Your replacement*; replaced rows name their file on hover; Space plays, Esc stops.
- **Staging you can check**: play a staged file before building, jump to the sound it
  replaces, open its folder, unstage with Delete; the build catches files that went
  missing since staging.
- **Feedback and safety**: a busy bar during long work, a status line that remembers its
  last 60 messages, atomic settings/project saves with a `.bak`, and an error log instead
  of a crash.
- **Keyboard shortcuts** for the common actions (F1 lists them).
- **Other games** (1.3.0, 1.4.0): a game library that scans Steam, Epic, GOG, Xbox, EA,
  Ubisoft, Battle.net and Riot installs for FMOD and Wwise games. Dispatch, Minecraft
  (Bedrock), Cyberpunk 2077 and Civilization VI can be modded: browse, preview, extract,
  replace, build, install and restore. Games it finds but cannot mod are listed with the
  reason.

![Staged replacements with the rows they replace](docs/screenshots/staging.png)

## Download

Get the latest Windows build from the
[Releases page](https://github.com/heyysora/soundsource-toolkit/releases/latest):

| Download | What it is |
| --- | --- |
| `SoundSource-vX.Y.Z-win-x64.exe` | the application, one self-contained file: no .NET install needed |
| `SoundSource-vX.Y.Z-win-x64.zip` | the same exe with its licence, notices and a README-FIRST |

Put the exe in any folder and run it. It is not code-signed, so Windows SmartScreen may warn
the first time: **More info › Run anyway**. The audio decoder needs the
[Microsoft Visual C++ Redistributable (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe),
which almost every Windows machine already has.

The app writes its settings, unpacked audio decoder and error logs to
`%AppData%\SoundSource`, and the first time you use voice lines it downloads the Oodle library
they need and keeps it next to the program. Linux users can build from source
([docs/BUILDING.md](docs/BUILDING.md)).

## First run

1. Open the **Setup** tab.
2. **Paks folder**: found for you when the game is installed through Steam, including
   Steam libraries on other drives, Proton installs and a Steam Deck's SD card. Otherwise
   point it at `…\MarvelRivals\MarvelGame\Marvel\Content\Paks`.
3. **AES key**: the game's 64-character hex key (starting `0x`), the same one FModel asks
   for. It is posted in the Marvel Rivals modding community; the app does not include it.
4. **usmap**: **More › Fetch latest mappings** downloads the newest one for you.
5. **Language**: which voice lines and subtitles to show.
6. **Load game.**

After the first successful load, the game loads by itself every time you open the app.
Settings are kept in `%AppData%\SoundSource` on Windows and `~/.config/SoundSource` on Linux.

## Other games

Marvel Rivals is the game this toolkit was built for, and it keeps the full workspace. The
game name at the top left (**Marvel Rivals ▾**) opens the **game library**; switching back
returns to Rivals exactly as you left it.

The library lists every installed game that uses FMOD or Wwise. It reads the install records
of Steam, Epic Games, GOG Galaxy, the Xbox app, EA app, Ubisoft Connect, Battle.net and the
Riot Client, plus `Games` folders on each drive and any folder you add with **Add a
folder…**. Each game's files are checked for FMOD and Wwise by their contents (bank headers,
runtime libraries, engine plugins, and as a last resort the executable), never by name alone.
Games with other audio middleware are left out. The result is saved to
`%AppData%\SoundSource\library.json`; **Rescan** after installing something.

For each game it shows where it is installed, FMOD or Wwise, its support status, what you can
do with it, what is missing, what the scan found, and the last validation. **Validate** runs
the whole workflow against the installed game (list, preview, extract, replace, rebuild,
install, restore) on a temporary copy, so the game itself is not changed. **Open** goes
straight to its sounds.

![The game library](docs/screenshots/game-library.png)

Other games get one shared, simpler workspace: banks on the left, sounds in the middle,
details and the staged list on the right. Play, compare with the original, replace (button,
or drop files on a row, or drop files named `{id}-anything.wav` or after the sound),
extract to WAV, then **Build mod** (writes the modified files to a folder you choose) or
**Build & install** (copies them into the game, after backing up each original once to
`%AppData%\SoundSource\backups`). **Restore originals** puts the backups back. Staging is
remembered per game.

| Game | Audio | Support | What was checked |
| --- | --- | --- | --- |
| Marvel Rivals | Wwise in Unreal paks | **Full**: every feature | as before |
| Dispatch | FMOD Studio `.bank` | **Supported** | validation passes on the installed game; rebuilt banks decode bit-exact, and the game's own FMOD runtime loads them and reads back the replacement. Not yet played through in the game. |
| Minecraft (Bedrock, Windows) | one FSB5 per sound | **Supported** | validation passes on the installed game (4,857 sounds); the game's own `fmod.dll` loads a rebuilt `.fsb` and reads back the replacement sample for sample. Install overwrites the shipped `.fsb` files after backing them up. Not yet played through in the game. |
| Cyberpunk 2077 | Wwise in REDengine `.archive` | **Experimental** | validation passes on the installed game (11,417 sounds, 4,821 of the 11,008 streamed ones named by bank). Builds one mod archive, `archive\pc\mod\SoundSource_audio.archive`, that the game loads instead of the shipped sound; nothing shipped is changed. The archive format was checked field by field against the game's own. Voice lines (`.opuspak`) are not supported. Not tested in the game. |
| Civilization VI | Wwise `.bnk`/`.wem`, loose | **Experimental** | validation passes on the installed game; rebuilt banks decode as the replacement (Vorbis, PCM and IMA ADPCM). Not tested in the game. |
| Other FMOD game | FMOD Studio `.bank`/`.fsb` on disk | **Experimental** | the shared FMOD workflow; run **Validate** for that game |
| Other Wwise game | loose `.bnk`/`.wem` | **Experimental** | the shared Wwise workflow; run **Validate** for that game |

"Supported" means the toolkit's whole workflow passed against the installed game, and the
game's own audio runtime reads what it builds. "Full" additionally means it has been used in
the game itself; only Marvel Rivals is there.

![Dispatch's banks in the shared workspace](docs/screenshots/game-dispatch.png)

Limits, plainly:

- **FMOD banks are rebuilt as 16-bit PCM.** FMOD's Vorbis cannot be encoded here, so a
  rebuilt bank plays the same but is several times larger. Sounds you did not replace are
  decoded and stored as PCM too.
- **FMOD banks are rebuilt as 16-bit PCM**, and so are Minecraft's sounds (FADPCM) and
  Cyberpunk's replacements, so they are larger than the originals.
- **Detected but not supported**, each listed in the library with the reason: encrypted FMOD
  banks (they need the game's key), FMOD Ex (`.fsb` v4/`.fev`), Wwise `.pck` packages, and
  audio inside Unreal `.pak`/IoStore or Unity archives for games other than Marvel Rivals.
- Muting, volume, event editing, mod merging, patch tracking, test builds and voice lines
  stay **Marvel Rivals only**: they depend on its bank layout and pak format.
- Adding a game means one profile in `SoundSource.Logic/Games/GameRegistry.cs`, plus an adapter
  only when its audio is packed in a way the shared FMOD and Wwise workflows do not read (see
  `CyberpunkWorkspace.cs` for one).

## Using it

The app has one tab per job. **Voice lines…**, **Columns** and **Settings…** sit on the
right of every tab, next to the project button (it shows your project's name, or
**Untitled ▾** until you save).

### Browse

Pick a character, skin and bank on the left (or one of the map, menu, music and announcer
banks), and every sound in it is listed with its event name, media id, subtitle and
category. Ctrl+click several banks to see them together.

- **Play** and **Autoplay** to listen down the list. Turn on **Ingame** to hear a sound
  with the volume, pitch, delay and looping the game adds to it.
- The **Details** panel shows what the game does to the selected sound, its alternatives
  and how often each plays, and where its audio lives. This explains why a replacement can
  come out quieter, late or looping when your file is not.
- **English categories** translates the category column, which the game only has in
  Chinese.
- Rows are tinted: green for sounds you replaced, red for muted, purple for sounds a mod
  changed.
- Type your own notes on a sound in the **Notes** column. The filter box searches them
  too.
- Drag a column header's edge to resize it; the app remembers the widths.
- The **filter box** (Ctrl+F) searches event, subtitle, media id, .bnk, category (Chinese or
  English), notes and test number. Several words narrow the list (`ult groot`), a phrase in
  quotes is matched as written (`"i am groot"`), and a minus drops rows (`ult -rocket`). Esc
  or the ✕ clears it.
- The **finder above the tree** (Ctrl+Shift+F) jumps to a hero, skin or .bnk by name, skin id
  or character id: Enter (or F3) selects the next match and opens the tree down to it,
  Shift+Enter the previous one.
- **Space** plays the selected sound, **Shift+Space** the game's original, and **Esc** stops
  playback or autoplay. F1 lists every shortcut.
- Right-click › **Extract wem(s)…** or **Extract as WAV…** writes the selected sounds out of
  the game as `{media id}-{event}` files; drop one back in and it stages onto the same sound.
- Right-click a sound › **Add a sound to this event…** to play a file of yours once every
  time that sound's event plays, alongside what it already plays. Nothing of the game's is
  replaced, and your file comes out of the same bus at the same level as the event's own
  sound. If the sound you picked is one the game has muted, or what you hear sits in a random
  container, the app copies a sound you can actually hear. It plays beside the game's sound, never
  instead of it, even where the game lets a character play only one sound at a time. If the game
  stops that sound (an ult ending, say), you choose whether yours stops there too, with the same fade. Added sounds are listed under **Added sounds** in the tree.
  Drop a file on one to change it, or right-click › **Remove added sound**.

### Test

To find out which sound plays when, build a test mod, play the game, and listen.

- **Numbered test .bnk…** makes every sound in a bank say its number, with a legend that
  maps numbers back to sounds. Each sound's number also shows in the **Test #** column.
- **Test the selection…** and **Test only the selection…** number just the sounds you
  picked; the second silences the rest of the bank, which helps when several sounds play
  at once.
- **Silent .bnk…** silences the selected sounds, so you can find one by its absence.
- Right-click a sound and choose **Mute** to silence it in every build, test or real. Muting
  a line is a mod in its own right.

Test builds come out as a `.pak`; use **Build › Install to ~mods** to try one. Delete the
test pak from `~mods` when you are done, or it keeps playing numbers alongside your real
mod.

### Build

- **Stage your audio:** name each file `{MediaID}-{any note}.wav` (any audio format works)
  and drop it anywhere on the window. The media id is the number in the **Media ID**
  column; right-click › **Copy media id(s)** copies it. You can also select sounds and
  drop one file on them, or use **Staging › Set replacement…**.
- The **Staged files** pane lists everything staged. Right-click a file (or press Space,
  or double-click it) to hear your file as the build will use it, Enter to select the sound
  it replaces in the list, **Show in folder** to find it on disk, and Delete to unstage it.
- **Build mod** writes a finished `.pak`. If a staged file has been moved or deleted since
  it was staged, the build says which before it starts and offers to unstage those and
  build the rest. If you added new voice lines, it writes the
  `.utoc/.ucas/.pak` set they need.
- **Install to ~mods** copies the last build into the game's `~mods` folder.
- **Volume** sets the level of single sounds or all of them; the **Vol** column shows each
  level, with a `*` on ones you set by hand. **Build at these volumes…** makes one `.pak`
  per level (for example `0.6, 0.8, 1.0`) so players can choose.
- **Output** can split a build into one `.pak` per character, or name and sort the paks
  with a SoundKit `0-PAK-NAME-LIST.txt`.

### Mods

- **Open mod** loads a `.pak`, `.bnk`, `.utoc` or unpacked mod folder, or drop one or several
  onto the window. Its sounds are marked as modified or new, and builds go on top of it.
  When two open mods change the same `.bnk`, the one opened last wins, as in game.
  **Show only changed** hides the rest.
- **Mod tools:**
  - **Update mod…** moves a mod made for an older patch onto the current one, following
    each sound rather than its id.
  - **Merge mods…** combines two mods into one `.pak`. The one you pick first wins any
    sound both changed, and the clashes are listed.
  - **Extract modded wems…** writes out the sounds a mod changed, next to the game's
    originals, named so they drop straight back in.
  - **Organize wems…** sorts a folder of wems into one folder per mod, by character, skin
    and bank or with a SoundKit `0-WEM-FOLDER-NAME-LIST.txt`.
  - **Recompress…** shrinks uncompressed audio in a `.bnk`, a `.pak` or loose wems,
    usually around 8× smaller.

### Voice lines

**Voice lines…** adds brand-new lines to a character's voice set: kill lines for a
specific hero, ult lines, buffs, health packs and the rest of the game's triggers. Write
the subtitle and choose who hears it, then press **Stage it in the main window** and drop
an audio file on the line.

### Projects

The project button saves your work to an `.sndsrc` file and opens it again later: staged
files, notes, mutes, volume levels, test numbers, new voice lines, added sounds, the mods
you had open (with the `.bnk` files you took from each), and the skin and bank you had open.
After a game patch, staged files and notes follow their sound to its new id.

A built mod also records its new voice lines and added sounds inside each `.bnk` it
changes. Building again on top of it replaces them instead of adding them twice, and
**Update mod…** puts added sounds back onto the patched bank.

### Keyboard shortcuts

| Keys | What it does |
| --- | --- |
| Space / Shift+Space | play the selected sound / the game's original |
| Esc | stop playback and autoplay; in a search box, clear it |
| Ctrl+F | filter the list |
| Ctrl+Shift+F, then Enter / F3 | find a hero, skin or .bnk in the tree; next match (Shift: previous) |
| Ctrl+P | autoplay from the selection |
| Ctrl+M | mute or unmute the selection |
| Ctrl+Shift+C | copy the selected media id(s) |
| Ctrl+S | save the project |
| Delete, Space, Enter (staged pane) | unstage, play the staged file, select its sound |
| F1 | list the shortcuts |

The status line keeps its recent messages: hover it to read them, right-click to copy them.

## Audio formats

wav, mp3, ogg, flac, m4a, aac, wma, opus, aiff, mp4, mp2, ac3 and wem all import. Anything
that is not already a wem is converted to the game's Vorbis format. Converted files are
remembered, so the same file is never converted twice.

## Troubleshooting

- **No sound when previewing:** open **Settings › Diagnostics**. It says what is wrong and
  has a Copy button for asking for help.
- **Windows:** the audio decoder needs the
  [Microsoft Visual C++ Redistributable (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe),
  and stops working if antivirus removes one of its files.
- **Linux:** sound plays through PortAudio, PipeWire, PulseAudio or ALSA, whichever the
  machine has. The app needs a desktop (X11, or Wayland through XWayland). If it will not
  open on a minimal install, add `libx11-6`, `libice6`, `libsm6` and `libfontconfig1`.
- **A replacement plays quieter, late or on a loop:** the game applies its own volume,
  pitch, delay and looping on top of the audio. The Details panel shows what, and the
  Ingame preview lets you hear it.
- **The game was not found:** set **Paks folder** on the Setup tab by hand.
- **Something went wrong and the action did not finish:** the details are in
  `%AppData%\SoundSource\logs` (`~/.config/SoundSource/logs` on Linux), one file per day.
  The window stays open, so your project is not lost; save it.
- **A project will not open:** every save keeps the one before it as `name.sndsrc.bak`; rename
  it to `.sndsrc` to open it. A settings file that cannot be read is copied aside as
  `settings.json.corrupt-…` rather than overwritten.

## Command line

The main tools also run without the window, for scripts and batch work: building, test
banks, volume builds, merging, updating, recompressing, organizing and converting. Run
`SoundSource.exe --help` on Windows or `./soundsource --help` on Linux for the full list.
The ones you are most likely to want:

```
--build <skinId> <wemDir> <outDir>          build a mod from a folder of named wems
--merge <modA> <modB> <outDir>              combine two mods; A wins clashes
--updatemod <mod> <outDir>                  bring an old mod onto the current patch
--addlayer <bank> <event> <audio> <outDir>  add a sound beside what an event plays
--recompress <bnk|wem|pak|folder> <outDir>  shrink uncompressed audio
--organizewems <inDir> <outDir> [list.txt]  sort wems into one folder per mod
--import <file> <outWem>                    convert any audio to a wem
--usmap                                     download the newest mappings
--doctor                                    check what this machine provides

--games                                     the supported games, and which are installed
--inspect <folder>                          what audio a folder holds, and what can be done with it
--folderlist <game> <folder> [bank]         list another game's sounds and their keys
--folderbuild <game> <folder> <outDir> <key=audio>...   build another game's replaced banks
```

The commands that make a mod write a finished `.pak`, the same as the app.

With no window to set things up in, put the game folder and key in
`~/.config/SoundSource/settings.json` (`%AppData%\SoundSource\settings.json` on Windows):

```json
{ "PaksDir": "/path/to/MarvelRivals/MarvelGame/Marvel/Content/Paks", "AesKey": "0x…" }
```

If the app has been set up on the same machine, the command line already uses its
settings.

## Building from source

See [docs/BUILDING.md](docs/BUILDING.md).

## Licence

SoundSource is MIT licensed; see `LICENSE`. The components it bundles keep their own
licences, listed in `THIRD-PARTY-NOTICES.md`. Their notices are built into the program and
`--licences` prints them.

The Windows executable also contains UAssetToolRivals, which is GPL-3.0 licensed (see
`THIRD-PARTY-NOTICES.md`); its source is in the `vendor/UAssetToolRivals` submodule of this
repository, and the complete source of the executable is this repository.

Marvel Rivals and its audio belong to NetEase and Marvel. SoundSource ships none of it; it
reads the copy of the game you already have.
