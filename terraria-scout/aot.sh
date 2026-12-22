#!/usr/bin/env bash
# Precompiles (AOT) assemblies with the patched Mono's AOT compiler for Intel macOS, in the
# mode the iPhone uses: AOT code where there is some, interpreter for everything else
# (--full-aot-interp at run time). Each X.dll gets X.dll.dylib next to it, where Mono looks.
# Usage: aot.sh <mono build dir> <framework dir> <search dirs, colon-separated> <assembly>...
set -uo pipefail
MONO="$1"; FW="$2"; SEARCH="$3"; shift 3
AOT="$MONO/cross/mono-aot-cross"
[ -x "$AOT" ] || { echo "no AOT compiler at $AOT"; exit 1; }
export MONO_PATH="$FW:$SEARCH"
ok=0; bad=0
for asm in "$@"; do
    start=$(date +%s)
    log="$asm.aot.log"
    if "$AOT" --aot="full,interp,outfile=$asm.dylib" "$asm" >"$log" 2>&1 && [ -f "$asm.dylib" ]; then
        ok=$((ok+1))
        echo "AOT ok   $(basename "$asm") in $(( $(date +%s) - start ))s ($(du -h "$asm.dylib" | cut -f1))"
    else
        bad=$((bad+1))
        echo "AOT FAIL $(basename "$asm") (exit $?), last lines:"
        tail -15 "$log"
    fi
    grep -ciE "^(Error|Warning).*method|failed to compile|Unable to compile" "$log" | xargs -I{} echo "   {} methods skipped/failed"
done
echo "AOT: $ok compiled, $bad failed"
