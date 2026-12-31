// Goes on from the main menu by itself: makes a character and a medium world, enters it, and plays
// for a while with a virtual controller, the way the iPhone app's touch buttons are meant to work
// (an SDL virtual game controller; FNA and Terraria treat it like a real one).
// Active with STANDIN_PLAY=1.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.IO;
using Terraria.ModLoader;

public static class AutoPlay
{
    public static readonly bool Wanted = Environment.GetEnvironmentVariable("STANDIN_PLAY") == "1";
    public static bool Started => stage > 0 || listOpen;
    private static int stage;
    private static double since;
    private static Task? worldTask;
    private static IntPtr pad;
    private static int failures;
    private static bool seaside;
    private static float startX, farthest, highest, startY;
    private static int startItem;

    private static double runUntil;
    private static int swings = -1, lastSwing;
    private static bool enemy, bagGiven;
    private static int finger, fingerFrames;
    private static double fingerSince;
    [DllImport("libcoreclr")] private static extern void app_test_touch(int x, int y, int down);
    [DllImport("libcoreclr")] private static extern void app_test_tap(int x, int y);
    [DllImport("libcoreclr")] private static extern void app_test_press(int button);

    // How dirt that has dirt on all sides is drawn: which part of its picture each block shows. The
    // middle ones are 1,1 2,1 and 3,1; others have an open side. And what the game offers for later use.
    private static void Frames(Action<string> say)
    {
        var count = new Dictionary<string, int>();
        bool Dirt(int x, int y) => Main.tile[x, y].HasTile && Main.tile[x, y].TileType == 0;
        int cx = Main.spawnTileX, cy = Main.spawnTileY;
        for (int x = cx - 150; x < cx + 150; x++)
            for (int y = cy; y < cy + 60; y++)
                if (Dirt(x, y) && Dirt(x - 1, y) && Dirt(x + 1, y) && Dirt(x, y - 1) && Dirt(x, y + 1))
                {
                    string f = $"{Main.tile[x, y].TileFrameX / 18},{Main.tile[x, y].TileFrameY / 18}";
                    count[f] = count.GetValueOrDefault(f) + 1;
                }
        say("[play] dirt inside dirt: " + string.Join("  ", count.OrderByDescending(p => p.Value).Take(8).Select(p => $"{p.Key} x{p.Value}")));
        Framing(say, cx, cy);
        Placing(say, cx, cy);
        Lists(say);
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        say("[play] settings: " + string.Join(", ", typeof(Main).GetFields(any).Where(f => f.Name.Contains("AutoReuse") || f.Name.Contains("GamepadDisable") || f.Name.Contains("ThickMouse")).Select(f => $"{f.Name}={f.GetValue(null)}")));
        say("[play] lock on: " + string.Join(", ", typeof(Terraria.GameInput.LockOnHelper).GetMembers(any).Where(m => m.MemberType != System.Reflection.MemberTypes.Method || !m.Name.StartsWith("get_")).Select(m => m.Name).Distinct()));
        say("[play] pad: " + string.Join("; ", PlayerInput.CurrentProfile.InputModes[InputMode.XBoxGamepad].KeyStatus.Where(k => k.Value.Count > 0).Select(k => k.Key + "=" + string.Join("+", k.Value))));
    }

    // Whether a block stays where it is put, in front of a wall of dirt.
    private static void Placing(Action<string> say, int cx, int cy)
    {
        int x = cx + 6, y = cy - 12;
        for (int i = x - 2; i <= x + 2; i++)
            for (int j = y - 2; j <= y + 2; j++) { WorldGen.KillTile(i, j, noItem: true); WorldGen.KillWall(i, j); WorldGen.PlaceWall(i, j, WallID.Dirt, true); }
        string result = "";
        foreach (ushort type in new[] { TileID.Dirt, TileID.WoodBlock, TileID.Stone })
        {
            bool placed = WorldGen.PlaceTile(x, y, type, true);
            WorldGen.SquareTileFrame(x, y);
            Tile t = Main.tile[x, y];
            result += $"  {TileID.Search.GetName(type)}: placed {placed}, still there {t.HasTile}, picture {t.TileFrameX},{t.TileFrameY}";
            WorldGen.KillTile(x, y, noItem: true);
        }
        say("[play] in front of a dirt wall:" + result);
    }

    // Mods' lists of blocks, things and so on. A number of their own that they asked for before it existed
    // is 0, so several zeros between other numbers mean that the list was filled in too early.
    private static void Lists(Action<string> say)
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        int looked = 0; var wrong = new List<string>();
        foreach (Mod mod in ModLoader.Mods)
        {
            if (mod.Name == "ModLoader") continue;
            Type[] types; try { types = mod.Code.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; }
            foreach (Type type in types)
            {
                if (type.ContainsGenericParameters) continue;
                foreach (var f in type.GetFields(any))
                {
                    if (f.IsLiteral || !typeof(System.Collections.IEnumerable).IsAssignableFrom(f.FieldType) || f.FieldType == typeof(string)) continue;
                    try
                    {
                        long[] all = f.GetValue(null) switch
                        {
                            int[] v => Array.ConvertAll(v, n => (long)n), ushort[] v => Array.ConvertAll(v, n => (long)n), short[] v => Array.ConvertAll(v, n => (long)n),
                            List<int> v => v.Select(n => (long)n).ToArray(), List<ushort> v => v.Select(n => (long)n).ToArray(), HashSet<int> v => v.Select(n => (long)n).ToArray(), HashSet<ushort> v => v.Select(n => (long)n).ToArray(),
                            _ => Array.Empty<long>()
                        };
                        if (all.Length is < 3 or > 1000) continue;
                        looked++;
                        int zeros = all.Count(n => n == 0);
                        if (zeros >= 2 && zeros < all.Length) wrong.Add($"{type.Name}.{f.Name} {zeros} of {all.Length}");
                    }
                    catch (Exception) { }
                }
            }
        }
        say($"[play] lists of the mods: {looked}, with several zeros: {wrong.Count}" + string.Concat(wrong.Take(14).Select(w => "; " + w)));
    }

    // The same for the most common blocks, before and after asking the game to work the picture out again.
    private static void Framing(Action<string> say, int cx, int cy)
    {
        string At(int x, int y) { Tile t = Main.tile[x, y]; return $"{t.TileFrameX},{t.TileFrameY} (number {t.TileFrameNumber})"; }
        var never = new Dictionary<int, int>(); var all = new Dictionary<int, int>(); var one = new Dictionary<int, (int, int)>();
        for (int x = cx - 300; x < cx + 300; x++)
            for (int y = 50; y < Main.maxTilesY - 50; y++)
            {
                Tile t = Main.tile[x, y];
                if (!t.HasTile || Main.tileFrameImportant[t.TileType]) continue;
                all[t.TileType] = all.GetValueOrDefault(t.TileType) + 1;
                if (t.TileFrameX >= 0) continue;
                never[t.TileType] = never.GetValueOrDefault(t.TileType) + 1;
                one[t.TileType] = (x, y);
            }
        say("[play] blocks whose picture was never chosen: " + (never.Count == 0 ? "none" : string.Join(", ", never.OrderByDescending(p => p.Value).Take(12).Select(p => $"{TileID.Search.GetName(p.Key)} {p.Value} of {all[p.Key]}"))));
        foreach (var (type, (x, y)) in one.OrderByDescending(p => never[p.Key]).Take(4).Select(p => (p.Key, p.Value)))
        {
            string before = At(x, y), wrong = "";
            try { WorldGen.TileFrame(x, y, true); } catch (Exception e) { wrong = ", " + e; }
            string once = At(x, y);
            try { WorldGen.SquareTileFrame(x, y); } catch (Exception e) { wrong += ", " + e; }
            say($"[play] {TileID.Search.GetName(type)} at {x},{y}: {before}, then {once}, then {At(x, y)}; skip {WorldGen.SkipFramingBecauseOfGen}, solid {Main.tileSolid[type]}, dirt {TileID.Sets.Dirt[type]}, merges with dirt {Main.tileMergeDirt[type]}{wrong}");
        }
    }

    // With the JIT: how much of its region is in use (native/jit.m).
    [DllImport("libcoreclr")] private static extern void mono_sv_get_jit_arena_stats(out nint used, out nint total, out nint chunks);
    private static void Engine(Action<string> say)
    {
        if (Type.GetType("Mono.RuntimeStructs") == null) return;            // normal .NET
        mono_sv_get_jit_arena_stats(out nint used, out nint total, out nint chunks);
        say(total == 0 ? "[play] engine: precompiled code + interpreter" : $"[play] engine: JIT, {used / 1048576.0:0.0} of {total / 1048576} MB in use, {chunks} pieces");
    }

    // The game keeps a painted copy of the picture of each kind of block it has drawn. How many are
    // there, how large, and how many are "painted" with no paint at all?
    private static void Paint(Action<string> say)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        object paint = Main.instance.TilePaintSystem;
        foreach (FieldInfo f in paint.GetType().GetFields(any))
        {
            if (f.GetValue(paint) is not System.Collections.IDictionary all || all.Count == 0) continue;
            int plain = 0; double size = 0, plainSize = 0;
            foreach (object holder in all.Values)
            {
                object? key = holder.GetType().GetField("Key", any)?.GetValue(holder);
                bool none = key?.GetType().GetField("PaintColor", any)?.GetValue(key) is int and 0;
                double mb = holder.GetType().GetProperty("Target", any)?.GetValue(holder) is Microsoft.Xna.Framework.Graphics.Texture2D t ? t.Width * t.Height * 4 / 1048576.0
                    : holder.GetType().GetField("Target", any)?.GetValue(holder) is Microsoft.Xna.Framework.Graphics.Texture2D u ? u.Width * u.Height * 4 / 1048576.0 : 0;
                size += mb;
                if (none) { plain++; plainSize += mb; }
            }
            say($"[play] painted pictures, {f.Name}: {all.Count} with {size:0.0} MB, {plain} of them without paint with {plainSize:0.0} MB");
        }
    }

    // How long the parts of drawing take that run for every tile and that Calamity changes.
    private static void Speed(Action<string> say)
    {
        int x0 = (int)(Main.LocalPlayer.Center.X / 16) - 80, y0 = (int)(Main.LocalPlayer.Center.Y / 16) - 52;
        double Time(int times, Action a)
        {
            a();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < times; i++) a();
            return watch.Elapsed.TotalMilliseconds / times;
        }
        // The short cleanups of .NET, which happen all the time while playing.
        double small = 0; object?[] keep = new object?[2000];
        for (int i = 0; i < 6; i++)
        {
            for (int j = 0; j < 40000; j++) keep[j % keep.Length] = new byte[64];
            var watch = System.Diagnostics.Stopwatch.StartNew();
            GC.Collect(0);
            small += watch.Elapsed.TotalMilliseconds / 6;
        }
        Engine(say);
        say($"[play] a short cleanup takes {small:0.0} ms; {GC.CollectionCount(0)} so far, {GC.CollectionCount(1)} long ones; {Main.instance.TargetElapsedTime.TotalMilliseconds:0.0} ms a step");
        var light = new Terraria.Graphics.Light.TileLightScanner();
        double a = Time(5, () =>
        {
            for (int x = x0; x < x0 + 160; x++)
                for (int y = y0; y < y0 + 105; y++)
                    light.GetTileLight(x, y, out Microsoft.Xna.Framework.Vector3 _);
        });
        double b = Time(20, () => Terraria.GameContent.Liquid.LiquidRenderer.Instance.PrepareDraw(new Microsoft.Xna.Framework.Rectangle(x0 + 28, y0 + 26, 104, 52)));
        double c = Time(5, () => { for (int i = 0; i < 1000; i++) Collision.TileCollision(Main.LocalPlayer.position, new Microsoft.Xna.Framework.Vector2(1, 1), 20, 42); });
        // The same screen with the lower half full of water, at the ocean.
        int sea = 60; while (sea < Main.maxTilesY - 100 && Main.tile[60, sea].LiquidAmount == 0) sea++;
        var ocean = new Microsoft.Xna.Framework.Rectangle(45, sea - 26, 104, 52);
        int wet = 0;
        for (int x = ocean.Left; x < ocean.Right; x++) for (int y = ocean.Top; y < ocean.Bottom; y++) if (Main.tile[x, y].LiquidAmount > 0) wet++;
        double d = Time(20, () => Terraria.GameContent.Liquid.LiquidRenderer.Instance.PrepareDraw(ocean));
        say($"[play] speed: light of 16800 tiles {a:0.0} ms, water of one screen {b:0.0} ms, at the ocean {d:0.0} ms ({wet} tiles of water), 1000 collisions {c:0.0} ms");
    }

    [DllImport("SDL2")] private static extern int SDL_JoystickAttachVirtual(int type, int axes, int buttons, int hats);
    [DllImport("SDL2")] private static extern int SDL_NumJoysticks();
    [DllImport("SDL2")] private static extern int SDL_JoystickIsVirtual(int index);
    [DllImport("SDL2")] private static extern IntPtr SDL_JoystickOpen(int index);
    [DllImport("SDL2")] private static extern int SDL_JoystickSetVirtualAxis(IntPtr joystick, int axis, short value);
    [DllImport("SDL2")] private static extern int SDL_JoystickSetVirtualButton(IntPtr joystick, int button, byte value);
    [DllImport("SDL2")] private static extern int SDL_IsGameController(int index);
    [DllImport("SDL2")] private static extern void SDL_WarpMouseInWindow(IntPtr window, int x, int y);
    private static float mapScale;
    private static int Shift() => (int)Main.UIScaleMatrix.M41;

    private static void Next(double now) { stage++; since = now; }

    // Before anything else: tModLoader's list of mods, long enough for a picture. With
    // STANDIN_LATE_MODS=1 the mods are then switched on there, as a player can, instead of at the start.
    private static bool listDone, listOpen;
    private static bool Mods(Action<string> say)
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        if (listDone)
            return listOpen;
        listDone = listOpen = true;
        Main.menuMode = 10000;                                   // Interface.modsMenuID
        Task.Delay(12000).ContinueWith(_ => Main.QueueMainThreadAction(() =>
        {
            listOpen = false;
            if (Environment.GetEnvironmentVariable("STANDIN_LATE_MODS") != "1")
            {
                Main.menuMode = 0;
                return;
            }
            say("[play] switching the mods on in the game");
            var enable = typeof(ModLoader).GetMethod("EnableMod", hidden)!;
            foreach (string mod in new[] { "CalamityModMusic", "CalamityMod", "MoreAccessories" })
                enable.Invoke(null, new object[] { mod });
            typeof(ModLoader).GetMethod("Reload", hidden, Type.EmptyTypes)!.Invoke(null, null);
        }));
        return true;
    }

    public static void Frame(double now, Action<string> say)
    {
        try
        {
            Step(now, say);
        }
        catch (Exception e)
        {
            say("[play] stopped: " + e.ToString().Replace("\n", " | "));
            stage = 99;
        }
    }

    private static void Step(double now, Action<string> say)
    {
        double t = now - since;
        if (stage is >= 9 and < 90 && !Main.gameMenu)
            Main.LocalPlayer.statLife = Main.LocalPlayer.statLifeMax2;   // enemies don't matter here
        switch (stage)
        {
            case 0:
                if (Main.menuMode != 0 || Main.showSplash || !Main.gameMenu) { since = now; return; }
                if (t < 5) return;
                if (Mods(say)) { since = now; return; }
                Main.LoadPlayers();
                if (Main.PlayerList.Count == 0)
                {
                    var player = new Player { name = "Tester" };
                    player.inventory[0].SetDefaults(Terraria.ID.ItemID.CopperPickaxe);
                    player.inventory[1].SetDefaults(Terraria.ID.ItemID.CopperBroadsword);
                    PlayerFileData.CreateAndSave(player);
                    Main.LoadPlayers();
                }
                Main.SelectPlayer(Main.PlayerList[0]);
                say($"[play] character made: {Main.PlayerList[0].Name}");
                Next(now);
                return;
            case 1:
                if (t < 3) return;
                if (Worlds(now, say)) return;
                Main.LoadWorlds();
                if (Main.WorldList.Count > 0) { stage = 3; since = now; return; }
                bool small = Environment.GetEnvironmentVariable("STANDIN_WORLD") == "small";
                Main.maxTilesX = small ? 4200 : 6400;
                Main.maxTilesY = small ? 1200 : 1800;
                Main.worldName = "Test";
                Main.GameMode = 0;
                Main.ActiveWorldFileData = WorldFile.CreateMetadata("Test", false, 0);
                Main.ActiveWorldFileData.SetSeed((int.Parse(Environment.GetEnvironmentVariable("STANDIN_SEED") ?? "1234") + failures).ToString());
                Main.menuMode = 10;
                worldTask = WorldGen.CreateNewWorld();
                say($"[play] making a {(small ? "small" : "medium")} world");
                Next(now);
                return;
            case 2:
                if (!worldTask!.IsCompleted) return;
                if (worldTask.IsFaulted) throw worldTask.Exception!;
                Main.LoadWorlds();
                if (Main.WorldList.Count == 0 && ++failures < 4)
                {
                    // Calamity gives up on some seeds, on any computer. Once more, as a player would.
                    say($"[play] no world after {t:0} s, trying another seed");
                    stage = 1; since = now;
                    return;
                }
                say($"[play] world made in {t:0} s");
                Engine(say);
                Next(now);
                return;
            case 3:
                if (t < 2) return;
                Main.WorldList[0].SetAsActive();
                Main.menuMode = 10;
                WorldGen.playWorld();
                say("[play] entering the world");
                Next(now);
                return;
            case 4:
                if (Main.gameMenu) return;
                say($"[play] in the world after {t:0} s");
                // In the iPhone app, the controller its touch buttons use; else a new one (6 axes, 15 buttons).
                int index = -1;
                for (int i = 0; i < SDL_NumJoysticks(); i++)
                    if (SDL_JoystickIsVirtual(i) == 1) index = i;
                if (index < 0) index = SDL_JoystickAttachVirtual(1, 6, 15, 0);
                if (index < 0) throw new InvalidOperationException("no virtual controller");
                pad = SDL_JoystickOpen(index);
                Axis(4, -1); Axis(5, -1);                               // triggers released
                say($"[play] virtual controller {index}, usable: {SDL_IsGameController(index)}");
                People(say);
                say("[play] buttons: " + string.Join(", ", PlayerInput.CurrentProfile.InputModes[InputMode.XBoxGamepad].KeyStatus
                    .Where(k => k.Value.Count > 0).Select(k => $"{k.Key}={string.Join("+", k.Value)}")));
                say("[play] quick potions: " + string.Join(", ", new[] { "QuickHeal", "QuickMana", "QuickBuff" }
                    .Select(n => $"{n} {(typeof(Player).GetMethod(n, Type.EmptyTypes) != null ? "there" : "MISSING")}")));
                Next(now);
                return;
            case 5:
                if (t < 8) return;                                      // let the player land
                if (Environment.GetEnvironmentVariable("STANDIN_AIM") == "1") { stage = 95; since = now; return; }
                Speed(say);
                Frames(say);
                if (int.TryParse(Environment.GetEnvironmentVariable("STANDIN_RUN"), out int seconds) && seconds > 0)
                {
                    if (Environment.GetEnvironmentVariable("STANDIN_CAVE") == "1")    // where most of the game is played
                    {
                        Player p = Main.LocalPlayer;
                        int cx = Main.maxTilesX / 2 + 400, cy = (int)Main.rockLayer + 150;
                        for (int x = cx - 60; x <= cx + 60; x++)            // a hall to run in, walls and all
                            for (int y = cy - 6; y <= cy; y++)
                            {
                                Tile hall = Main.tile[x, y];
                                hall.HasTile = false;
                            }
                        WorldGen.RangeFrame(cx - 62, cy - 8, cx + 62, cy + 2);
                        p.Teleport(new Microsoft.Xna.Framework.Vector2(cx * 16, cy * 16 - 60), 1);
                    }
                    say("[play] running");
                    runUntil = now + seconds;
                    stage = 97; since = now;
                    return;
                }
                startX = farthest = Main.LocalPlayer.position.X; startY = highest = Main.LocalPlayer.position.Y;
                startItem = Main.LocalPlayer.selectedItem;
                Axis(0, 1);                                             // left stick: right
                Next(now);
                return;
            case 6:
                Track();
                Axis(4, t % 2 > 1.5 ? 1 : -1);                          // left trigger now and then: jump
                if (t < 12) return;
                Axis(0, 0); Axis(4, -1);
                say($"[play] walked {(farthest - startX) / 16:0} blocks, jumped {(startY - highest) / 16:0.0} blocks high; controller seen by the game: {GamePad.GetState(0).IsConnected}");
                Axis(5, 1);                                             // right trigger: use the item in hand
                Next(now);
                return;
            case 7:
                if (Main.LocalPlayer.itemAnimation > 0) { say($"[play] uses {Main.LocalPlayer.HeldItem.Name}"); Axis(5, -1); Next(now); return; }
                if (t < 5) return;
                say($"[play] trigger did nothing, holding: {Main.LocalPlayer.HeldItem.Name}");
                Axis(5, -1);
                Next(now);
                return;
            case 8:
                if (t < 3) return;
                if (ModLoader.TryGetMod("CalamityMod", out Mod calamity) && calamity.TryFind("DesertScourgeHead", out ModNPC boss))
                {
                    Player p = Main.LocalPlayer;
                    p.statLifeMax = p.statLife = 500;
                    NPC.NewNPC(new Terraria.DataStructures.EntitySource_WorldEvent(), (int)p.Center.X + 400, (int)p.Center.Y - 300, boss.Type);
                    say("[play] Calamity's Desert Scourge appears");
                }
                Next(now);
                return;
            case 9:
                if (Main.LocalPlayer.statLife < 250) Main.LocalPlayer.statLife = 500;
                Axis(0, t % 6 < 3 ? 1 : -1);
                Axis(4, t % 2 > 1.5 ? 1 : -1);
                Axis(5, 1);
                if (t < 40) return;
                Axis(0, 0); Axis(4, -1); Axis(5, -1);
                say($"[play] enemies hit so far: {Main.LocalPlayer.statLife} of {Main.LocalPlayer.statLifeMax2} health left");
                Do(32);                                                 // the bag button
                Next(now);
                return;
            case 10:
                                // Points at the second slot, to see that the picture and the pointer agree.
                if (t > 3 && !OperatingSystem.IsIOS())
                    SDL_WarpMouseInWindow(Main.instance.Window.Handle, Shift() + 90 + (int)(t * 4) % 6, 42);
                if (t < 13) return;                                     // long enough for a picture
                say($"[play] inventory open: {Main.playerInventory}, pointing at: \"{Main.HoverItem.Name}\", shift {Shift()}");
                Do(32);
                Next(now);
                return;
            case 11:
                                if (t < 2) return;
                say($"[play] inventory closed: {!Main.playerInventory}");
                Main.LocalPlayer.statLife = 50;
                Main.LocalPlayer.inventory[5].SetDefaults(Terraria.ID.ItemID.LesserHealingPotion);
                Do(1);
                say($"[play] healing potion: 50 -> {Main.LocalPlayer.statLife}");
                Button(6, true);                                        // Start: the full map
                Next(now);
                return;
            case 12:
                if (t > 0.5) Button(6, false);
                if (t < 2) return;
                say($"[play] full map open: {Main.mapFullscreen}");
                mapScale = Main.mapFullscreenScale;
                Do(8, 2);                                               // the zoom button and two fingers
                Next(now);
                return;
            case 13:
                if (t < 12) return;
                say($"[play] map zoom {mapScale:0.0} -> {Main.mapFullscreenScale:0.0}");
                Button(6, true);
                Next(now);
                return;
            case 14:
                if (t > 0.5) Button(6, false);
                if (t < 2) return;
                say($"[play] full map closed: {!Main.mapFullscreen}");
                if (!seaside)
                {
                    seaside = true;
                    int s = 60; while (s < Main.maxTilesY - 100 && Main.tile[120, s].LiquidAmount == 0) s++;
                    Main.LocalPlayer.Teleport(new Microsoft.Xna.Framework.Vector2(120 * 16, s * 16 - 40), 1);
                    say("[play] at the ocean");
                    since = now + 25;                                   // long enough to see what a frame costs there
                    return;
                }
                People(say);
                Next(now);
                return;
            case 15:                                                    // holding on keeps a sword swinging
            {
                Player p = Main.LocalPlayer;
                if (swings < 0)
                {
                    swings = 0;
                    p.Teleport(new Microsoft.Xna.Framework.Vector2(Main.spawnTileX * 16, Main.spawnTileY * 16 - 48), 1);
                    p.inventory[0].SetDefaults(3507);                   // Copper Shortsword
                    p.selectedItem = 0;
                }
                if (t < 1) return;
                Axis(5, 1); Axis(2, 0.7f);
                KeepHitting(1);
                if (p.itemAnimation > lastSwing) swings++;
                lastSwing = p.itemAnimation;
                if (t < 5) return;
                Axis(5, -1); Axis(2, 0);
                KeepHitting(0);
                say($"[play] held for 4 s with {p.HeldItem.Name}: {swings} swings");
                Next(now);
                return;
            }
            case 16:                                                    // lock-on
                if (t < 0.5)
                {
                    foreach (NPC n in Main.npc) if (n.active && !n.townNPC) n.active = false;
                    return;
                }
                if (!enemy)
                {
                    enemy = true;
                    NPC.NewNPC(new Terraria.DataStructures.EntitySource_WorldEvent(), (int)Main.LocalPlayer.Center.X + 220, (int)Main.LocalPlayer.Center.Y - 20, 3);
                }
                Axis(0, t < 1 ? 0.5f : 0);
                Button(2, t > 1.2 && t < 1.5);
                if (t < 2) return;
                say($"[play] lock-on: {LockOnHelper.Enabled}, at {LockOnHelper.AimedTarget?.FullName ?? "nothing"}, pad in use: {PlayerInput.UsingGamepad}");
                Next(now);
                return;
            case 17:                                                    // a finger that rests on a bag, and one that taps
            {
                if (!OperatingSystem.IsIOS()) { Next(now); return; }
                Player p = Main.LocalPlayer;
                if (!bagGiven)
                {
                    bagGiven = true;
                    fingerSince = now;
                    p.inventory[10].SetDefaults(ModLoader.TryGetMod("CalamityMod", out Mod? m) && m.TryFind("StarterBag", out ModItem? bag) ? bag!.Type : 3093);
                    say($"[play] a {p.inventory[10].Name} in the bag");
                    if (!Main.playerInventory) Do(32);
                }
                // The first slot of the second row, and the first of all, in the window's own measure.
                double k = (double)Main.instance.Window.ClientBounds.Width / Main.graphics.GraphicsDevice.PresentationParameters.BackBufferWidth;
                int x = (int)((Shift() + 44) * k), second = (int)(91 * k), top = (int)(43 * k);
                // Each part takes some frames as well as some time: the simulated iPhone can be slow.
                // 0 waits, 1 rests, 2 waits, 3 taps, 4 waits
                (double, int)[] parts = { (1.5, 8), (1.1, 8), (0.9, 6), (0.1, 1), (0.9, 6) };
                app_test_touch(x, finger < 2 ? second : top, finger is 1 or 3 ? 1 : 0);
                fingerFrames++;
                if (finger == 1 && fingerFrames == 6)
                    say($"[play] under the finger: \"{Main.HoverItem.Name}\", pointer at {Main.mouseX},{Main.mouseY}, right button {Main.mouseRight}, touch at {x},{second}, {k:0.00}");
                if (now - fingerSince < parts[finger].Item1 || fingerFrames < parts[finger].Item2) return;
                (fingerSince, fingerFrames) = (now, 0);
                if (++finger == 3)
                    say($"[play] finger rested on it: {(p.inventory[10].IsAir ? "opened" : "still there: " + p.inventory[10].Name)}; the bag holds {p.inventory.Count(i => !i.IsAir)} kinds of things, held by the pointer: \"{Main.mouseItem.Name}\"");
                if (finger < 5) return;
                say($"[play] tapped on the first slot: the pointer holds \"{Main.mouseItem.Name}\"");
                app_test_touch(0, 0, -1);
                if (Main.playerInventory) Do(32);
                Next(now);
                return;
            }
            case 18:
                if (!nearDone)
                {
                    if (nearStep < 20) { if (Near(t, say)) return; nearStep = 20; since = now; return; }
                    if (nearStep < 21) { if (Ramp(t, say)) return; nearStep = 21; since = now; return; }
                    if (nearStep < 22) { if (Buttons(t, say)) return; nearStep = 22; since = now; return; }
                    if (OperatingSystem.IsIOS() && nearStep < 23) { if (Glass(t, say)) return; nearStep = 23; since = now; return; }
                    if (OperatingSystem.IsIOS() && nearStep < 24) { if (Bag(t, say)) return; nearStep = 24; since = now; return; }
                    if (OperatingSystem.IsIOS() && Controller(t, say)) return;
                    nearDone = true; since = now;
                    return;
                }
                if (OperatingSystem.IsIOS() && Stick(t, say)) return;
                if (Environment.GetEnvironmentVariable("STANDIN_SOAK") != "1")
                    { Engine(say); say("[play] finished"); }
                else
                    stage = 19;
                Next(now);
                return;
            case 95:                                                    // where the right stick aims
                if (Aim(t, say)) return;
                { Engine(say); say("[play] finished"); }
                stage = 98;
                return;
            case 97:                                                    // up and down the country, to measure
                Axis(0, t % 12 < 6 ? 1 : -1); Axis(4, t % 1.5 > 1 ? 1 : -1);
                Main.dayTime = true; Main.time = 20000;
                if (Environment.GetEnvironmentVariable("STANDIN_FIGHT") == "1") Fight(t, say);
                if (now < runUntil) return;
                Axis(0, 0); Axis(4, -1);
                Paint(say);
                Speed(say);
                { Engine(say); say("[play] finished"); }
                stage = 98;
                return;
            default:
                if (stage >= 20 && stage < 30) Tour(now, t, say);
                return;
        }
    }

    // STANDIN_AIM=1: holds the right stick right, left, up to the left and down with a sword, a bow, a
    // gun, a pickaxe and a block in hand, with smart cursor off and on, and tells where the pointer is
    // from the player, which way the player faces and what is chosen.
    private static readonly (int Item, int Ammo)[] aimed = { (3507, 0), (4, 0), (39, 40), (98, 97), (3509, 0), (2, 0) };
    private static readonly (string Name, float X, float Y, float Walk)[] ways = { ("right", 0.9f, 0, 0), ("left", -0.9f, 0, 0), ("right, walking left", 0.9f, 0, -0.6f), ("left, walking right", -0.9f, 0, 0.6f), ("down", 0, 0.9f, 0), ("let go", 0, 0, 0) };
    private static int aimStep = -1, aimLook;
    private static double aimSince;
    private static string aimLine = "";
    private static bool Aim(double t, Action<string> say)
    {
        const BindingFlags any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        string Named(Type type, params string[] parts) => string.Join(", ",
            type.GetFields(any).Where(f => parts.Any(p => f.Name.Contains(p)) && (f.FieldType.IsPrimitive || f.FieldType.IsValueType)).Select(f => $"{f.Name}={f.GetValue(null)}")
            .Concat(type.GetProperties(any).Where(f => parts.Any(p => f.Name.Contains(p)) && f.GetIndexParameters().Length == 0).Select(f => $"{f.Name}()={f.GetValue(null)}")));
        Player p = Main.LocalPlayer;
        p.immune = true; p.immuneTime = 60; p.statLife = p.statLifeMax2;
        Main.dayTime = true; Main.time = 20000;
        int perItem = ways.Length;
        if (aimStep < 0)
        {
            say("[play] aim, Main: " + Named(typeof(Main), "SmartCursor", "GamepadCursor"));
            say("[play] aim, PlayerInput: " + Named(typeof(PlayerInput), "Gamepad", "mart", "Cursor"));
            aimStep = 0; aimSince = t; aimLook = 0;
        }
        int round = aimStep / (perItem * aimed.Length), item = aimStep / perItem % aimed.Length, way = aimStep % perItem;
        if (round > 1)
            return false;
        double since = t - aimSince;
        if (way == 0 && aimLook == 0 && aimLine == "")
        {
            if (item == 0)
            {
                Button(7, round == 1);                                  // the left stick pressed: smart cursor
                if (since < 0.5) return true;
                Button(7, false);
                if (since < 1) return true;
                aimSince = t; since = 0;
                say($"[play] aim, round {round + 1}: " + Named(typeof(Main), "SmartCursor", "GamepadCursor"));
            }
            p.inventory[0].SetDefaults(aimed[item].Item); p.inventory[0].stack = Math.Min(p.inventory[0].maxStack, 500);
            if (aimed[item].Ammo > 0) { p.inventory[54].SetDefaults(aimed[item].Ammo); p.inventory[54].stack = 999; }
            p.selectedItem = 0;
        }
        (string name, float x, float y, float walk) = ways[way];
        Axis(0, walk); Axis(2, x); Axis(3, y); Axis(5, name == "let go" ? -1 : 1);
        KeepHitting(name == "let go" ? 0 : 1);
        if (aimLine == "") aimLine = $"[play] aim {(round == 0 ? "before" : "after")} the press, {p.inventory[0].Name}, {name}:";
        double[] looks = { 0.1, 0.4, 0.9, 1.5 };
        if (since < looks[aimLook]) return true;
        var from = Main.MouseScreen - (p.Center - Main.screenPosition);
        aimLine += $"  {from.X:0},{from.Y:0} faces {(p.direction > 0 ? "right" : "left")} swing {p.itemAnimation}/{p.itemAnimationMax} block {Player.tileTargetX - (int)(p.Center.X / 16)},{Player.tileTargetY - (int)(p.Center.Y / 16)}{(Main.SmartCursorIsUsed ? " smart" : "")}{(Main.SmartCursorShowing ? $" picks {Main.SmartCursorX - (int)(p.Center.X / 16)},{Main.SmartCursorY - (int)(p.Center.Y / 16)}" : "")}{(Hidden() ? "" : " pointer")};";
        if (++aimLook < looks.Length) return true;
        say(aimLine);
        (aimLine, aimLook, aimSince) = ("", 0, t);
        aimStep++;
        return true;
    }

    // STANDIN_WORLDS=small:1,medium:2,large:3 (size:seed) only makes these worlds, one after the other,
    // and tells which ones worked.
    private static readonly string[] wantedWorlds = (Environment.GetEnvironmentVariable("STANDIN_WORLDS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
    private static int worldsMade = -1, worldsGood;
    private static double worldSince;
    private static bool Worlds(double now, Action<string> say)
    {
        if (wantedWorlds.Length == 0)
            return false;
        if (worldTask != null)
        {
            if (!worldTask.IsCompleted) return true;
            Main.LoadWorlds();
            bool good = Main.WorldList.Any(w => w.Name == "World" + worldsMade);
            if (good) worldsGood++;
            say($"[play] world {wantedWorlds[worldsMade]}: {(good ? "made" : "FAILED")} in {now - worldSince:0} s");
            worldTask = null;
        }
        if (++worldsMade >= wantedWorlds.Length)
        {
            say($"[play] {worldsGood} of {wantedWorlds.Length} worlds made");
            { Engine(say); say("[play] finished"); }
            stage = 98;
            return true;
        }
        string[] spec = wantedWorlds[worldsMade].Split(':');
        (Main.maxTilesX, Main.maxTilesY) = spec[0] switch { "small" => (4200, 1200), "large" => (8400, 2400), _ => (6400, 1800) };
        Main.worldName = "World" + worldsMade;
        Main.GameMode = 0;
        Main.ActiveWorldFileData = WorldFile.CreateMetadata(Main.worldName, false, 0);
        Main.ActiveWorldFileData.SetSeed(spec[1]);
        Main.menuMode = 10;
        worldSince = now;
        worldTask = WorldGen.CreateNewWorld();
        return true;
    }

    // STANDIN_SOAK=1: a long tour with everything on the screen. Each boss of Terraria and Calamity for
    // a few seconds, places all over the world, every item of Calamity in the bag, then save, back to
    // the menu, and into the same world again.
    private static int[] bosses = Array.Empty<int>(), items = Array.Empty<int>();
    private static int at;
    private static double next;
    private static string kept = "";
    // A crowded fight, to measure: one of Calamity's big bosses at a time, 25 smaller enemies, a gun.
    private static void Fight(double t, Action<string> say)
    {
        Player p = Main.LocalPlayer;
        p.immune = true; p.immuneTime = 60;
        p.statLife = p.statLifeMax2;
        if (p.inventory[0].type != 98)
        {
            p.inventory[0].SetDefaults(98);                             // Minishark
            p.inventory[54].SetDefaults(97); p.inventory[54].stack = 9999;
            p.selectedItem = 0;
        }
        Axis(5, 1); Axis(2, 0.7f);
        if (t < next) return;
        next = t + 12;
        foreach (NPC n in Main.npc) if (n.active && !n.townNPC) n.active = false;
        string[] big = { "SupremeCalamitas", "DevourerofGodsHead", "Providence", "Yharon", "AstrumDeusHead" };
        int kind = ModLoader.TryGetMod("CalamityMod", out Mod? mod) && mod.TryFind(big[at++ % big.Length], out ModNPC? boss) ? boss!.Type : 262;
        int who = NPC.NewNPC(new Terraria.DataStructures.EntitySource_WorldEvent(), (int)p.Center.X + 300, (int)p.Center.Y - 200, kind, Target: p.whoAmI);
        for (int i = 0; i < 25; i++)
            NPC.NewNPC(new Terraria.DataStructures.EntitySource_WorldEvent(), (int)p.Center.X - 600 + i * 50, (int)p.Center.Y - 100, i % 3 == 0 ? 6 : i % 3 == 1 ? 3 : 2);
        say($"[play] fight: {(who < Main.maxNPCs ? Main.npc[who].FullName : "none")}, {Main.npc.Count(n => n.active)} enemies, {Main.projectile.Count(q => q.active)} shots");
    }

    private static void Tour(double now, double t, Action<string> say)
    {
        Player p = Main.LocalPlayer;
        if (!Main.gameMenu)
        {
            p.immune = true; p.immuneTime = 60;
            if (p.dead) p.respawnTimer = 0;
        }
        switch (stage)
        {
            case 20:
                ModLoader.TryGetMod("CalamityMod", out Mod? mod);
                int[] vanilla = { 4, 50, 13, 266, 222, 35, 668, 657, 125, 126, 134, 127, 262, 245, 636, 370, 439, 398 };
                bosses = vanilla.Concat(mod?.GetContent<ModNPC>().Select(n => n.Type).Where(n => Terraria.ID.ContentSamples.NpcsByNetId[n].boss) ?? Array.Empty<int>()).ToArray();
                items = mod?.GetContent<ModItem>().Select(i => i.Type).ToArray() ?? Enumerable.Range(1, 2000).ToArray();
                say($"[play] tour: {bosses.Length} bosses, {items.Length} items");
                at = 0; next = 0;
                Next(now);
                return;
            case 21:                                                    // bosses
                Axis(0, t % 8 < 4 ? 1 : -1); Axis(4, t % 2 > 1.5 ? 1 : -1); Axis(5, 1);
                if (t < next) return;
                foreach (NPC n in Main.npc) if (n.active && !n.townNPC) n.active = false;
                foreach (Projectile q in Main.projectile) q.active = false;
                if (at == bosses.Length)
                {
                    Axis(0, 0); Axis(4, -1); Axis(5, -1);
                    say("[play] tour: all bosses seen");
                    at = 0; next = 0; Main.dayTime = true;
                    Next(now);
                    return;
                }
                Main.dayTime = at % 2 == 0; Main.time = 10000;
                int who = NPC.NewNPC(new Terraria.DataStructures.EntitySource_WorldEvent(), (int)p.Center.X + 300, (int)p.Center.Y - 200, bosses[at], Target: p.whoAmI);
                if (at % 5 == 0) say($"[play] tour: boss {at + 1}, {(who < Main.maxNPCs ? Main.npc[who].FullName : "none")}");
                at++; next = t + 7;
                return;
            case 22:                                                    // places
                if (t < next) return;
                if (at == 27)
                {
                    at = 0; next = 0;
                    say("[play] tour: all places seen");
                    if (!Main.playerInventory) Do(32);
                    Next(now);
                    return;
                }
                float[] across = { 0.02f, 0.12f, 0.25f, 0.38f, 0.5f, 0.62f, 0.75f, 0.88f, 0.98f };
                int x = Math.Clamp((int)(across[at % 9] * Main.maxTilesX), 60, Main.maxTilesX - 60), y = 60;
                if (at < 9) while (y < Main.maxTilesY - 60 && !(Main.tile[x, y].HasTile && Main.tileSolid[Main.tile[x, y].TileType])) y++;
                else y = at < 18 ? (int)(Main.rockLayer + Main.maxTilesY) / 2 : Main.maxTilesY - 120;
                p.Teleport(new Microsoft.Xna.Framework.Vector2(x * 16, y * 16 - 60), 1);
                Main.dayTime = at % 2 == 0;
                at++; next = t + 4;
                return;
            case 23:                                                    // items
                if (t < next) return;
                if (at >= items.Length)
                {
                    say("[play] tour: all items seen");
                    p.inventory[10].SetDefaults(items[^1]);
                    kept = p.inventory[10].Name;
                    if (Main.playerInventory) Do(32);
                    Next(now);
                    return;
                }
                for (int i = 10; i < 50; i++)
                    if (at < items.Length) p.inventory[i].SetDefaults(items[at++]);
                next = t + 1;
                return;
            case 24:
                if (t < 2) return;
                WorldGen.SaveAndQuit();
                Next(now);
                return;
            case 25:
                if (!Main.gameMenu || Main.menuMode != 0 || t < 3) return;
                say($"[play] tour: saved, in the menu after {t:0} s");
                Next(now);
                return;
            case 26:
                if (t < 60) return;                                     // long enough for unused pictures to be put away
                Main.LoadPlayers();
                Main.SelectPlayer(Main.PlayerList[0]);
                Main.LoadWorlds();
                Main.WorldList[0].SetAsActive();
                WorldGen.playWorld();
                Main.menuMode = 10;
                Next(now);
                return;
            case 27:
                if (Main.gameMenu) return;
                say($"[play] tour: in the same world again after {t:0} s; last item kept: {Main.LocalPlayer.inventory[10].Name == kept} ({kept})");
                Next(now);
                return;
            case 28:
                if (t < 30) return;
                { Engine(say); say("[play] finished"); }
                stage = 98;
                return;
        }
    }

    private static void People(Action<string> say) => say("[play] people: " + string.Join(", ", Main.npc.Where(n => n.active && n.townNPC)
        .Select(n => $"{n.TypeName} \"{n.GivenName}\" {(n.Center.X - Main.LocalPlayer.Center.X) / 16:0} blocks to the right, {(n.Center.Y - Main.LocalPlayer.Center.Y) / 16:0} down").DefaultIfEmpty("nobody")));

    // The app's own code behind its touch buttons.
    private static void Do(int pressed, float pinch = 1)
    {
#if WITH_INSET
        GameActions.Do(pressed, pinch);
#else
        Type.GetType("GameActions, TerrariaHost")!.GetMethod("Do")!.Invoke(null, new object[] { pressed, pinch });
#endif
    }

    private static void KeepHitting(int now)
    {
#if WITH_INSET
        GameActions.KeepHitting(now);
#else
        Type.GetType("GameActions, TerrariaHost")!.GetMethod("KeepHitting")!.Invoke(null, new object[] { now });
#endif
    }

    private static bool Hidden() =>
#if WITH_INSET
        GameActions.HidePointer();
#else
        (bool)Type.GetType("GameActions, TerrariaHost")!.GetMethod("HidePointer")!.Invoke(null, null)!;
#endif

    // Next to the guide the hook's button talks to him, which the app shows with a hand. And with the
    // inventory open: the menu that changes the touch controls, during which the world waits.
    [DllImport("libcoreclr")] private static extern void app_test_edit(int open);
    private static bool nearDone;
    private static int nearStep;
    private static double nearSince, nearTime;
    private static bool ToUse() =>
#if WITH_INSET
        GameActions.ToUse();
#else
        (bool)Type.GetType("GameActions, TerrariaHost")!.GetMethod("ToUse")!.Invoke(null, null)!;
#endif
    private static bool Near(double t, Action<string> say)
    {
        Player p = Main.LocalPlayer;
        NPC? guide = Main.npc.FirstOrDefault(n => n.active && n.type == NPCID.Guide);
        void On() { nearStep++; nearSince = t; }
        double d = t - nearSince;
        p.immune = true; p.immuneTime = 60;
        switch (nearStep)
        {
            case 0:
                if (guide == null) { say("[play] near: no guide"); nearStep = 4; return true; }
                p.Teleport(guide.position + new Microsoft.Xna.Framework.Vector2(20, 0), 1);
                On();
                return true;
            case 1:                                                     // a moment on the pad, then look
                Axis(0, d < 0.2 ? 0.3f : 0);
                if (d < 1.5) return true;
                say($"[play] near the guide, {Math.Abs(guide!.Center.X - p.Center.X) / 16:0.0} blocks: something to use {ToUse()}, pad in use {PlayerInput.UsingGamepad}");
                On();
                return true;
            case 2:
                Button(1, d < 0.3);
                if (d < 1) return true;
                say($"[play] pressed: talks to {(p.talkNPC >= 0 ? Main.npc[p.talkNPC].TypeName : "nobody")}, hooks out {Main.projectile.Count(q => q.active && q.owner == p.whoAmI && Main.projHook[q.type])}");
                p.SetTalkNPC(-1); Main.npcChatText = "";
                On();
                return true;
            case 3:                                                     // out in the open
                p.Teleport(p.position + new Microsoft.Xna.Framework.Vector2(16 * 40, -16 * 12), 1);
                On();
                return true;
            case 4:
                if (d < 2.5) return true;
                say($"[play] away from him: something to use {ToUse()}");
                if (!OperatingSystem.IsIOS()) { nearStep = 9; return false; }
                if (!Main.playerInventory) Do(32);
                On();
                return true;
            case 5:
                if (d < 2) return true;
                app_test_edit(1);
                On();
                return true;
            case 6:
                if (d < 1) return true;
                nearTime = Main.time;
                On();
                return true;
            case 7:                                                     // long enough for a picture
                if (d < 14) return true;
                say($"[play] the controls' menu is open: paused {Main.gamePaused}, the clock went on {Main.time - nearTime:0} ticks, inventory {Main.playerInventory}");
                app_test_edit(0);
                nearTime = Main.time;
                On();
                return true;
            case 8:
                if (d < 1) return true;
                if (Main.playerInventory) { Do(32); return true; }
                if (d < 3) return true;
                say($"[play] closed: paused {Main.gamePaused}, auto-pause {Main.autoPause}, the clock went on {Main.time - nearTime:0} ticks");
                On();
                return false;
            default:
                return false;
        }
    }

    // How far a controller's sticks and triggers have to be pushed before the game takes it for something.
    private static int rampStep;
    private static double rampSince;
    private static string rampLine = "";
    private static bool Ramp(double t, Action<string> say)
    {
        Player p = Main.LocalPlayer;
        p.immune = true; p.immuneTime = 60;
        (string Name, int Axis, float Sign)[] ways = { ("right", 0, 1), ("up", 1, -1), ("down", 1, 1), ("aim right", 2, 1), ("aim down", 3, 1), ("left trigger", 4, 1), ("right trigger", 5, 1) };
        int way = rampStep / 21, at = rampStep % 21;
        if (way >= ways.Length)
            return false;
        (string name, int axis, float sign) = ways[way];
        if (t == 0 || rampLine == "") { rampLine = $"[play] {name}:"; rampSince = t; }
        // The triggers of the pretend controller go from -1 to 1, a real one's from 0.
        Axis(axis, axis >= 4 ? at / 10f - 1 : sign * at / 20f);
        if (t - rampSince < 0.12) return true;
        rampSince = t;
        var sticks = GamePad.GetState(Microsoft.Xna.Framework.PlayerIndex.One).ThumbSticks;
        var triggers = GamePad.GetState(Microsoft.Xna.Framework.PlayerIndex.One).Triggers;
        float read = axis switch { 0 => sticks.Left.X, 1 => sticks.Left.Y, 2 => sticks.Right.X, 3 => sticks.Right.Y, 4 => triggers.Left, _ => triggers.Right };
        string does = (p.controlLeft ? "<" : "") + (p.controlRight ? ">" : "") + (p.controlUp ? "^" : "") + (p.controlDown ? "v" : "") + (p.controlJump ? "J" : "") + (p.controlUseItem ? "U" : "")
            + (axis is 2 or 3 ? $"[{PlayerInput.GamepadThumbstickRight.X:0.00},{PlayerInput.GamepadThumbstickRight.Y:0.00}]" : "");
        rampLine += $" {at * 5}%={read:0.00}{does}";
        if (at == 20) { say(rampLine); rampLine = ""; Axis(axis, axis >= 4 ? -1 : 0); }
        rampStep++;
        return true;
    }

    // The app's magnifier: a tap places one block where it was, sliding only aims, resting digs.
    private static int glassStep, glassFrames;
    private static float glassFrom, glassTop;
    private static double glassSince;
    private static (int X, int Y) one, two;
    private static bool Glass(double t, Action<string> say)
    {
        Player p = Main.LocalPlayer;
        double d = t - glassSince;
        glassFrames++;
        void On() { glassStep++; glassSince = t; glassFrames = 0; glassFrom = glassTop = p.position.Y; }
        glassTop = Math.Min(glassTop, p.position.Y);
        (int, int) Screen((int X, int Y) tile)
        {
            double k = (double)Main.instance.Window.ClientBounds.Width / Main.graphics.GraphicsDevice.PresentationParameters.BackBufferWidth;
            var at = Microsoft.Xna.Framework.Vector2.Transform(new Microsoft.Xna.Framework.Vector2(tile.X * 16 + 8, tile.Y * 16 + 8) - Main.screenPosition, Main.GameViewMatrix.TransformationMatrix);
            return ((int)(at.X * k), (int)(at.Y * k));
        }
        void Touch((int X, int Y) tile, int down, int below = 0)
        {
            (int x, int y) = Screen(tile);
            app_test_touch(x, y + below, down);
        }
        string There((int X, int Y) tile) => Main.tile[tile.X, tile.Y].HasTile ? "a block" : "nothing";
        p.immune = true; p.immuneTime = 60;
        Main.dayTime = true; Main.time = 20000;
        switch (glassStep)
        {
            case 0:
                if (d < 1.5) return true;
                int px = (int)(p.Center.X / 16), feet = (int)((p.position.Y + p.height + 4) / 16);
                for (int x = px - 6; x <= px + 6; x++)                  // level ground, and air above it
                    for (int y = feet - 9; y <= feet + 1; y++)
                        if (y < feet) WorldGen.KillTile(x, y, noItem: true);
                        else WorldGen.PlaceTile(x, y, TileID.Dirt, mute: true, forced: true);
                (one, two) = ((px + 2, feet - 1), (px + 3, feet - 1));
                foreach (Item i in p.inventory) i.TurnToAir();
                p.inventory[0].SetDefaults(ItemID.DirtBlock); p.inventory[0].stack = 50; p.selectedItem = 0;
                On();
                return true;
            case 1:
                if (d < 1) return true;
                (int tapX, int tapY) = Screen(one);                     // as quick as can be: over before the game looks
                app_test_tap(tapX, tapY);
                On();
                return true;
            case 2:
                if (d < 2) return true;
                say($"[play] magnifier, a very quick tap: {There(one)} there");
                On();
                return true;
            case 3:                                                     // from above down to the second place, and long enough there for a picture
                Touch(two, 1, glassFrames < 5 ? -60 : 0);
                if (d < 14) return true;
                say($"[play] magnifier, slid there and still down: {There(two)}");
                Touch(two, 0);
                On();
                return true;
            case 4:
                Touch(two, 0);
                if (d < 1.5) return true;
                say($"[play] magnifier, lifted: {There(two)}");
                p.inventory[0].SetDefaults(ItemID.CopperPickaxe);
                On();
                return true;
            case 5:                                                     // resting on it digs, and goes on when it moves on
                if (d < 1) return true;
                Touch(d < 1.5 || Main.tile[one.X, one.Y].HasTile ? one : two, 1);
                if (d < 12 && Main.tile[two.X, two.Y].HasTile) return true;
                say($"[play] magnifier, resting with a pickaxe: {There(one)}, then {There(two)}, after {d - 1:0.0} s");
                p.inventory[0].SetDefaults(ItemID.DirtBlock); p.inventory[0].stack = 50;
                Touch(two, 0);
                On();
                return true;
            case 6:                                                     // too far away
                if (d < 1) { Touch(two, 0); glassFrames = 0; return true; }
                Touch((one.X + 12, one.Y), 1, glassFrames < 5 ? -60 : 0);
                if (d < 14) return true;
                say($"[play] magnifier, far away: in reach {(Possible() & 16384) != 0}");
                app_test_touch(0, 0, -1);
                On();
                return true;
            case 7:
                if (d < 1) return true;
                On();
                app_test_press(104);                                    // the jump button, just as quick
                return true;
            case 8:
                if (d < 1.5) return true;
                say($"[play] a very quick tap on jump: {(glassFrom - glassTop) / 16:0.0} blocks high");
                On();
                return false;
            default:
                return false;
        }
    }

    // Fingers in the inventory: the first tap after walking with the joystick, one on the same place again,
    // one after the game has made its interface anew, one that slides, one that rests.
    private static int bagStep, bagFrames;
    private static double bagSince;
    private static bool Bag(double t, Action<string> say)
    {
        Player p = Main.LocalPlayer;
        double d = t - bagSince;
        bagFrames++;
        void On() { bagStep++; bagSince = t; bagFrames = 0; }
        (int, int) Slot(int i)
        {
            double k = (double)Main.instance.Window.ClientBounds.Width / Main.graphics.GraphicsDevice.PresentationParameters.BackBufferWidth;
            return ((int)((Shift() + 42 + i % 10 * 47.6) * k), (int)((42 + i / 10 * 47.6) * k));
        }
        void Tap(int i) { (int x, int y) = Slot(i); app_test_tap(x, y); }
        void Rest(int i, int down) { (int x, int y) = Slot(i); app_test_touch(x, y, down); }
        string Held() => Main.mouseItem.IsAir ? "nothing" : $"{Main.mouseItem.Name} ({Main.mouseItem.stack})";
        string There(int i) => p.inventory[i].IsAir ? "nothing" : $"{p.inventory[i].Name} ({p.inventory[i].stack})";
        (int, int) World((int X, int Y) tile)
        {
            double k = (double)Main.instance.Window.ClientBounds.Width / Main.graphics.GraphicsDevice.PresentationParameters.BackBufferWidth;
            var at = Microsoft.Xna.Framework.Vector2.Transform(new Microsoft.Xna.Framework.Vector2(tile.X * 16 + 8, tile.Y * 16 + 8) - Main.screenPosition, Main.GameViewMatrix.TransformationMatrix);
            return ((int)(at.X * k), (int)(at.Y * k));
        }
        bool Waits(bool holds) => d < 2 || Main.mouseItem.IsAir == holds && d < 20;      // a slow Mac takes seconds for a tap
        p.immune = true; p.immuneTime = 60;
        switch (bagStep)
        {
            case 0:
                if (d < 1) return true;
                foreach (Item i in p.inventory) i.TurnToAir();
                foreach ((int slot, int type, int stack) in new[] { (0, (int)ItemID.CopperShortsword, 1), (8, ItemID.Torch, 8), (9, ItemID.Wood, 9), (21, ItemID.StoneBlock, 21),
                    (22, ItemID.Gel, 22), (23, ItemID.Rope, 23), (24, ItemID.DirtBlock, 24), (25, ItemID.SandBlock, 25), (49, ItemID.Bottle, 49) })
                    { p.inventory[slot].SetDefaults(type); p.inventory[slot].stack = stack; }
                p.selectedItem = 0;
                On();
                return true;
            case 1:
                app_test_walk(bagFrames < 40 ? 1 : 0, 0);
                if (bagFrames < 45) return true;
                say($"[play] bag, after walking the game expects: {PlayerInput.CurrentInputMode}");
                Do(32);
                On();
                return true;
            case 2:
                if (d < 3) return true;
                say($"[play] bag open {Main.playerInventory}, the game expects: {PlayerInput.CurrentInputMode}");
                Tap(23);
                On();
                return true;
            case 3:
                if (Waits(true)) return true;
                say($"[play] bag, the first tap, on Rope (23): holds {Held()}");
                Tap(23);                                                // the same place: puts it back
                On();
                return true;
            case 4:
                if (Waits(false)) return true;
                say($"[play] bag, the same place again: holds {Held()}, there {There(23)}");
                Main.UIScale = Main.UIScale;                            // as the game's own settings do
                On();
                return true;
            case 5:
                if (d < 2) return true;
                Tap(9);
                On();
                return true;
            case 6:
                if (Waits(true)) return true;
                say($"[play] bag, interface made anew, a tap on Wood (9): holds {Held()}");
                Tap(9);
                On();
                return true;
            case 7:
                if (Waits(false)) return true;
                Tap(49);
                On();
                return true;
            case 8:
                if (Waits(true)) return true;
                say($"[play] bag, the last slot, Bottle (49): holds {Held()}");
                Tap(49);
                On();
                return true;
            case 9:                                                     // from one slot to the next but one, and there long enough for a picture
                if (bagFrames < 1000 && Waits(false)) { bagFrames = 0; return true; }
                bagFrames = Math.Max(bagFrames, 1001);
                Rest(bagFrames == 1001 ? 22 : bagFrames < 1004 ? 23 : 24, 1);
                if (d < 34) return true;
                say($"[play] bag, slid from Gel to Dirt Block, still down: holds {Held()}");
                Rest(24, 0);
                On();
                return true;
            case 10:
                Rest(24, 0);
                if (Waits(true)) return true;
                say($"[play] bag, lifted there: holds {Held()}");
                app_test_touch(0, 0, -1);
                Tap(24);
                On();
                return true;
            case 11:
                if (bagFrames < 1000 && Waits(false)) { bagFrames = 0; return true; }
                if (bagFrames < 1000) { bagFrames = 1001; bagSince = t; }
                Rest(25, t - bagSince < 1.2 || bagFrames < 1006 ? 1 : 0);   // splits the stack
                if (t - bagSince < 5) return true;
                say($"[play] bag, rested on Sand Block (25): holds {Held()}, there {There(25)}");
                app_test_touch(0, 0, -1);
                Tap(25);
                On();
                return true;
            case 12:                                                    // outside the slots, dirt on the pointer: a tap, and a finger that rests
                if (bagFrames < 1000 && Waits(false)) { bagFrames = 0; return true; }
                if (bagFrames < 1000)
                {
                    say($"[play] bag, at the end: holds {Held()}, there {There(22)}, {There(23)}, {There(24)}, {There(25)}");
                    bagFrames = 1001; bagSince = t;
                    int px = (int)(p.Center.X / 16), feet = (int)((p.position.Y + p.height + 4) / 16);
                    for (int x = px - 4; x <= px + 4; x++)
                        for (int y = feet - 3; y <= feet; y++) if (y < feet) WorldGen.KillTile(x, y, noItem: true); else WorldGen.PlaceTile(x, y, TileID.Dirt, mute: true, forced: true);
                    (one, two) = ((px + 2, feet - 1), (px + 3, feet - 1));
                    Main.mouseItem.SetDefaults(ItemID.DirtBlock); Main.mouseItem.stack = 50;
                }
                if (t - bagSince < 1) return true;
                { (int x, int y) = World(one); app_test_tap(x, y); }
                On();
                return true;
            case 13:
                if (d < 2 || !Main.tile[one.X, one.Y].HasTile && d < 15) return true;
                say($"[play] bag, a tap outside it: {(Main.tile[one.X, one.Y].HasTile ? "a block" : "nothing")} there, holds {Held()}");
                bagFrames = 0;
                On();
                return true;
            case 14:
                { (int x, int y) = World(two); app_test_touch(x, y, 1); }
                if (d < 2 || !Main.tile[two.X, two.Y].HasTile && d < 15) return true;
                say($"[play] bag, resting outside it: {(Main.tile[two.X, two.Y].HasTile ? "a block" : "nothing")} there, holds {Held()}, thrown {Main.item.Count(i => i.active && i.type == ItemID.DirtBlock && i.stack > 1)}");
                { (int x, int y) = World(two); app_test_touch(x, y, 0); }
                On();
                return true;
            case 15:
                if (d < 1) return true;
                app_test_touch(0, 0, -1);
                Main.mouseItem.TurnToAir();
                if (Main.playerInventory) Do(32);
                On();
                return true;
            default:
                return d < 1;
        }
    }

    // A real controller, for the app: another one than its own, plugged in while playing.
    [DllImport("SDL2")] private static extern int SDL_JoystickDetachVirtual(int index);
    [DllImport("libcoreclr")] private static extern int app_controller();
    private static int realStep, realIndex, realSwings, realFrames;
    private static double realSince;
    private static float realX, realTop, realY;
    private static IntPtr touchPad;
    private static bool Controller(double t, Action<string> say)
    {
        Player p = Main.LocalPlayer;
        double d = t - realSince;
        void On() { realStep++; realSince = t; realX = p.position.X; realY = realTop = p.position.Y; realSwings = realFrames = 0; lastSwing = 0; }
        realTop = Math.Min(realTop, p.position.Y);
        if (p.itemAnimation > lastSwing) realSwings++;
        lastSwing = p.itemAnimation;
        p.immune = true; p.immuneTime = 60;
        string Moved() => $"{(p.position.X - realX) / 16:0.0} blocks";
        switch (realStep)
        {
            case 0:
            case 9:
                touchPad = pad;
                realIndex = SDL_JoystickAttachVirtual(1, 6, 15, 0);
                pad = SDL_JoystickOpen(realIndex);
                Axis(4, -1); Axis(5, -1);
                p.inventory[0].SetDefaults(ItemID.CopperShortsword); p.selectedItem = 0;
                foreach ((int slot, int type) in new[] { (1, (int)ItemID.Wood), (10, ItemID.Gel), (11, ItemID.Torch), (20, ItemID.Rope) }) p.inventory[slot].SetDefaults(type);
                On();
                return true;
            case 1:
                Axis(0, 0.12f); Axis(2, -0.1f);                         // worn sticks
                if (d < 2) return true;
                say($"[play] controller plugged in: state {app_controller()}, its sticks drift: walked {Moved()}, aims {PlayerInput.GamepadThumbstickRight}");
                On();
                return true;
            case 2:
            case 10:
                Axis(0, d < 1.5 ? 0.9f : 0);
                if (d < 2) return true;
                say($"[play] controller, left stick right: walked {Moved()}, state {app_controller()}");
                On();
                return true;
            case 3:
                Button(0, d < 0.4);
                if (d < 2) return true;
                say($"[play] controller, A: jumped {(realY - realTop) / 16:0.0} blocks, on a mount {p.mount.Active}");
                On();
                return true;
            case 4:                                                     // long enough for a picture
                Axis(0, d < 0.4 ? -0.9f : 0); Axis(5, d is > 1 and < 13 ? 1 : -1);
                if (d < 14) return true;
                say($"[play] controller, right trigger held: {realSwings} swings, faces {(p.direction < 0 ? "left" : "right")}");
                On();
                return true;
            case 5:
                Button(3, !Main.playerInventory && d < 4);              // Y
                if (d < 2 || !Main.playerInventory && d < 6) return true;
                realX = Terraria.UI.Gamepad.UILinkPointNavigator.CurrentPoint;
                On();
                return true;
            case 6:
                Button(12, Main.playerInventory && Terraria.UI.Gamepad.UILinkPointNavigator.CurrentPoint < 10 && d < 5);   // down on the D-pad
                if (d < 13) return true;
                int point = Terraria.UI.Gamepad.UILinkPointNavigator.CurrentPoint;
                say($"[play] controller, Y: bag open {Main.playerInventory}, down goes to place {point} and points at \"{Main.HoverItem.Name}\", there is \"{(point is >= 0 and < 50 ? p.inventory[point].Name : "")}\", pointer hidden {Hidden()}, hints hidden {Main.GamepadDisableInstructionsDisplay}");
                On();
                return true;
            case 7:
                Button(3, Main.playerInventory && d < 4);               // a slow Mac makes two pictures a second
                if (d < 2 || Main.playerInventory && d < 6) return true;
                say($"[play] controller, Y again: bag open {Main.playerInventory}");
                SDL_JoystickDetachVirtual(realIndex);
                pad = touchPad;
                On();
                return true;
            case 8:
                if (d < 1) return true;
                app_test_walk(++realFrames < 60 ? 1 : 0, 0);            // game steps: a slow Mac makes few of them
                if (realFrames < 70) return true;
                say($"[play] controller unplugged: state {app_controller()}, the screen's stick walks {Moved()}");
                On();
                return true;
            case 11:
                SDL_JoystickDetachVirtual(realIndex);
                pad = touchPad;
                On();
                return true;
            default:
                return d < 1;
        }
    }

    // Which buttons the app shows: only those that can do something. And up on the app's left stick: jumps,
    // standing and walking, but climbs where there is a rope.
    [DllImport("libcoreclr")] private static extern void app_test_walk(float x, float y);
    private static int Possible() =>
#if WITH_INSET
        GameActions.Possible();
#else
        (int)Type.GetType("GameActions, TerrariaHost")!.GetMethod("Possible")!.Invoke(null, null)!;
#endif
    private static readonly string[] possibleNames = { "up is taken", "hook", "mount", "heal", "mana", "buffs", "lock on", "attack" };
    private static string CanDo()
    {
        int now = Possible();
        var names = Enumerable.Range(0, 8).Where(i => (now & 32 << i) != 0).Select(i => possibleNames[i]).ToArray();
        return names.Length == 0 ? "nothing" : string.Join(", ", names);
    }
    private static int buttonStep, ropeFrames;
    private static double buttonSince;
    private static float jumpFrom, jumpTop;
    private static Item[]? had;
    private static bool Buttons(double t, Action<string> say)
    {
        Player p = Main.LocalPlayer;
        double d = t - buttonSince;
        void On() { buttonStep++; buttonSince = t; jumpFrom = jumpTop = p.position.Y; }
        bool phone = OperatingSystem.IsIOS();
        Main.dayTime = true; Main.time = 20000;
        p.immune = true; p.immuneTime = 60;
        jumpTop = Math.Min(jumpTop, p.position.Y);
        switch (buttonStep)
        {
            case 0:
                had = p.inventory.Select(i => i.Clone()).ToArray();
                foreach (Item i in p.inventory) i.TurnToAir();
                foreach (NPC n in Main.npc) if (n.active && !n.townNPC) n.active = false;
                for (int b = 0; b < Player.MaxBuffs; b++) p.buffTime[b] = 0;
                p.selectedItem = 0; p.potionDelay = 0;
                On();
                return true;
            case 1:
                p.statLife = p.statLifeMax2; p.statMana = p.statManaMax2;
                foreach (NPC n in Main.npc) if (n.active && !n.townNPC) n.active = false;
                if (d < 1.5) return true;
                say($"[play] buttons, empty bag, healthy: {CanDo()}");
                int[] gifts = { ItemID.CopperShortsword, ItemID.GrapplingHook, ItemID.SlimySaddle, ItemID.LesserHealingPotion, ItemID.LesserManaPotion, ItemID.IronskinPotion };
                for (int i = 0; i < gifts.Length; i++) p.inventory[i].SetDefaults(gifts[i]);
                NPC.NewNPC(new Terraria.DataStructures.EntitySource_WorldEvent(), (int)p.Center.X + 200, (int)p.Center.Y - 20, NPCID.Zombie);
                On();
                return true;
            case 2:
                p.statLife = 40; p.statMana = 0;
                if (d < 1) return true;
                say($"[play] buttons, hurt, with a hook, a saddle, potions and an enemy near: {CanDo()}");
                Do(1 | 2 | 4);
                On();
                return true;
            case 3:
                Button(0, d < 0.3);
                if (d < 1) return true;
                say($"[play] buttons, all drunk and on the mount ({p.mount.Active}): {CanDo()}");
                On();
                return true;
            case 4:
                Button(0, d < 0.3);
                foreach (NPC n in Main.npc) if (n.active && !n.townNPC) n.active = false;
                foreach (Item i in p.inventory) i.TurnToAir();
                if (d < 1.5) return true;
                say($"[play] buttons, off the mount ({p.mount.Active}), all gone: {CanDo()}");
                if (!phone) buttonStep = 6;
                On();
                return true;
            case 5:                                                     // up: a jump, standing
                app_test_walk(0, d < 0.4 ? -1 : 0);
                if (d < 1.5) return true;
                say($"[play] stick up, standing: jumped {(jumpFrom - jumpTop) / 16:0.0} blocks");
                On();
                return true;
            case 6:                                                     // and walking
                app_test_walk(d < 0.8 ? 0.7f : 0, d is > 0.4 and < 0.8 ? -0.7f : 0);
                if (d < 2) return true;
                say($"[play] stick up and right, walking: jumped {(jumpFrom - jumpTop) / 16:0.0} blocks");
                On();
                return true;
            case 7:                                                     // a rope, from the feet up
                int x = (int)(p.Center.X / 16), feet = (int)((p.position.Y + p.height - 1) / 16);
                for (int y = feet - 14; y <= feet; y++)
                {
                    WorldGen.KillTile(x, y, noItem: true);
                    WorldGen.PlaceTile(x, y, TileID.Rope, mute: true, forced: true);
                }
                p.position.X = x * 16 + 8 - p.width / 2;
                On();
                return true;
            case 8:
                if (d < 0.7) return true;
                say($"[play] at a rope: {CanDo()}");
                if (!phone) buttonStep = 9;
                On();
                return true;
            case 9:
                app_test_walk(0, ++ropeFrames > 12 ? -1 : 0);
                if (ropeFrames < 90) return true;
                say($"[play] stick up at a rope: on it {p.pulley}, climbed {(jumpFrom - p.position.Y) / 16:0.0} blocks");
                On();
                return true;
            case 10:
                if (phone) app_test_walk(0, 0);
                p.pulley = false;
                for (int i = 0; i < had!.Length; i++) p.inventory[i] = had[i];
                p.statLife = p.statLifeMax2;
                On();
                return true;
            default:
                return d < 1;
        }
    }

    // The app's own right stick: aims, turns the player, and with the cross and a pickaxe a gentle push
    // only moves the cross. Each part takes some frames as well as some time.
    [DllImport("libcoreclr")] private static extern void app_test_stick(float x, float y, int held);
    private static readonly (string Name, float X, float Y, bool Press)[] pushes =
        { ("circle, right", 0.9f, 0, false), ("circle, left", -0.9f, 0, false), ("", 0, 0, true), ("cross, gently right", 0.5f, 0, false), ("cross, all the way right", 1, 0, false), ("", 0, 0, true) };
    private static int push, pushFrames, pushSwings, pushLast;
    private static double pushSince = -1;
    private static float pushFrom;
    private static bool Stick(double t, Action<string> say)
    {
        if (push >= pushes.Length)
            return false;
        Player p = Main.LocalPlayer;
        (string name, float x, float y, bool press) = pushes[push];
        float at = Main.mouseX + Main.screenPosition.X - p.Center.X;
        if (pushSince < 0)
        {
            (pushSince, pushFrames, pushSwings, pushFrom) = (t, 0, 0, at);
            if (push == 0) { p.inventory[0].SetDefaults(3509); p.selectedItem = 0; }
        }
        pushFrames++;
        if (press) Button(7, t - pushSince < 0.7 || pushFrames < 3);
        app_test_stick(x, y, press ? 0 : 1);
        if (p.itemAnimation > pushLast) pushSwings++;
        pushLast = p.itemAnimation;
        if (t - pushSince < (press ? 2 : 3) || pushFrames < 8) return true;
        if (!press)
            say($"[play] stick, {name}: faces {(p.direction > 0 ? "right" : "left")}, pointer from {pushFrom:0} to {at:0}, {(Hidden() ? "hidden" : "shown")}, {pushSwings} swings, smart cursor {Main.SmartCursorIsUsed}");
        app_test_stick(0, 0, 0);
        push++; pushSince = -1;
        return true;
    }

    private static void Button(int button, bool down) => SDL_JoystickSetVirtualButton(pad, button, (byte)(down ? 1 : 0));

    private static void Track()
    {
        farthest = Math.Max(farthest, Main.LocalPlayer.position.X);
        highest = Math.Min(highest, Main.LocalPlayer.position.Y);
    }

    private static void Axis(int axis, float value) => SDL_JoystickSetVirtualAxis(pad, axis, (short)(value * 32767));
}
