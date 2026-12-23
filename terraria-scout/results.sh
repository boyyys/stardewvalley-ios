#!/usr/bin/env bash
# Prints what a test run did: timings, hooks, console output without the progress lines, and
# the errors in tModLoader's log.
# Usage: results.sh <work dir> <title>
W="$1"
echo "===== tModLoader $(cat "$W/tml-version.txt" 2>/dev/null), $2"
cat "$W/run.summary" 2>/dev/null
if [ -f "$W/hook-targets.txt" ]; then
    echo "===== hook targets: $(wc -l < "$W/hook-targets.txt") methods; by assembly:"
    cut -f1 "$W/hook-targets.txt" | sort | uniq -c
    echo "--- by class (top 40)"; cut -f1,2 "$W/hook-targets.txt" | sort | uniq -c | sort -rn | head -40
fi
echo "===== interp-hooks"
grep -h "\[interp-hooks\]" "$W/run.out" 2>/dev/null | awk '{ line = $0; sub(/^\[ *[0-9.]+\] /, "", line); if (!seen[line]++) print }' | head -60
if grep -q "\[sim\]" "$W/run.out" 2>/dev/null; then
    echo "===== gameplay test"
    grep -h "\[sim\]" "$W/run.out"
fi
grep -vE '\[sim\]|^\[ *[0-9.]+\] ([0-9.]+% - |.*[0-9]+%$|\[interp-hooks\] summary)' "$W/run.out" 2>/dev/null > "$W/console.txt"
echo "===== console without progress lines ($(wc -l < "$W/console.txt") lines; first 120, last 120)"
head -120 "$W/console.txt"
echo "..."
tail -n +121 "$W/console.txt" | tail -120
f="$W/tml/tModLoader-Logs/server.log"
if [ -f "$f" ]; then
    echo "===== server.log ($(wc -l < "$f") lines): kinds of exceptions"
    grep -oE "^[A-Za-z.]+Exception: .{0,160}" "$f" | sort | uniq -c | sort -rn | head -30
    n=$(grep -nE "Exception: " "$f" | grep -v DllNotFound | head -1 | cut -d: -f1)
    if [ -n "$n" ]; then echo "--- first exception, full trace"; sed -n "$((n>3?n-3:1)),$((n+45))p" "$f"; fi
    echo "--- last 40 lines"
    tail -40 "$f"
fi
exit 0
