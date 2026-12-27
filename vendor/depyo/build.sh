# Needs esbuild and the npm packages buffer and path-browserify, plus quickjs-ng's qjsc and library.
A="--alias:path=path-browserify --alias:node:path=path-browserify --alias:fs=./empty.js --alias:zlib=./empty.js --alias:node:fs=./empty.js"
npx esbuild lib.js --bundle --platform=neutral --format=iife --main-fields=main $A --outfile=depyo.bundle.txt
npx esbuild main.js --bundle --platform=neutral --format=esm --external:qjs:std --external:qjs:os --outfile=depyo.bundle.js
# then: qjsc -e -m -o depyo.c depyo.bundle.js, and compile depyo.c together with quickjs.c dtoa.c libregexp.c libunicode.c quickjs-libc.c
