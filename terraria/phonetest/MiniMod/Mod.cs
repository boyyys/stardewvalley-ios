// A stand-in for a tModLoader mod: hooks the game with MonoMod, like Calamity does.
using System;
using MiniGame;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;

namespace MiniMod;

public class ModEnemy : Entity
{
    public static int Runs;
    public override void AI(World world)
    {
        Runs++;
        Position += (world.Player.Position + Position * -1f) * 0.01f;
    }
}

// Its start value may only be worked out when it's first used, not when a method that mentions it
// runs, an object is made or its other method called.
public class Late { public static readonly int[] Numbers = { Mod.Tiles, 7 }; public int Other() => 3; }

public static class Mod
{
    public static int Tiles;
    public static int AskLate(bool really) => really ? Late.Numbers[0] : new Late().Other();

    public static int PlayerUpdates;
    private static Hook? updateHook;
    private static ILHook? hurtEdit;

    public static void Load()
    {
        updateHook = new Hook(typeof(Player).GetMethod(nameof(Player.Update))!,
            (Action<Player, int> orig, Player self, int tick) => { PlayerUpdates++; orig(self, tick); });
        // "damage * 2" for a critical hit becomes "damage * 3": Calamity changes numbers this way.
        hurtEdit = new ILHook(typeof(Player).GetMethod(nameof(Player.Hurt))!, il =>
        {
            var c = new ILCursor(il);
            c.GotoNext(MoveType.Before, i => i.MatchLdcI4(2));
            c.Remove();
            c.Emit(OpCodes.Ldc_I4_3);
        });
    }

    public static void Unload() { updateHook?.Dispose(); hurtEdit?.Dispose(); }

    // Same work as the game's tile loop, to see whether the mod's own code is precompiled.
    public static long Crunch(TileCell[] tiles, int passes)
    {
        long sum = 0;
        for (int p = 0; p < passes; p++)
            for (int i = 0; i < tiles.Length; i++)
            {
                if (tiles[i].Type > 3)
                    tiles[i].Liquid = (byte)(i + p);
                sum += tiles[i].Liquid + tiles[i].FrameX;
            }
        return sum;
    }
}
