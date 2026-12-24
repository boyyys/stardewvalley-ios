#!/usr/bin/env bash
# What holds the memory of the running client (on normal .NET): objects by kind, and for the
# largest kinds of plain data, who keeps some of them. Prints names and sizes only.
# Usage: heap.sh <process> <work dir>
set -uo pipefail
PID="$1"; W="$2"; export PATH="$PATH:$HOME/.dotnet/tools" DOTNET_ROOT="${DOTNET_ROOT:-/usr/share/dotnet}"
command -v dotnet-dump >/dev/null || dotnet tool install -g dotnet-dump 2>&1 | tail -1
dotnet-dump collect -p "$PID" --type Heap -o "$W/heap.dmp" | tail -1; ls -lh "$W/heap.dmp" | cut -c1-80
ask() { dotnet-dump analyze "$W/heap.dmp" "$@" -c exit 2>&1; }
ask -c "eeheap -gc" | tail -6
ask -c "dumpheap -stat -live" > "$W/stat.txt"
echo "===== objects still in use, by kind (count, bytes, kind)"; tail -45 "$W/stat.txt" | cut -c1-170
for kind in $(tail -45 "$W/stat.txt" | grep -E '(Byte|Color|UInt32|Int32|UInt16)\[\]$|\[\]$' | tail -8 | awk '{print $1}'); do
    ask -c "dumpheap -mt $kind -live" | awk 'NF == 3 && $1 ~ /^[0-9a-f]+$/ { gsub(",", "", $3); print $1, $3 }' > "$W/one.txt"
    echo "===== $kind $(grep -m1 "^ *$kind" "$W/stat.txt" | awk '{print $NF}'): sizes"
    awk '{ b = $2 < 1e3 ? "under 1 KB" : $2 < 1e4 ? "1-10 KB" : $2 < 1.3e5 ? "10-130 KB" : $2 < 1e6 ? "130 KB-1 MB" : $2 < 1e7 ? "1-10 MB" : "over 10 MB"; n[b]++; s[b] += $2 }
         END { for (b in n) printf "%-14s %8d  %6.0f MB\n", b, n[b], s[b] / 1048576 }' "$W/one.txt"
    # the largest one, one from the middle of the top 200, and three by chance among those over 10 KB
    PICK=$( { sort -k2 -rn "$W/one.txt" | sed -n '1p;100p'; awk '$2 > 1e4' "$W/one.txt" | shuf -n 3 --random-source=<(yes); } | awk '{print $1 ":" $2}' | sort -u)
    for p in $PICK; do
        echo "--- ${p#*:} bytes, kept by"; ask -c "gcroot ${p%%:*}" | grep -E -- "->|HandleTable|static|Thread" | head -14 | sed -E 's/[0-9a-f]{12,16} ?//g' | cut -c1-150
    done
done
rm -f "$W/heap.dmp"
