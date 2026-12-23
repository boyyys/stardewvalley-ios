// Plays the game's own logic without a screen, to see how fast Calamity really runs and whether
// its code works, in each way of running .NET: a test player stands in the generated world while
// every Calamity boss, and then every other Calamity enemy, attacks. Each tick is one
// Main.Update, the same call the real game makes 60 times a second, so a tick has to stay well
// under 16.7 ms. It runs as a server, so drawing, lighting, dust and sound are NOT included.
//
// The test workflow makes tModLoader's Netplay.StartServer (called once the world is loaded, on
// the main thread) call Run first. Active only with SIMTEST=1.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.Utilities;

public static class SimTest
{
    private delegate void UpdateCall(GameTime time);

    private static UpdateCall? update;
    private static readonly Dictionary<string, int> errors = new();

    public static void Run()
    {
        if (Environment.GetEnvironmentVariable("SIMTEST") != "1")
            return;
        try
        {
            Go();
        }
        catch (Exception e)
        {
            Console.WriteLine("[sim] stopped: " + e.ToString().Replace("\n", "\n[sim]   "));
        }
        Console.WriteLine("[sim] finished");
    }

    private static void Go()
    {
        update = (UpdateCall)typeof(Main).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic, new[] { typeof(GameTime) })!
            .CreateDelegate(typeof(UpdateCall), Main.instance);
        Main.gameMenu = false;

        foreach (Mod mod in ModLoader.Mods)
            Console.WriteLine($"[sim] mod {mod.Name} {mod.Version}: {mod.GetContent<ModItem>().Count()} items, {mod.GetContent<ModNPC>().Count()} enemies and characters, {mod.GetContent<ModProjectile>().Count()} projectiles, {mod.GetContent<ModTile>().Count()} blocks");
        var slots = ModContent.GetContent<ModAccessorySlot>().ToList();
        Console.WriteLine($"[sim] extra accessory slots: {slots.Count} ({string.Join(", ", slots.GroupBy(s => s.Mod.Name).Select(g => $"{g.Key} {g.Count()}"))})");

        var player = new Player { whoAmI = 0, active = true, name = "Test", statLifeMax = 500, statLife = 500 };
        Main.player[0] = player;
        // Wear some Calamity accessories, so its per-player code has something to do.
        int worn = 0;
        foreach (ModItem item in ModContent.GetContent<ModItem>().Where(i => i.Mod.Name == "CalamityMod" && i.Item.accessory && i.Item.wingSlot <= 0))
        {
            if (worn == 5)
                break;
            player.armor[3 + worn++].SetDefaults(item.Type);
        }

        // Do hooks run when the game's own (precompiled) code calls the hooked method? Player.Update
        // is one Calamity rewrites; the game's update loop calls it once per tick.
        int hookRuns = 0;
        using (new Hook(typeof(Player).GetMethod("Update", new[] { typeof(int) })!,
            (Action<Player, int> orig, Player self, int i) => { hookRuns++; orig(self, i); }))
            Phase("quiet world, first 200 ticks", 200, () => { });
        Console.WriteLine($"[sim] a hook on Player.Update ran {hookRuns} times in 200 ticks");
        Phase("quiet world", 900, () => { });

        var calamity = ModContent.GetContent<ModNPC>().Where(n => n.Mod.Name == "CalamityMod").ToList();
        var bosses = calamity.Where(n => n.NPC.boss).ToList();
        Console.WriteLine($"[sim] {bosses.Count} boss parts, {calamity.Count - bosses.Count} other enemies and characters");
        var all = new List<double>();
        foreach (ModNPC boss in bosses)
            all.AddRange(Phase("boss " + boss.Name, 480, () => Spawn(boss.Type, 0)));
        Report("ALL BOSSES", all, 0, 0);

        all.Clear();
        foreach (ModNPC enemy in calamity.Where(n => !n.NPC.boss))
            all.AddRange(Phase("enemy " + enemy.Name, 45, () => Spawn(enemy.Type, 0), quiet: true));
        Report("ALL OTHER ENEMIES, ONE BY ONE", all, 0, 0);

        var crowd = calamity.Where(n => !n.NPC.boss && !n.NPC.friendly && n.NPC.damage > 0).ToList();
        Phase("crowd of 60 enemies", 600, () =>
        {
            for (int i = 0; i < 60 && crowd.Count > 0; i++)
                Spawn(crowd[i * 7 % crowd.Count].Type, (i - 30) * 40);
        });

        Console.WriteLine($"[sim] errors: {errors.Values.Sum()} in {errors.Count} places");
        foreach (var e in errors.OrderByDescending(e => e.Value).Take(25))
            Console.WriteLine($"[sim]   {e.Value}x {e.Key}");
    }

    private static void Spawn(int type, int offset)
    {
        Player p = Main.player[0];
        NPC.NewNPC(new EntitySource_WorldEvent(), (int)p.Center.X + offset + 300, (int)p.Center.Y - 300, type);
    }

    private static List<double> Phase(string name, int ticks, Action start, bool quiet = false)
    {
        foreach (NPC npc in Main.npc)
            npc.active = false;
        foreach (Projectile projectile in Main.projectile)
            projectile.active = false;
        foreach (Item item in Main.item)
            item.active = false;
        Player p = Main.player[0];
        p.active = true;
        p.position = new Vector2(Main.spawnTileX * 16, Main.spawnTileY * 16 - 60);
        p.velocity = Vector2.Zero;
        Main.rand = new UnifiedRandom(1234);
        Guard(name, start);

        var times = new List<double>(ticks);
        var time = new GameTime();
        var clock = new Stopwatch();
        int mostNpcs = 0, mostProjectiles = 0;
        for (int i = 0; i < ticks; i++)
        {
            p.dead = false;
            p.active = true;
            p.statLife = p.statLifeMax2;
            clock.Restart();
            Guard(name, () => update!(time));
            times.Add(clock.Elapsed.TotalMilliseconds);
            if (i % 20 == 0)
            {
                mostNpcs = Math.Max(mostNpcs, Main.npc.Count(n => n.active));
                mostProjectiles = Math.Max(mostProjectiles, Main.projectile.Count(x => x.active));
            }
        }
        if (!quiet)
            Report(name, times, mostNpcs, mostProjectiles);
        return times;
    }

    private static void Report(string name, List<double> times, int npcs, int projectiles)
    {
        if (times.Count == 0)
            return;
        var sorted = times.OrderBy(t => t).ToList();
        double At(double part) => sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * part))];
        Console.WriteLine(FormattableString.Invariant(
            $"[sim] {name}: average {times.Average():F2} ms, half under {At(0.5):F2}, 99% under {At(0.99):F2}, worst {sorted[^1]:F1}, over 16.7 ms: {times.Count(t => t > 16.7)} of {times.Count} ticks; up to {npcs} npcs, {projectiles} projectiles"));
    }

    private static void Guard(string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            Exception inner = e is TargetInvocationException { InnerException: { } i } ? i : e;
            string at = inner.StackTrace?.Split('\n').FirstOrDefault()?.Trim() ?? "?";
            string key = $"{inner.GetType().Name}: {inner.Message.Split('\n')[0]} {at}";
            errors[key] = errors.GetValueOrDefault(key) + 1;
            if (errors[key] == 1)
                Console.WriteLine($"[sim] error during {name}: " + inner.ToString().Replace("\n", "\n[sim]   "));
        }
    }
}
