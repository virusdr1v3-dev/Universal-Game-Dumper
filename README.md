# Game Dumper

A Windows program that opens up a game: pick its `.exe` or its folder, and it works out the engine and saves the code, images, sound, models and data to a folder. You can browse and search everything in the same window.

Every dump ends with a report: which engine it is and how that was recognised, what was done, and what was skipped or failed and why.

## Download

1. Get `Game-Dumper-3.0-win-x64.zip` from **Releases** and unzip it.
2. Run `Game Dumper.exe`.

It needs 64-bit Windows 10 or 11 and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64). Windows offers the download if it's missing.

Some parts use programs you install yourself. Without them only those parts are switched off.

| Program | Needed for |
|---|---|
| [Ghidra](https://github.com/NationalSecurityAgency/ghidra/releases) and Java 21 or later | Machine code as C |
| Java | Java, Flash and Android games, ordinary compiled Lua |
| Python 3 | Compiled Ren'Py scripts |

## What it reads

| Engine | What you get | Tested with |
|---|---|---|
| Unity (Mono) | C# source, PNG, on request every sprite cut from its atlas, OGG and WAV, OBJ, text, settings as JSON | games |
| Unity (IL2CPP) | Classes, methods and addresses, `dump.cs`, DLLs for dnSpy, methods as C through Ghidra, and the content above | games |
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

## Build it yourself

With the .NET 10 SDK, from this folder:

```
dotnet publish src/App -c Release -o app
dotnet publish src/Source2 -c Release -r win-x64 --self-contained false -o app/tools/source2
```

Then run `app/Game Dumper.exe`. The release zip holds the same files, moved into `bin` so that only the program is in sight.

| Folder | What it is |
|---|---|
| `src/App` | The window (WinForms and WebView2; the interface is in `web`) |
| `src/Core` | Engine detection and all the readers |
| `src/Source2` | The Source 2 reader, a program of its own |
| `src/Cli` | A small command-line runner for tests |
| `vendor` | Code and tools by others that are shipped with it. `vendor/README.txt` says what was changed and how each was built |

## Licence

GPL-3.0, because it's built on UndertaleModLib. See [LICENSE](LICENSE), and [THIRD-PARTY.md](THIRD-PARTY.md) for everything it uses.

Use it on games you own, and check their terms before sharing what you take out: the content still belongs to its makers.
