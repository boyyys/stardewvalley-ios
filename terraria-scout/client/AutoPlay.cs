// Goes on from the main menu by itself: makes a character and a medium world, enters it, and plays
// for a while with a virtual controller, the way the iPhone app's touch buttons are meant to work
// (an SDL virtual game controller; FNA and Terraria treat it like a real one).
// Active with STANDIN_PLAY=1.
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.GameInput;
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
    private static float startX, farthest, highest, startY;
    private static int startItem;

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
        var light = new Terraria.Graphics.Light.TileLightScanner();
        double a = Time(5, () =>
        {
            for (int x = x0; x < x0 + 160; x++)
                for (int y = y0; y < y0 + 105; y++)
                    light.GetTileLight(x, y, out Microsoft.Xna.Framework.Vector3 _);
        });
        double b = Time(20, () => Terraria.GameContent.Liquid.LiquidRenderer.Instance.PrepareDraw(new Microsoft.Xna.Framework.Rectangle(x0 + 28, y0 + 26, 104, 52)));
        double c = Time(5, () => { for (int i = 0; i < 1000; i++) Collision.TileCollision(Main.LocalPlayer.position, new Microsoft.Xna.Framework.Vector2(1, 1), 20, 42); });
        say($"[play] speed: light of 16800 tiles {a:0.0} ms, water of one screen {b:0.0} ms, 1000 collisions {c:0.0} ms");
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
                Main.LoadWorlds();
                if (Main.WorldList.Count > 0) { stage = 3; since = now; return; }
                bool small = Environment.GetEnvironmentVariable("STANDIN_WORLD") == "small";
                Main.maxTilesX = small ? 4200 : 6400;
                Main.maxTilesY = small ? 1200 : 1800;
                Main.worldName = "Test";
                Main.GameMode = 0;
                Main.ActiveWorldFileData = WorldFile.CreateMetadata("Test", false, 0);
                Main.ActiveWorldFileData.SetSeed(Environment.GetEnvironmentVariable("STANDIN_SEED") ?? "1234");
                Main.menuMode = 10;
                worldTask = WorldGen.CreateNewWorld();
                say($"[play] making a {(small ? "small" : "medium")} world");
                Next(now);
                return;
            case 2:
                if (!worldTask!.IsCompleted) return;
                if (worldTask.IsFaulted) throw worldTask.Exception!;
                say($"[play] world made in {t:0} s");
                Main.LoadWorlds();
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
                Speed(say);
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
                People(say);
                say("[play] finished");
                Next(now);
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

    private static void Button(int button, bool down) => SDL_JoystickSetVirtualButton(pad, button, (byte)(down ? 1 : 0));

    private static void Track()
    {
        farthest = Math.Max(farthest, Main.LocalPlayer.position.X);
        highest = Math.Min(highest, Main.LocalPlayer.position.Y);
    }

    private static void Axis(int axis, float value) => SDL_JoystickSetVirtualAxis(pad, axis, (short)(value * 32767));
}
