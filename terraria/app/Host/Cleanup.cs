// Keeps the app below the memory that iOS allows it. .NET clears unused objects when it finds the
// time, which is fine on a computer; iOS closes an app that passes its limit without a warning.
// Loading Calamity leaves about 800 MB of them behind, and .NET keeps another 600 MB of buffers that
// the pictures were unpacked in, up to 64 MB for each thread, in case somebody wants them again.
using System;
using System.Buffers;
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

public static class Cleanup
{
    private static FieldInfo? loading;
    private static bool wasLoading;
    private static int floor, rounds;
    private static long last;
    private static bool hurry, pictures = true;
    [DllImport("FNA3D")] private static extern void FNA3D_PictureIdle(int frames);

    /// <summary>Called a few times a second, also while mods load or a world is made (other threads
    /// do that). Clears when the mods have loaded, and twice more in the seconds after it, when the
    /// last of the loading lets go of another few hundred MB. After that when it gets tight and the
    /// game has grown by enough since the last time to be worth the short stop.</summary>
    /// <param name="used">What counts for the limit, in MB.</param>
    /// <param name="left">What iOS still allows, in MB; 0 where nobody knows.</param>
    public static void Check(int used, int left)
    {
        loading ??= Assembly.GetEntryAssembly()!.GetType("Terraria.ModLoader.ModLoader")!
            .GetField("isLoading", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        bool now = (bool)loading.GetValue(null)!;
        if (wasLoading && !now)
            rounds = 3;
        wasLoading = now;
        if (left <= 0)
            left = 3500 - used;
        if (floor == 0 || used < floor)
            floor = used;
        // Very tight: pictures that weren't drawn for three seconds leave the graphics chip, not only
        // those of the last two minutes (terraria/scripts/patch_fna3d.py).
        if (pictures && left < (hurry ? 800 : 450) != hurry)
            try
            {
                hurry = !hurry;
                FNA3D_PictureIdle(hurry ? 180 : 7200);
                Console.WriteLine($"[host] {left} MB left, pictures are put away {(hurry ? "sooner" : "as usual")}");
            }
            catch (TypeLoadException) { pictures = false; }     // no such function or library (in a test)
        bool loaded = rounds == 3 || (rounds > 0 && Environment.TickCount64 - last > 5000);
        // Loading grows fast and nobody minds a stop of a tenth of a second there.
        bool tight = now ? left < 2300 && used > floor + 200 && Environment.TickCount64 - last > 1000
                         : left < 1200 && used > floor + 250 && Environment.TickCount64 - last > 4000;
        if (!loaded && !tight)
            return;
        var time = Stopwatch.StartNew();
        int buffers = DropBuffers();
        GC.Collect();
        Console.WriteLine($"[host] memory cleanup{(loaded ? ", mods loaded" : "")}: {used} MB used, {left} MB left; took {time.ElapsedMilliseconds} ms, {buffers} MB of buffers dropped, {GC.GetTotalMemory(false) / 1048576} MB of objects stay");
        last = Environment.TickCount64;
        floor = 0;                                      // the next look says what is really in use
        if (loaded)
            rounds--;
    }

    /// <summary>Empties .NET's store of buffers for reuse, as .NET does itself on a computer that runs
    /// out of memory (SharedArrayPool.Trim); it never sees that here. Buffers in use aren't in it.</summary>
    /// <returns>Their size in MB.</returns>
    private static int DropBuffers()
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.NonPublic;
        long size = 0;
        try
        {
            object store = ArrayPool<byte>.Shared;
            if (store.GetType().GetField("_buckets", any)?.GetValue(store) is Array shared)
                Array.Clear(shared);
            if (store.GetType().GetField("_allTlsBuckets", any)?.GetValue(store) is IEnumerable threads)
                foreach (object pair in threads)
                    if (pair.GetType().GetProperty("Key")!.GetValue(pair) is Array own)
                    {
                        foreach (object? slot in own)
                            size += (slot?.GetType().GetField("Array")?.GetValue(slot) as Array)?.LongLength ?? 0;
                        Array.Clear(own);
                    }
        }
        catch (Exception e)
        {
            Console.WriteLine("[host] buffers stay: " + e.Message);
        }
        return (int)(size >> 20);
    }
}
