Programs of other people that Game Dumper brings along. "tools" holds them ready to run; the other folders hold the source of those that were changed or built for this program.

unluac             1.2.3.561 (github.com/viruscamp/unluac, MIT). Added: src/gd/Batch.java; names of outer variables in scripts without debug information.
                   Build: javac --release 8 -d o $(find src -name "*.java"), then jar cfe unluac.jar unluac.Main -C o .
luajit-decompiler  v2 (github.com/marsinator358/luajit-decompiler-v2, MIT). Changed: builds with MinGW, writes to a pipe, opens no windows.
                   Build: x86_64-w64-mingw32-g++ -include cstring -fpermissive -D_CHAR_UNSIGNED -funsigned-char -O2 -std=c++20 -static -s -Wl,--stack,268435456 -o luajit-decompiler.exe main.cpp ast/ast.cpp bytecode/*.cpp lua/lua.cpp -lshlwapi -lcomdlg32 -lshell32 -lole32
depyo              1.3.0 (github.com/skuznetsov/depyo.js, MIT), packed into one program with QuickJS (github.com/quickjs-ng/quickjs, MIT). See depyo/build.sh.
hldump             Built on hlbc 0.8 (github.com/Gui-Yom/hlbc, MIT). Changed: argument names, type names, enum values. Build: cargo build --release
lcf2xml            From liblcf (github.com/EasyRPG/liblcf, MIT), built with -DLIBLCF_WITH_ICU=OFF -DLIBLCF_WITH_XML=OFF -DLIBLCF_WITH_INI=OFF -DBUILD_SHARED_LIBS=OFF and the tool switched on without the XML reader.
dex2jar            2.4 (github.com/pxb1988/dex2jar, Apache-2.0), only the parts needed to read .dex files.
ffdec, vgmstream, unrpyc, UndertaleModLib, Underanalyzer: see THIRD-PARTY.md.
fast               Written for this program (fast.cpp), with libdeflate (MIT), bcdec (MIT), the ETC part of Texture2DDecoder (MIT) and LzmaDec from the LZMA SDK (public domain), all unchanged. Build: sh fast/build.sh
