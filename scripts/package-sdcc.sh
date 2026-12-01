#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
version=4.6.0
source_sha=5fd6a93e5997ce01756868fe35e441095cfb637894a80c262514a634094973b6
base_url=https://downloads.sourceforge.net/project/sdcc
publish_dir=${1:?Indica la cartella di publish}
target=${2:?Indica il runtime .NET}
mkdir -p "$publish_dir"
publish_dir=$(cd "$publish_dir" && pwd)
toolchain="$publish_dir/toolchain/sdcc"
mkdir -p "$toolchain/bin"

scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
source_name="sdcc-src-$version.tar.bz2"
archive=${ALEX80_SDCC_SOURCE:-"$scratch/$source_name"}

verify() {
    local actual
    actual=$(sha256sum "$1" | cut -d ' ' -f 1)
    if [[ $actual != "$2" ]]; then
        echo "Checksum non valido per $1" >&2
        return 1
    fi
}

if [[ -z ${ALEX80_SDCC_SOURCE:-} ]]; then
    curl --fail --location --retry 3 "$base_url/sdcc/$version/$source_name" -o "$archive"
fi
verify "$archive" "$source_sha"
mkdir "$scratch/source"
tar -xf "$archive" -C "$scratch/source" --strip-components=1
cp "$archive" "$publish_dir/$source_name"
cp "$scratch/source/"{LICENSE,COPYING} "$toolchain/"

case "$target" in
    osx-arm64|osx-x64|linux-x64)
        case "$target:$(uname -s):$(uname -m)" in
            osx-arm64:Darwin:arm64|osx-x64:Darwin:x86_64|linux-x64:Linux:x86_64) ;;
            *) echo "Host incompatibile con $target" >&2; exit 1 ;;
        esac
        (
            cd "$scratch/source"
            ports=()
            while IFS= read -r flag; do ports+=("$flag"); done < <(
                ./configure --help | awk '/--disable-.*-port/ && !/--disable-z80-port/ {print $1}'
            )
            if [[ $(uname -s) == Darwin ]]; then
                export MACOSX_DEPLOYMENT_TARGET=13.0
                export CPPFLAGS="${CPPFLAGS:-} -I$(brew --prefix boost)/include"
                jobs=$(sysctl -n hw.ncpu)
            else
                jobs=$(nproc)
            fi
            ./configure --prefix="$scratch/install" --disable-ucsim --disable-sdcdb \
                --disable-non-free --disable-nls --without-ccache "${ports[@]}"
            (( jobs <= 8 )) || jobs=8
            make -j "$jobs"
            make install
        )
        cp -p "$scratch/install/bin/"{sdcc,sdcpp,sdasz80,sdldz80} "$toolchain/bin/"
        mkdir -p "$toolchain/share/sdcc/lib"
        cp -R "$scratch/install/share/sdcc/include" "$toolchain/share/sdcc/"
        cp -R "$scratch/install/share/sdcc/lib/z80" "$toolchain/share/sdcc/lib/"
        cp -R "$scratch/install/libexec" "$toolchain/"
        ;;
    win-x64)
        installer="$scratch/sdcc-setup.exe"
        curl --fail --location --retry 3 \
            "$base_url/sdcc-win64/$version/sdcc-$version-x64-setup.exe" -o "$installer"
        verify "$installer" 0a165e155a052fcf7c29ea703ee77d5a8eb578eba58279e79e885618dc4b2e1a
        "/c/Program Files/7-Zip/7z.exe" x "$(cygpath -w "$installer")" "-o$(cygpath -w "$scratch/install")"
        cp -p "$scratch/install/bin/"{sdcc,sdcpp,sdasz80,sdldz80}.exe "$toolchain/bin/"
        for runtime in "$scratch/install/bin/"*.dll; do
            [[ ! -f "$runtime" ]] || cp -p "$runtime" "$toolchain/bin/"
        done
        mkdir -p "$toolchain/lib"
        cp -R "$scratch/install/include" "$toolchain/"
        cp -R "$scratch/install/lib/z80" "$toolchain/lib/"
        if [[ -d "$scratch/install/libexec" ]]; then
            cp -R "$scratch/install/libexec" "$toolchain/"
        fi
        ;;
    *)
        echo "Pacchetto SDCC non definito per $target" >&2
        exit 1
        ;;
esac

(
    cd "$scratch"
    runtime="$root/Alex80_IDE/Assets/SDCC/input.c"
    export SDCC_HOME="$toolchain"
    if [[ $target == win-x64 ]]; then
        export SDCC_HOME=$(cygpath -w "$toolchain")
        extension=.exe
    else
        extension=
    fi
    export PATH="$toolchain/bin:$PATH"
    "$toolchain/bin/sdcc$extension" -mz80 -c -o input.rel "$runtime"
    "$scratch/install/bin/sdar$extension" -rcs alex80_io.lib input.rel
    cp alex80_io.lib "$toolchain/"
)

if [[ $target == osx-* ]]; then
    expected_arch=${target#osx-}
    [[ $expected_arch != x64 ]] || expected_arch=x86_64
    while IFS= read -r executable; do
        [[ $(lipo -archs "$executable") == "$expected_arch" ]]
        if otool -L "$executable" | tail -n +2 | awk '$1 !~ /^\/(usr\/lib|System\/Library)\// {print; unexpected=1} END {exit !unexpected}'; then
            echo "Dipendenza non inclusa nel pacchetto di $executable" >&2
            exit 1
        fi
    done < <(find "$toolchain/bin" "$toolchain/libexec" -type f -perm -100)
fi

mkdir "$scratch/smoke test"
cd "$scratch/smoke test"
printf '#include <stdint.h>\nuint8_t n = 4;\nint main(void) { return n; }\n' > hello.c
if [[ $target == win-x64 ]]; then
    PATH="$toolchain/bin:$PATH" SDCC_HOME="$(cygpath -w "$toolchain")" "$toolchain/bin/sdcc.exe" -mz80 --nostdlib "-L$(cygpath -w "$toolchain/lib/z80")" -lz80 hello.c
else
    env -i PATH="$toolchain/bin" SDCC_HOME="$toolchain" "$toolchain/bin/sdcc" -mz80 --nostdlib "-L$toolchain/share/sdcc/lib/z80" -lz80 hello.c
fi
test -s hello.ihx
