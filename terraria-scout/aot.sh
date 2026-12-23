#!/usr/bin/env bash
# Precompiles (AOT) assemblies with the patched Mono's AOT compiler for 64-bit Intel, in the
# mode the iPhone uses: AOT code where there is some, interpreter for everything else
# (--full-aot-interp at run time). Each X.dll gets X.dll.dylib (X.dll.so on Linux) next to it, where
# Mono looks.
# Usage: aot.sh <mono build dir> <framework dir> <search dirs, colon-separated> <assembly>...
set -uo pipefail
MONO="$1"; FW="$2"; SEARCH="$3"; shift 3
AOT="$MONO/cross/mono-aot-cross"
[ -x "$AOT" ] || { echo "no AOT compiler at $AOT"; exit 1; }
case "$(uname -s)" in Darwin) EXT=dylib ;; *) EXT=so ;; esac
export MONO_PATH="$FW:$SEARCH"
ok=0; bad=0
for asm in "$@"; do
    start=$(date +%s)
    log="$asm.aot.log"
    # Trampoline tables sized like the iOS build's (scripts/build_ios.sh), larger for big assemblies;
    # the defaults (4096) run out as soon as tModLoader starts, and Calamity needs more than 4096
    # interface-call (imt) ones.
    TRAMP="ntrampolines=65536,nrgctx-trampolines=65536,nimt-trampolines=65536,ngsharedvt-trampolines=65536"
    TRAMP="$TRAMP,nftnptr-arg-trampolines=16384,nunbox-arbitrary-trampolines=16384"
    if "$AOT" --aot="full,interp,$TRAMP,outfile=$asm.$EXT" "$asm" >"$log" 2>&1 && [ -f "$asm.$EXT" ]; then
        ok=$((ok+1))
        echo "AOT ok   $(basename "$asm") in $(( $(date +%s) - start ))s ($(du -h "$asm.$EXT" | cut -f1))"
    else
        bad=$((bad+1))
        echo "AOT FAIL $(basename "$asm") (exit $?), last lines:"
        tail -15 "$log"
    fi
    grep -ciE "^(Error|Warning).*method|failed to compile|Unable to compile" "$log" | xargs -I{} echo "   {} methods skipped/failed"
done
echo "AOT: $ok compiled, $bad failed"
