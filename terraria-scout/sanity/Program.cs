using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Shows which runtime is running and roughly how fast it runs plain game-style code.
Console.WriteLine($"runtime: {RuntimeInformation.FrameworkDescription}");
Console.WriteLine($"compiles code as it runs: {RuntimeFeature.IsDynamicCodeCompiled}");

var sw = Stopwatch.StartNew();
long acc = 0;
var tiles = new int[1000, 600];
for (int pass = 0; pass < 20; pass++)
    for (int x = 1; x < 999; x++)
        for (int y = 1; y < 599; y++)
        {
            int v = tiles[x - 1, y] + tiles[x + 1, y] + tiles[x, y - 1] + tiles[x, y + 1] + (x ^ y) + pass;
            tiles[x, y] = v & 1023;
            acc += v;
        }
Console.WriteLine($"tile loop: {sw.Elapsed.TotalMilliseconds:F0} ms (checksum {acc})");
