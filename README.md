# Game Dumper

A Windows program that opens up a game: pick its `.exe` or its folder, and it works out the engine and saves the code, images, sound, models and data to a folder. You can browse and search everything in the same window.

Every dump ends with a report: which engine it is and how that was recognised, what was done, and what was skipped or failed and why.

## Download

1. Get `Game-Dumper-2.0-win-x64.zip` from **Releases** and unzip it.
2. Run `Game Dumper.exe`.

It needs 64-bit Windows 10 or 11 and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64). Windows offers the download if it's missing.

Some parts use programs you install yourself. Without them only those parts are switched off.

| Program | Needed for |
|---|---|
| [Ghidra](https://github.com/NationalSecurityAgency/ghidra/releases) and Java 21 or later | Machine code as C |
| Java | Java and Flash games |
| Python 3 | Compiled Ren'Py scripts |

## What it reads

| Engine | What you get | Tested with |
|---|---|---|
| Unity (Mono) | C# source, PNG, OGG and WAV, OBJ, text, settings as JSON | games |
| Unity (IL2CPP) | Classes, methods and addresses, `dump.cs`, DLLs for dnSpy, methods as C through Ghidra, and the content above | games |
| Unity for the web | Classes and content from `.data` and `.wasm` | web builds of 2019.4 and 2022.1 |
| Unreal 4 and 5 | PNG, sound, glTF models, data as JSON, blueprints as pseudo-code, original files. Encrypted games need the AES key, some need a `.usmap` | sample archives |
| Unreal 1, 2 and 3 | UnrealScript source, sound, object lists, images from 1 and 2 | Unreal Tournament's packages, small samples of 2 and 3 |
| Godot 3 and 4 | GDScript source, images, sound, original files | sample games |
| GameMaker | GML, sprites, sound, strings, objects, rooms | sample game |
| Roblox places and models | Luau scripts in their tree, all objects and properties | real places |
| Source 2 | PNG, sound, glTF models, scripts and settings as text | sample files |
| Source, id Tech | The files in the archives | samples |
| Bethesda `.bsa` and `.ba2` | The files in the archives, from Morrowind to Starfield | archives made with another program |
| XNA, MonoGame, FNA | C# source, images, sound, fonts and tables from `.xnb` | sample content |
| Other .NET programs | C# source, also from a single-file `.exe` | games and a test program |
| Cocos2d-x | Images, sprites cut from their sheets, sound, data, C++ class names | game |
| Flash `.swf` | ActionScript, images, shapes, sound, text | sample movies |
| Ren'Py | Scripts, also compiled ones, and all files | samples |
| Electron and NW.js | JavaScript laid out to be readable, sources from source maps, all files | game and samples |
| RPG Maker XP to MZ, LÖVE, PyInstaller, Java | The files inside; Java source for Java games | samples |
| Any other Windows program | C++ classes, imports, exports, text, and every function as C through Ghidra | games |

"Samples" means small files made for testing, not a finished game. If something fails on yours, open an issue with its `report.md` and `problems.txt`.

It doesn't get past encryption or anti-cheat: protected code is reported as unreadable.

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
| `vendor` | Code and tools by others that are shipped with it |

## Licence

GPL-3.0, because it's built on UndertaleModLib. See [LICENSE](LICENSE), and [THIRD-PARTY.md](THIRD-PARTY.md) for everything it uses.

Use it on games you own, and check their terms before sharing what you take out: the content still belongs to its makers.
