**SoundSource** is a sound modding toolkit for Marvel Rivals and other FMOD and Wwise games.

### Download

- **`SoundSource-<version>-win-x64.exe`**: the whole app in one self-contained file. No .NET install needed. Put it anywhere and run it.
- **`SoundSource-<version>-win-x64.zip`**: the same exe with LICENSE, THIRD-PARTY-NOTICES, README and a README-FIRST.

Windows 10/11 x64. The exe is not code-signed, so SmartScreen may warn on first run (More info › Run anyway). The audio decoder needs the [VC++ Redistributable x64](https://aka.ms/vs/17/release/vc_redist.x64.exe), which most machines already have.

### New in 1.6.0: SoundSource

- The app is now **SoundSource** (`SoundSource.exe`), with every feature of earlier versions.
- A fresh start: settings live in `%AppData%\SoundSource` and projects use the `.sndsrc` extension. Settings, projects and mods from earlier versions are not carried over.
- Cyberpunk 2077's mod archive is named `SoundSource_audio.archive`.
- Not affiliated with Rogue Amoeba's macOS app of the same name.

### In 1.4.0: a game library

- **Finds your FMOD and Wwise games**: Steam, Epic, GOG, Xbox, EA, Ubisoft, Battle.net, Riot, `Games` folders, and folders you add. Each is checked for FMOD or Wwise by its files; other middleware is ignored. Results are saved; Rescan any time.
- **One window per game's status**: install location, FMOD/Wwise, support status, what works, what is missing, and the last validation. Games found but not moddable are listed with the reason.
- **Validate** runs the whole workflow (list, preview, extract, replace, rebuild, install, restore) against the installed game on a temporary copy.
- **Minecraft (Bedrock, Windows)**, *Supported*: the game's own FMOD reads rebuilt sounds back exactly. Not yet played through in the game.
- **Cyberpunk 2077**, *Experimental*: sound effects and music from the Wwise audio archives, built into one mod archive in `archive\pc\mod`. Voice lines are not supported. Not tested in the game.
- **Fix**: Vorbis replacements (Marvel Rivals included) lost their first 12–23 ms. They now start on time.
- Validated on the installed games: Dispatch, Minecraft, Cyberpunk 2077 and Civilization VI all pass. Only Marvel Rivals is labelled Full support; no other game has been tested in the game itself.

### In 1.3.0: more games, quieter look

- **Game switcher** at the top left. Marvel Rivals keeps its full workspace; switching away and back keeps it as it was.
- **Dispatch** (FMOD Studio banks), *Supported*: browse, preview, extract, replace, build, install with backups, restore. Rebuilt banks decode bit-exact and load in the game's own FMOD runtime; not yet played through in the game.
- **Civilization VI** (loose Wwise banks), *Experimental*: the same workflow; Vorbis, PCM and Wwise IMA ADPCM replacements. Not tested in the game.
- **Any folder** of unencrypted FMOD Studio banks or loose Wwise `.bnk`/`.wem`, *Experimental*, with a folder check that says what is and is not supported before you open it.
- **Restyled**: one neutral dark palette and one accent colour, flatter buttons, a static Setup marker instead of the pulse.
- Not supported and reported as such: encrypted FMOD banks, FMOD Ex, Wwise `.pck`, Unreal paks of games other than Marvel Rivals. Rebuilt FMOD banks are 16-bit PCM, so they are larger than the originals.

Details: [README › Other games](../blob/main/README.md#other-games).

### Getting started

1. Run `SoundSource.exe` and open the **Setup** tab. The Paks folder is detected on Steam installs.
2. Paste the game's AES key (the same one FModel uses) and use **More › Fetch latest mappings**.
3. **Load game**, pick a hero/skin/.bnk, listen, drop `{MediaID}-note.wav` files on the window, and **Build mod**.

### Also included (since 1.2.0)

- **Search**: the filter box takes several words, `"quoted phrases"` and `-exclusions`, and searches categories. There is also a finder for the hero/skin/.bnk tree (Ctrl+Shift+F, Enter for the next match).
- **Playback feedback**: a *Game original* / *Mod's audio* / *Your replacement* now-playing label, hover tooltips on replaced rows, and keyboard shortcuts: Space to play, Shift+Space for the original, Esc to stop, F1 for the full list.
- **Staging**: play a staged file before building, jump to the sound it replaces, show it in its folder, and unstage it with Delete. Build mod now catches staged files that went missing and offers to build the rest.
- **Reliability**: settings and projects are saved atomically, and each project keeps a `.bak` of its previous save. A corrupt settings file is kept aside instead of being overwritten. Unexpected errors go to `%AppData%\SoundSource\logs` instead of closing the window.
- **Feedback**: a busy bar shows while long work runs, and the status line keeps its last 60 messages (hover to read them, right-click to copy).
- **Packaging**: the Windows build is self-contained, and CI builds and tests every tag.

Full list: [IMPROVEMENTS.md](../blob/main/IMPROVEMENTS.md). Build from source: [docs/BUILDING.md](../blob/main/docs/BUILDING.md).

### Licence

The app is MIT licensed. The executable also includes UAssetToolRivals (GPL-3.0); see THIRD-PARTY-NOTICES.md. The complete source is in this repository. Marvel Rivals and its audio belong to NetEase and Marvel; nothing of the game is included.
