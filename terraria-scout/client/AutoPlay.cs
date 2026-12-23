// Goes on from the main menu by itself: makes a character and a medium world, enters it, and plays
// for a while with a virtual controller, the way the iPhone app's touch buttons are meant to work
// (an SDL virtual game controller; FNA and Terraria treat it like a real one).
// Active with STANDIN_PLAY=1.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.IO;
using Terraria.ModLoader;

public static class AutoPlay
{
    public static readonly bool Wanted = Environment.GetEnvironmentVariable("STANDIN_PLAY") == "1";
    public static bool Started => stage > 0;
    private static int stage;
    private static double since;
    private static Task? worldTask;
    private static IntPtr pad;
    private static float startX, farthest, highest, startY;
    private static int startItem;

    [DllImport("SDL2")] private static extern int SDL_JoystickAttachVirtual(int type, int axes, int buttons, int hats);
    [DllImport("SDL2")] private static extern int SDL_NumJoysticks();
    [DllImport("SDL2")] private static extern int SDL_JoystickIsVirtual(int index);
    [DllImport("SDL2")] private static extern IntPtr SDL_JoystickOpen(int index);
    [DllImport("SDL2")] private static extern int SDL_JoystickSetVirtualAxis(IntPtr joystick, int axis, short value);
    [DllImport("SDL2")] private static extern int SDL_IsGameController(int index);

    private static void Next(double now) { stage++; since = now; }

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
        switch (stage)
        {
            case 0:
                if (Main.menuMode != 0 || Main.showSplash || !Main.gameMenu) { since = now; return; }
                if (t < 5) return;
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
                Main.ActiveWorldFileData.SetSeed("1234");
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
                Next(now);
                return;
            case 5:
                if (t < 8) return;                                      // let the player land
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
                say("[play] finished");
                Next(now);
                return;
        }
    }

    private static void Track()
    {
        farthest = Math.Max(farthest, Main.LocalPlayer.position.X);
        highest = Math.Min(highest, Main.LocalPlayer.position.Y);
    }

    private static void Axis(int axis, float value) => SDL_JoystickSetVirtualAxis(pad, axis, (short)(value * 32767));
}
