#!/bin/sh
# Builds fast.dll with MinGW-w64 (sh build.sh), or fast.so for tests under Linux (sh build.sh linux).
set -e; cd "$(dirname "$0")"; O=$(mktemp -d); F="-O3 -DNDEBUG -fno-strict-aliasing -fvisibility=hidden -DZ7_ST $FLAGS"
if [ "$1" = linux ]; then P=""; F="$F -fPIC"; OUT=${2:-fast.so}; else P=x86_64-w64-mingw32-; OUT=${2:-fast.dll}; fi
for f in libdeflate/lib/deflate_compress.c libdeflate/lib/zlib_compress.c libdeflate/lib/adler32.c libdeflate/lib/crc32.c libdeflate/lib/utils.c libdeflate/lib/x86/cpu_features.c lzma/LzmaDec.c; do ${P}gcc $F -Ilibdeflate -Wno-attributes -c $f -o "$O/$(basename $f .c).o"; done
for f in fast.cpp texture2ddecoder/etc.cpp; do ${P}g++ $F -std=c++17 -fno-exceptions -fno-rtti -c $f -o "$O/$(basename $f .cpp).o"; done
if [ "$1" = linux ]; then g++ $FLAGS -shared -o "$OUT" "$O"/*.o; else ${P}g++ -shared -static -s -o "$OUT" "$O"/*.o; fi; rm -r "$O"
