# Game Dumper

A Windows program that opens up a game: pick its `.exe` or its folder, and it works out the engine and saves the code, images, sound, models and data to a folder. You can browse and search everything in the same window.

Every dump ends with a report: which engine it is and how that was recognised, what was done, and what was skipped or failed and why.

## Download

Get `Game-Dumper-3.3.0-Setup.exe` from **[Releases](https://github.com/virusdr1v3-dev/Universal-Game-Dumper/releases/latest)** and run it. It needs 64-bit Windows 10 or 11.

The setup asks where the program goes and where your dumps go, then brings what is missing. What you already have is left alone.

| Extra | Needed for | Download |
|---|---|---|
| .NET 10 | Starting the program. Windows asks for permission | 60 MB |
| WebView2 | The window. Windows 11 has it already | 2 MB |
| Java 25 (Temurin) | Java, Flash and Android games, ordinary compiled Lua, and Ghidra | 141 MB |
| Ghidra 12.1 | Machine code as C | 569 MB |
| Python 3.13 | Compiled Ren'Py scripts | 11 MB |

Untick what you don't need. Without Java, Ghidra or Python only the parts that use them are switched off, and running the setup again adds them later. They come from their makers' own sites and are checked before use. Java, Ghidra and Python go into the program's folder and change nothing else on the PC. If that folder's path has letters like ä or 漢 in it, which Ghidra can't start from, they go into `C:\ProgramData\Game Dumper` instead.

**IDA** is in the list, off by default. Game Dumper doesn't use it, and Hex-Rays only gives it out with an account of your own, so the setup just opens its download page.

**Windows may warn** that the publisher is unknown, because the setup has no paid signature. Choose "More info", then "Run anyway", or build it yourself from the source below.

To remove it, use Windows' list of installed apps. Your dumps stay.

## What it reads

| Engine | What you get | Tested with |
|---|---|---|
| Unity (Mono) | C# source, PNG, on request every sprite cut from its atlas, OGG and WAV, OBJ, text, settings as JSON | games |
| Unity (IL2CPP) | Classes, methods and addresses, `dump.cs`, DLLs you can open in dnSpy or ILSpy, methods as C through Ghidra, and the content above | games |
| Unity for the web | Classes and content from `.data` and `.wasm` | web builds of 2019.4 and 2022.1 |
| Unreal 4 and 5 | PNG, sound, glTF models, data as JSON, blueprints as pseudo-code, original files. Encrypted games need the AES key, some need a `.usmap` | sample archives |
| Unreal 1, 2 and 3 | UnrealScript source, sound, object lists, images from 1 and 2 | Unreal Tournament's packages, small samples of 2 and 3 |
| Godot 3 and 4 | GDScript source, scenes and resources as `.tscn` and `.tres`, images, sound, original files | Godot's demo projects, exported with 3.6 and 4.5; 73 scenes were loaded back into Godot and compared |
| GameMaker | GML, sprites, sound, strings, objects, rooms | sample game |
| Clickteam Fusion 2 and 2.5 | Images named after their objects and animations, sound, frames, objects and texts as JSON. Not the events | 12 games and examples by different people, 2013 to today |
| Defold | Lua source, sprites cut from the atlases, sound, settings | the same game built with 1.2, 1.8 and 1.12 |
| HashLink and Heaps (Haxe) | Haxe-like source, tables, images, sound from `.pak` | test program and archive |
| OpenFL and HaxeFlixel | Sprites cut from Sparrow and Adobe Animate sheets, sound, data, C++ class names | Psych Engine (Friday Night Funkin') |
| Kirikiri | Scripts as ordinary text, TLG pictures as PNG, sound. Archives with a game's own encryption stay closed | test archive with pictures from Kirikiri's own repository |
| Solar2D (Corona) | Lua source, images, sound | test archive |
| LÖVE | Lua source, also from compiled scripts, cut sprites, all files | samples |
| Cocos2d-x | Images, also from `.pvr` and `.ccz`, sprites cut from their sheets, sound, data, compiled Lua, C++ class names | game |
| Doom engine (`.wad`) | Images, wall textures put together, sound, music as MIDI, each map as its own `.wad` | Freedoom |
| Source 2 | PNG, sound, glTF models, scripts and settings as text | sample files |
| Source | The files in the archives, VTF textures as PNG | sample archive, textures of two mods |
| Other id Tech | The files in `.pak`, `.pk3` and `.pk4` | samples |
| Bethesda `.bsa` and `.ba2` | The files in the archives, from Morrowind to Starfield | archives made with another program |
| Roblox places and models | Luau scripts in their tree, all objects and properties | real places |
| RPG Maker 2000 and 2003 | Database and maps as XML, images, sound | EasyRPG's test games |
| RPG Maker XP to MZ | Scripts and files, decrypted where the key is in the game | samples |
| XNA, MonoGame, FNA | C# source, images, sound, fonts and tables from `.xnb` | sample content |
| Other .NET programs | C# source, also from a single-file `.exe` | games and a test program |
| Java, LibGDX | Java source, files, sprites cut from their atlases | samples |
| Python (PyInstaller) | Python source to read, not to run; the exact instructions beside it where something is unsure | test programs of Python 3.13 |
| Ren'Py | Scripts, also compiled ones, and all files | samples |
| Electron and NW.js, with Construct, Phaser, GDevelop and others by name | JavaScript laid out to be readable, sources from source maps, cut sprites, all files | game and samples |
| Flash `.swf` | ActionScript, images, shapes, sound, text | sample movies |
| Scratch 3 `.sb3` | The blocks written out as text, costumes, sounds | Scratch's own test projects |
| Android apps | The engine inside, when it's one of the above; otherwise Java source, images, sound, data | LibGDX game (Unciv), samples |
| Any other Windows program | C++ classes, imports, exports, text, every function as C through Ghidra, and the pictures, sprite sheets, sounds and data in its folder | games |

Sprites that were packed tightly can show slivers of their neighbours at the edges.

"Samples" means small files made for testing, not a finished game. If something fails on yours, open an issue with its `report.md` and `problems.txt`.

It doesn't get past encryption or anti-cheat: protected code is reported as unreadable.

## When to use the slower options

Two options are off at first, because most dumps don't need them.

**Sprites** (Unity) cuts every small picture out of the big sheets that games pack them into.

- Turn it on for 2D games when you want single pictures: a character's animation frames, items, icons, buttons.
- Leave it off when the whole sheets are enough. **Images** saves those anyway.
- A big 2D game can give tens of thousands of files, which takes minutes and a lot of disk space.
- Other engines don't have this option. Where their sheets can be cut, **Images** does it.

**Machine code as C** (needs Ghidra) shows what the functions of a compiled program do.

- Turn it on when you need to know *how* something works, such as how damage is worked out, and the game is Unity IL2CPP or has its own C++ engine.
- Leave it off when names are enough. For Unity IL2CPP, **Code** already lists every class, field and method with its address, which is usually what a mod needs.
- It isn't offered when the dump already has readable source, as with Unity Mono, and it's switched off for programs whose code is encrypted.
- It takes from minutes to hours: about 15 minutes for Among Us and 24 for Geometry Dash on one PC. The result is worked out from machine code, so it's there to be read, not compiled.

## When a dump is interrupted

Closing the window during a dump asks whether to stop it or let it go on. It doesn't need the window, and opening Game Dumper again shows how far it is.

A dump that was cut off (stopped, a crash, the PC switched off) shows **Not finished** with a **Continue** button. Finished parts are kept, and so are functions already turned into C. Any other part it was working on starts again. If the game was updated since, the dump has to start over.

## When something couldn't be read

A dump with entries in `problems.txt` shows an **Apply patches** button. It reads only the affected parts again, from the game's own files, and puts the results into the same dump:

- Functions Ghidra gave up on get up to 15 minutes each instead of 45 seconds.
- Content is read again with the present version of the program, so fixes in a newer version also help older dumps.
- Unity objects whose class is missing from the game are kept as bytes in `Data/Unreadable`, with the texts found in them.

What still can't be read stays in `problems.txt` with the reason. If the game was updated after the dump, it has to be dumped again instead.

## Build it yourself

With the .NET 10 SDK, from this folder:

```
dotnet publish src/App -c Release -o app
dotnet publish src/Source2 -c Release -r win-x64 --self-contained false -o app/tools/source2
```

Then run `app/Game Dumper.exe`. The setup installs the same files, moved into `bin` so that only the program is in sight.

To make the setup, zip what is inside `app`, then:

```
dotnet build src/Setup -c Release -o out
dotnet build src/Setup -c Release -o out -p:App=<full path of the zip> -p:Remover=<full path of out/Uninstall.exe>
```

For scripts: `Game-Dumper-3.3.0-Setup.exe --silent --dir D --dumps D --extras all`, where `all` can be `none` or a list such as `java,ghidra`.

| Folder | What it is |
|---|---|
| `src/App` | The window (WinForms and WebView2; the interface is in `web`) |
| `src/Core` | Engine detection and all the readers |
| `src/Source2` | The Source 2 reader, a program of its own |
| `src/Setup` | The setup and the uninstaller (WPF on the .NET Framework that Windows has) |
| `vendor/fast` | The slowest inner loops in C++ (`fast.dll`): texture blocks to pixels, PNG, LZMA. `sh vendor/fast/build.sh` builds it with MinGW-w64. Without it, or with `GAMEDUMPER_FAST=0`, the C# versions do the same work |
| `src/Cli` | A small command-line runner for tests |
| `vendor` | Code and tools by others that are shipped with it. `vendor/README.txt` says what was changed and how each was built |

## Licence

GPL-3.0, because it's built on UndertaleModLib. See [LICENSE](LICENSE), and [THIRD-PARTY.md](THIRD-PARTY.md) for everything it uses.

Use it on games you own, and check their terms before sharing what you take out: the content still belongs to its makers.
