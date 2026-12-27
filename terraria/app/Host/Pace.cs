// How fast the game runs, for console.txt: a line every ten seconds while playing.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

public static class Pace
{
    private static long update, draw, since, last;
    private static double updating, drawing, worst;
    private static int frames, updates, collections;

    // The JIT's region (native/jit.m), 0 MB large without JIT.
    [DllImport("libcoreclr")] private static extern void mono_sv_get_jit_arena_stats(out nint used, out nint total, out nint pieces);
    private static string Engine()
    {
        mono_sv_get_jit_arena_stats(out nint used, out nint total, out _);
        return total == 0 ? "interpreter" : $"JIT, {used / 1048576.0:0.0} of {total / 1048576} MB";
    }

    private static double Ms(long from) => Stopwatch.GetElapsedTime(from).TotalMilliseconds;

    public static void UpdateBegins() => update = Stopwatch.GetTimestamp();
    public static void UpdateEnds() { updating += Ms(update); updates++; }
    public static void DrawBegins()
    {
        draw = Stopwatch.GetTimestamp();
        if (last != 0)
            worst = Math.Max(worst, Ms(last));
        last = draw;
        frames++;
        if (since != 0 && Ms(since) < 10000)
            return;
        if (since != 0)
            Console.WriteLine($"[host] {frames / Ms(since) * 1000:0} frames a second, slowest {worst:0} ms; {drawing / frames:0.0} ms to draw one, " +
                $"{updating / Math.Max(updates, 1):0.0} ms for each of {updates} updates; {GC.CollectionCount(1) - collections} cleanups; {Engine()}");
        (since, frames, updates, updating, drawing, worst, collections) = (draw, 0, 0, 0, 0, 0, GC.CollectionCount(1));
    }
    public static void DrawEnds() => drawing += Ms(draw);
}
