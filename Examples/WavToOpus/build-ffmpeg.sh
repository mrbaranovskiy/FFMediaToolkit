#!/usr/bin/env bash
# Builds the FFmpeg submodule (./FFmpeg) as x64 shared DLLs for the WavToOpus example.
#
# Get the sources with LF line endings (configure is a shell script and fails with CRLF):
#   git -c core.autocrlf=false submodule update --init Examples/WavToOpus/FFmpeg
#
# Run from an MSYS2 UCRT64 shell (needs: mingw-w64-ucrt-x86_64-gcc, -nasm, -pkgconf, make, diffutils):
#   ./build-ffmpeg.sh [path-to-ffmpeg-sources]      (default: ./FFmpeg)
# or from any shell on Windows:
#   C:\msys64\usr\bin\env MSYSTEM=UCRT64 C:\msys64\usr\bin\bash -lc "/c/path/to/build-ffmpeg.sh"
#
# Output: ./ffmpeg-bin/*.dll (committed), which WavToOpus.csproj copies to runtimes/win-x64/native.
# Intermediate files, headers and import libraries stay in ./ffmpeg-build (ignored).
# The result is LGPL (no --enable-gpl), which is all the example needs.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
src="$(cd "${1:-$here/FFmpeg}" && pwd)"
build="$here/ffmpeg-build"
prefix="$build/install"
out="$here/ffmpeg-bin"

[ -x "$src/configure" ] || { echo "No FFmpeg configure script in $src (run: git submodule update --init)" >&2; exit 1; }
if head -1 "$src/configure" | grep -q $'\r'; then
    echo "$src has CRLF line endings. Re-checkout it with LF endings:" >&2
    echo "  cd \"$src\" && git config core.autocrlf false && git rm -q --cached -r . && git reset -q --hard" >&2
    exit 1
fi
case "${MSYSTEM:-}" in UCRT64|MINGW64|CLANG64) ;; *) echo "Run this from an MSYS2 UCRT64/MINGW64 shell" >&2; exit 1;; esac

mkdir -p "$build"
cd "$build"

# Out-of-tree build keeps the source folder clean.
"$src/configure" \
    --prefix="$prefix" \
    --arch=x86_64 \
    --enable-shared \
    --disable-static \
    --disable-programs \
    --disable-doc \
    --disable-debug \
    --extra-ldflags="-static"   # fold libgcc, libstdc++, winpthread, zlib, iconv into the DLLs

make -j"$(nproc)"
rm -rf "$prefix"
make install

# The DLLs must not depend on anything from MSYS2, or they won't load outside the MSYS2 shell.
msys_deps="$(objdump -p "$prefix/bin"/*.dll | sed -n 's/.*DLL Name: //p' | sort -u |
    while read -r dll; do [ -e "$MINGW_PREFIX/bin/$dll" ] && echo "$dll"; done || true)"
if [ -n "$msys_deps" ]; then
    echo "ERROR: DLLs depend on MSYS2 DLLs that won't exist on other machines:" >&2
    echo "$msys_deps" >&2
    exit 1
fi

rm -rf "$out"
mkdir -p "$out"
cp "$prefix/bin"/*.dll "$out/"

echo
echo "OK: no MSYS2 runtime dependencies. DLLs:"
ls -1 "$out"
