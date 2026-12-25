// Checks, on the device itself, everything the Terraria port relies on: precompiled and
// interpreted code calling each other, MonoMod hooks, a mod loaded from memory, threads and
// memory cleanup, and speed. Contains no game code. One line per check goes to the log file named
// in PHONETEST_LOG, which the app shows on screen; the same program runs on the test machines.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MiniGame;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;

namespace PhoneTest;

public static class EntryPoint
{
    [UnmanagedCallersOnly]
    public static int Run() => Checks.RunAll();

    public static int Main() => Checks.RunAll();
}

internal sealed class ModContext : AssemblyLoadContext
{
    public ModContext(string name) : base(name, isCollectible: true) { }
    protected override Assembly? Load(AssemblyName name) => null; // the game and MonoMod are shared
}

internal static class Checks
{
    private static StreamWriter? log;
    private static int passed, failed;

    private static void Say(string line)
    {
        lock (typeof(Checks))
        {
            if (log == null)
                Console.WriteLine(line);
            log?.WriteLine(line);
        }
    }

    private static void Check(string name, Func<string> test)
    {
        Say($"[....] {name}");
        try
        {
            string detail = test();
            passed++;
            Say($"[PASS] {name}{(detail.Length > 0 ? ": " + detail : "")}");
        }
        catch (Exception e)
        {
            failed++;
            Say($"[FAIL] {name}: {e}");
        }
    }

    private static void Expect(bool ok, string what)
    {
        if (!ok)
            throw new Exception("expected " + what);
    }

    private static void Same<T>(T actual, T expected, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            throw new Exception(FormattableString.Invariant($"{what}: got {actual}, expected {expected}"));
    }

    private static string Ms(double ms) => FormattableString.Invariant($"{ms:F1} ms");

    public static int RunAll()
    {
        string? path = Environment.GetEnvironmentVariable("PHONETEST_LOG");
        if (path != null)
            log = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Say("[FAIL] unhandled: " + e.ExceptionObject);

        Say($".NET {Environment.Version}, {RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} cores");
        bool canCompile = RuntimeFeature.IsDynamicCodeCompiled;
        Say("makes machine code while running: " + (canCompile ? "yes" : "no (as on every iPhone)"));

        Check("Precompiled code is fast", Speed);
        Check("Slow code calls fast code, many ways", InterpretedCallsPrecompiled);
        Check("Errors cross between the two", Errors);
        Check("Library code", Libraries);
        Check("Hook system starts", () => { StartupHook.Initialize(); return ""; });
        Check("Hook runs when the game calls", SimpleHook);
        Check("Hook with many kinds of arguments", MixedHook);
        if (Environment.GetEnvironmentVariable("PHONETEST_CRASH") == "1")
            Check("Crash on purpose", () => { Environment.FailFast("crash on purpose"); return ""; });
        Check("Code edit (IL hook)", CodeEdit);
        Check("Three hooks and an edit on one method", Stacked);
        Check("Mod loaded from memory", LoadMod);
        Check("Threads, hooks and memory cleanup", Stress);
        Check("Game-like frames", Frames);

        Say(failed == 0 ? $"RESULT: ALL {passed} CHECKS PASSED" : $"RESULT: {failed} FAILED, {passed} passed");
        log?.Flush();
        return failed;
    }

    private static TileCell[] Tiles(int width, int height)
    {
        var tiles = new TileCell[width * height];
        uint seed = 1234;
        for (int i = 0; i < tiles.Length; i++)
        {
            seed = seed * 1664525 + 1013904223;
            tiles[i].Type = (ushort)((seed >> 16) % 7);
        }
        return tiles;
    }

    private static string Speed()
    {
        const int w = 1000, h = 600;
        World.TileLoop(Tiles(50, 50), 50, 50, 1);
        World.TileLoopInterpreted(Tiles(50, 50), 50, 50, 1);
        var clock = Stopwatch.StartNew();
        long fast = World.TileLoop(Tiles(w, h), w, h, 40);
        double fastMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        long slow = World.TileLoopInterpreted(Tiles(w, h), w, h, 4);
        double slowMs = clock.Elapsed.TotalMilliseconds * 10;
        long fast4 = World.TileLoop(Tiles(w, h), w, h, 4);
        Same(fast4, slow, "same result both ways");
        if (!RuntimeFeature.IsDynamicCodeCompiled)
            Expect(slowMs > fastMs * 2, $"precompiled code to be much faster (precompiled {Ms(fastMs)}, interpreted {Ms(slowMs)})");
        return $"precompiled {Ms(fastMs)}, interpreted {Ms(slowMs)}, checksum {fast}";
    }

    [MethodImpl(Flags.Hookable)]
    private static string InterpretedCallsPrecompiled()
    {
        int n = 0;
        for (int round = 0; round < 50; round++)
        {
            Same(Shapes.I(1), 2, "int"); n++;
            Same(Shapes.L(1L << 40, 2), (1L << 40) + 2, "long"); n++;
            Same(Shapes.F(1.5f, 2.25), 3.75f, "float"); n++;
            Same(Shapes.D(1.5, 2.5f, 3), 7.0, "double"); n++;
            Same(Shapes.B(true, 200, -5), true, "bool"); n++;
            Same(Shapes.S(-5, 7, 'a'), (short)99, "short"); n++;
            Same(Shapes.V(new Vec2(1, 2), 3).Y, 6f, "small struct"); n++;
            Same(Shapes.R(new Box { X = 1, Height = 2 }, 5).Height, 7, "medium struct"); n++;
            Big big = Shapes.G(new Big { A = 1, B = 9, D = 1, E = "kept" }, new Vec2(4, 0), new Box { Width = 10 });
            Same(big.A + big.D + big.B, 25.0, "big struct"); Same((string)big.E!, "kept", "reference in a struct"); n++;
            Same(Shapes.H(new Hit { Damage = 4, From = new Vec2(1, 8) }).From.Y, 8f, "nested struct"); n++;
            int a = 1; var v = new Vec2(1, 1);
            Shapes.Ref(ref a, ref v, out Big made); Same(made.A + a + v.X, 6.0, "ref and out"); n++;
            Same(Shapes.Pick(false, new Vec2(1, 1), new Vec2(2, 2)).X, 2f, "generic over a struct"); n++;
            Same(Shapes.Pick(true, "a", "b"), "a", "generic over a class"); n++;
            Same(Shapes.Count(new List<int> { 1, 2, 3 }, x => x > 1), 2, "callback"); n++;
            Same(Shapes.Count(new List<Vec2> { new(1, 0), new(5, 0) }, x => x.X > 2), 1, "callback with a struct"); n++;
            Same(Shapes.Move((at, by) => at * by, new Vec2(2, 3), 2).Y, 6f, "callback returning a struct"); n++;
            Same(Shapes.Sum(new[] { 1, 2, 3 }), 6, "span"); n++;
            Same(Shapes.Maybe(3), (int?)4, "nullable"); n++;
            Same(Shapes.Pair((1, "x")), (2, "x!"), "tuple"); n++;
            Same(Shapes.Many(1, 2, 3, 4, new Vec2(5, 6), 7, 8, 9, 10, new Vec2(11, 12), 13, 14, 15, true), 121.0, "14 arguments"); n++;
            IShape shape = new Square { Side = 3 }; Same(shape.Area(2), 18.0, "interface"); n++;
        }
        return $"{n} calls, 21 kinds";
    }

    private static string Errors()
    {
        int finallies = Shapes.Finallies;
        for (int i = 0; i < 200; i++)
        {
            Same(Shapes.Catch(ThrowInterpreted), "from slow code", "thrown in slow code, caught in fast code");
            Same(CatchInterpreted(), "from fast code", "thrown in fast code, caught in slow code");
        }
        Same(Shapes.Finallies - finallies, 200, "finally blocks");
        object? nothing = null;
        try { nothing!.ToString(); Expect(false, "a null reference error"); } catch (NullReferenceException) { }
        return "";
    }

    [MethodImpl(Flags.Hookable)] private static void ThrowInterpreted() => throw new InvalidOperationException("from slow code");
    [MethodImpl(Flags.Hookable)] private static string CatchInterpreted()
    {
        try { Shapes.Throw("from fast code"); return "nothing"; }
        catch (InvalidOperationException e) { return e.Message; }
    }

    private static string Libraries()
    {
        var points = Enumerable.Range(0, 500).Select(i => new Vec2(i % 17, i)).ToList();
        Same(points.Where(p => p.X > 3).GroupBy(p => p.X).OrderByDescending(g => g.Key).First().Key, 16f, "LINQ over structs");
        Same(Regex.Replace("Calamity 2.2.4", @"\d+", m => m.Value + m.Value), "Calamity 22.22.44", "regular expressions");
        Expression<Func<int, int>> e = x => x * 3 + 1;
        Same(e.Compile()(5), 16, "compiled expression");
        Same(Task.Run(async () => { await Task.Delay(5); return await Task.FromResult(7); }).GetAwaiter().GetResult(), 7, "async");
        var d = new ConcurrentDictionary<(int, int), string>();
        Parallel.For(0, 200, i => d[(i, i * 2)] = i.ToString());
        Same(d[(50, 100)], "50", "parallel dictionary");
        Same((int)typeof(Shapes).GetMethod("I")!.Invoke(null, new object[] { 4 })!, 5, "reflection");
        return "";
    }

    private static string SimpleHook()
    {
        var world = new World();
        int runs = 0;
        using (new Hook(typeof(Player).GetMethod(nameof(Player.Update))!, (Action<Player, int> orig, Player self, int tick) => { runs++; orig(self, tick); }))
            for (int i = 0; i < 200; i++)
                world.Tick();
        Same(runs, 200, "hook runs"); Same(world.Player.Updates, 200, "original runs");
        for (int i = 0; i < 10; i++)
            world.Tick();
        Same(runs, 200, "hook runs after removing it"); Same(world.Player.Updates, 210, "original runs after that");
        return "200 of 200, and gone once removed";
    }

    private delegate double OrigMixed(Player self, ref int count, out float half, Vec2 at, long big, double scale, Hit hit, string name, float a, float b, float c, short s, byte t);
    private delegate double HookMixed(OrigMixed orig, Player self, ref int count, out float half, Vec2 at, long big, double scale, Hit hit, string name, float a, float b, float c, short s, byte t);
    private delegate Big OrigBig(Player self, Big from, int add);
    private delegate Big HookBig(OrigBig orig, Player self, Big from, int add);

    private static string MixedHook()
    {
        var player = new Player();
        int count = 0;
        double plain = player.CallMixed(ref count, out float half);
        Same(plain, 1 + 20 + 100 + 0.5 + 7 + 1.5 + 4 + 6 + 9, "without a hook"); Same(half, 0.5f, "out value");
        using (new Hook(typeof(Player).GetMethod(nameof(Player.Mixed))!, new HookMixed(
            (OrigMixed orig, Player self, ref int c, out float h, Vec2 at, long big, double scale, Hit hit, string name, float a, float b, float cc, short s, byte t) =>
            { hit.Damage += 1000; at.X += 5; return orig(self, ref c, out h, at, big, scale, hit, name + "+", a, b, cc, s, t); })))
            Same(player.CallMixed(ref count, out half), plain + 1006, "with a hook");
        Same(count, 2, "ref value"); Same(half, 1f, "out value through the hook");
        using (new Hook(typeof(Player).GetMethod(nameof(Player.MakeBig))!, new HookBig((orig, self, from, add) => { Big b = orig(self, from, add * 10); b.B = -b.B; return b; })))
        {
            Big big = player.CallMakeBig(2);
            Same(big.A, 21L, "big struct through a hook"); Same(big.B, -22.0, "changed by the hook"); Expect(ReferenceEquals(big.E, player), "the reference to survive");
        }
        return "";
    }

    private static string CodeEdit()
    {
        var player = new Player();
        Same(player.CallHurt(10, true), 80, "critical hit before the edit");
        using (new ILHook(typeof(Player).GetMethod(nameof(Player.Hurt))!, il =>
        {
            var c = new ILCursor(il);
            c.GotoNext(MoveType.Before, i => i.MatchLdcI4(2));
            c.Remove();
            c.Emit(OpCodes.Ldc_I4_5);
        }))
            Same(player.CallHurt(10, true), 30, "critical hit with the edit");
        Same(player.CallHurt(10, false), 20, "after removing the edit");
        return "";
    }

    private static string Stacked()
    {
        var player = new Player();
        MethodInfo hurt = typeof(Player).GetMethod(nameof(Player.Hurt))!;
        var order = new List<int>();
        Hook Make(int id) => new(hurt, (Func<Player, int, bool, int> orig, Player self, int damage, bool crit) => { order.Add(id); return orig(self, damage + id, crit); });
        using Hook one = Make(1), two = Make(2), three = Make(3);
        using var edit = new ILHook(hurt, il => { var c = new ILCursor(il); c.GotoNext(i => i.MatchLdcI4(2)); c.Remove(); c.Emit(OpCodes.Ldc_I4_3); });
        Same(player.CallHurt(1, true), 100 - (1 + 1 + 2 + 3) * 3, "damage"); Same(order.Count, 3, "hooks run");
        two.Undo();
        order.Clear();
        player.Life = 100;
        Same(player.CallHurt(1, true), 100 - (1 + 1 + 3) * 3, "damage with one hook taken out"); Same(order.Count, 2, "hooks run");
        return "";
    }

    private static string LoadMod()
    {
        string file = Environment.GetEnvironmentVariable("PHONETEST_MOD") ?? Path.Combine(AppContext.BaseDirectory, "mods", "MiniMod.dll");
        var context = new ModContext("MiniMod");
        Assembly mod = context.LoadFromStream(new MemoryStream(File.ReadAllBytes(file)));
        Type type = mod.GetType("MiniMod.Mod", true)!;
        type.GetMethod("Load")!.Invoke(null, null);

        var world = new World();
        for (int i = 0; i < 5; i++)
            world.Entities.Add((Entity)Activator.CreateInstance(mod.GetType("MiniMod.ModEnemy", true)!)!);
        for (int i = 0; i < 100; i++)
            world.Tick();
        Same((int)type.GetField("PlayerUpdates")!.GetValue(null)!, 100, "the mod's hook runs");
        Same((int)mod.GetType("MiniMod.ModEnemy")!.GetField("Runs")!.GetValue(null)!, 500, "the mod's enemies run");
        MethodInfo ask = type.GetMethod("AskLate")!;
        ask.Invoke(null, new object[] { false });
        object late = Activator.CreateInstance(mod.GetType("MiniMod.Late", true)!)!;
        late.GetType().GetMethod("Other")!.Invoke(late, null);
        type.GetField("Tiles")!.SetValue(null, 5);
        Same((int)ask.Invoke(null, new object[] { true })!, 5, "a mod's start values are worked out at their first use");
        Same(world.Player.CallHurt(10, true), 70, "the mod's code edit");

        var crunch = type.GetMethod("Crunch")!.CreateDelegate<Func<TileCell[], int, long>>();
        TileCell[] tiles = Tiles(1000, 600);
        crunch(tiles, 1);
        var clock = Stopwatch.StartNew();
        crunch(tiles, 20);
        double modMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        World.TileLoopInterpreted(tiles, 1000, 600, 2);
        double slowMs = clock.Elapsed.TotalMilliseconds * 10;
        type.GetMethod("Unload")!.Invoke(null, null);
        world.Tick();
        Same((int)type.GetField("PlayerUpdates")!.GetValue(null)!, 100, "hook runs after unloading");
        bool fast = modMs * 2 < slowMs;
        if (Environment.GetEnvironmentVariable("PHONETEST_MOD_PRECOMPILED") == "1")
            Expect(fast, $"the mod's own code to be precompiled (it took {Ms(modMs)}, interpreted code {Ms(slowMs)})");
        return $"hooks, edit and enemies work; its own code is {(fast ? "precompiled" : "interpreted")} ({Ms(modMs)}, interpreted code {Ms(slowMs)})";
    }

    private static string Stress()
    {
        using var hook = new Hook(typeof(Player).GetMethod(nameof(Player.Update))!, (Action<Player, int> orig, Player self, int tick) => { _ = new byte[200]; orig(self, tick); });
        long ticks = 0;
        bool stop = false;
        Exception? error = null;
        var threads = Enumerable.Range(0, 4).Select(id => new Thread(() =>
        {
            try
            {
                var world = new World();
                for (int i = 0; i < 20; i++)
                    world.Entities.Add(i % 2 == 0 ? new Chaser { Position = new Vec2(i * 30, 5) } : new Orbiter());
                while (!Volatile.Read(ref stop))
                {
                    world.Tick();
                    var junk = new List<object>();
                    for (int i = 0; i < 40; i++)
                        junk.Add(i % 3 == 0 ? new string('x', i) : new Vec2(i, id));
                    if (junk.OfType<Vec2>().Count() != 26)
                        throw new Exception("lost objects");
                    Interlocked.Increment(ref ticks);
                }
                Same(world.Player.Updates, world.Ticks, "updates");
            }
            catch (Exception e) { error = e; }
        })).ToList();
        threads.ForEach(t => t.Start());
        int cleanups = 0;
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 4000; cleanups++)
        {
            GC.Collect(cleanups % 5 == 0 ? 1 : 0);
            Thread.Sleep(5);
        }
        Volatile.Write(ref stop, true);
        threads.ForEach(t => t.Join());
        if (error != null)
            throw error;
        return $"{ticks} rounds on 4 threads, {cleanups} forced cleanups";
    }

    private static string Frames()
    {
        var world = new World();
        for (int i = 0; i < 1000; i++)
            world.Entities.Add(i % 2 == 0 ? new Chaser { Position = new Vec2(i, i * 2) } : new Orbiter());
        using var hook = new Hook(typeof(Player).GetMethod(nameof(Player.Update))!, (Action<Player, int> orig, Player self, int tick) => orig(self, tick));
        var times = new List<double>();
        var clock = new Stopwatch();
        for (int i = 0; i < 600; i++)
        {
            clock.Restart();
            world.Tick();
            times.Add(clock.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        return FormattableString.Invariant($"1000 moving things: average {times.Average():F3} ms, worst {times[^1]:F2} ms per frame");
    }
}
