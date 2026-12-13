SoundSource - Windows x64
=================================

SoundSource.exe is the whole application. It is self-contained: it carries the .NET
runtime, the Avalonia/Skia graphics libraries and the vgmstream audio decoder inside
itself, so there is nothing else to install and no other file it needs beside it.

1. Put SoundSource.exe in any folder you like and run it.
   Windows SmartScreen may warn the first time, because the file is not code-signed:
   choose "More info" > "Run anyway".
2. Open the Setup tab: the Paks folder is found for you on Steam installs; paste the
   game's AES key (the one FModel asks for) and use More > Fetch latest mappings.
3. Press Load game. Browse, stage your audio, and Build mod.
4. Another game? Click "Marvel Rivals" at the top left and pick Dispatch,
   Civilization VI, or any folder of FMOD or Wwise audio. See README.md, "Other games",
   for what each supports.

Files the app creates itself, at first use, outside this folder:
  %AppData%\SoundSource\settings.json   your settings (paks folder, AES key, layout)
  %AppData%\SoundSource\vgmstream\      the audio decoder, unpacked from the exe
  %AppData%\SoundSource\logs\           error logs, if anything goes wrong
  next to the exe: the Oodle library, downloaded the first time you use voice lines
  a temporary folder (%TEMP%) for previews and builds, cleaned up as it goes

The audio decoder needs the Microsoft Visual C++ Redistributable (x64), which almost
every Windows machine already has: https://aka.ms/vs/17/release/vc_redist.x64.exe

README.md explains every feature; IMPROVEMENTS.md lists what changed in each version;
LICENSE and THIRD-PARTY-NOTICES.md are the licences that travel with the program.
