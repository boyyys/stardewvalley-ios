// What the touch buttons do that Terraria has no controller button for, or none that always works.
// Also used by the practice player of the tests (terraria-scout/client).
using System;
using System.Reflection;

public static class GameActions
{
    // The same numbers as DO_... in native/controls.m
    public const int Heal = 1, Mana = 2, Buff = 4, ZoomIn = 8, ZoomOut = 16, Bag = 32;
    private static readonly (int Action, string Method)[] ofPlayer =
        { (Heal, "QuickHeal"), (Mana, "QuickMana"), (Buff, "QuickBuff"), (Bag, "ToggleInv") };
    private const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static Type? main;

    /// <summary>A phone's own defaults: none of the hints about controller buttons at the bottom.</summary>
    public static void Settings() =>
        Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!.GetField("GamepadDisableInstructionsDisplay", any)!.SetValue(null, true);

    /// <summary>Whether the game's lock-on follows an enemy.</summary>
    public static bool LockedOn()
    {
        locked ??= Assembly.GetEntryAssembly()!.GetType("Terraria.GameInput.LockOnHelper")!.GetProperty("Enabled", any)!;
        return (bool)locked.GetValue(null)!;
    }

    private static PropertyInfo? locked, held;
    private static FieldInfo? release, swinging, players, me, menu;
    private static FieldInfo[]? numbers;
    private static int hitting;

    /// <summary>Many weapons and tools swing once per press; on a phone they go on for as long as the
    /// finger stays. The game waits for "released" before it swings again, so tell it that when a
    /// swing is over. Not for what is used up or should happen once (potions, summons, fishing).</summary>
    /// <param name="now">1 the right stick is held, 2 the hit button is.</param>
    public static void KeepHitting(int now)
    {
        hitting = now;
        if (now == 0)
            return;
        if (held == null)
        {
            Assembly game = Assembly.GetEntryAssembly()!;
            Type main = game.GetType("Terraria.Main")!, player = game.GetType("Terraria.Player")!, item = game.GetType("Terraria.Item")!;
            (menu, players, me) = (main.GetField("gameMenu", any)!, main.GetField("player", any)!, main.GetField("myPlayer", any)!);
            (release, swinging) = (player.GetField("releaseUseItem", any)!, player.GetField("itemAnimation", any)!);
            numbers = Array.ConvertAll(new[] { "damage", "pick", "axe", "hammer", "fishingPole", "buffType", "createTile", "createWall" }, n => item.GetField(n, any)!);
            held = player.GetProperty("HeldItem", any)!;
        }
        if ((bool)menu!.GetValue(null)!)
            return;
        object p = ((Array)players!.GetValue(null)!).GetValue((int)me!.GetValue(null)!)!;
        if ((int)swinging!.GetValue(p)! != 0)
            return;
        object it = held.GetValue(p)!;
        int Of(int i) => (int)numbers![i].GetValue(it)!;
        if ((Of(0) > 0 || Of(1) > 0 || Of(2) > 0 || Of(3) > 0) && Of(4) == 0 && Of(5) == 0)
            release!.SetValue(p, true);
    }

    /// <summary>The mouse pointer is hidden ("unless:" in pack.py), as in the Stardew app: a finger needs
    /// none. The exception is the small cross while the right stick aims a tool or a block, to see
    /// where it will go.</summary>
    public static bool HidePointer()
    {
        if ((hitting & 1) == 0 || held == null || (bool)menu!.GetValue(null)!)
            return true;
        object it = held.GetValue(((Array)players!.GetValue(null)!).GetValue((int)me!.GetValue(null)!)!)!;
        int Of(int i) => (int)numbers![i].GetValue(it)!;
        return !(Of(1) > 0 || Of(2) > 0 || Of(3) > 0 || Of(6) >= 0 || Of(7) > 0);
    }

    /// <param name="pressed">Buttons pressed since the last frame; for the zoom buttons, held down.</param>
    /// <param name="pinch">How far two fingers zoomed since then; 1 is not at all.</param>
    public static void Do(int pressed, float pinch)
    {
        if (pressed == 0 && pinch == 1)
            return;
        main ??= Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!;
        if ((bool)main.GetField("gameMenu", any)!.GetValue(null)!)
            return;
        object player = main.GetProperty("LocalPlayer", any)!.GetValue(null)!;
        foreach ((int action, string method) in ofPlayer)
            if ((pressed & action) != 0)
                player.GetType().GetMethod(method, any, Type.EmptyTypes)!.Invoke(player, null);
        float zoom = pinch * ((pressed & ZoomIn) != 0 ? 1.03f : 1) * ((pressed & ZoomOut) != 0 ? 1 / 1.03f : 1);
        if (zoom == 1)
            return;
        // On the full map its zoom, which the game keeps within limits by itself; else the world's.
        bool onMap = (bool)main.GetField("mapFullscreen", any)!.GetValue(null)!;
        FieldInfo field = main.GetField(onMap ? "mapFullscreenScale" : "GameZoomTarget", any)!;
        float value = (float)field.GetValue(null)! * zoom;
        field.SetValue(null, onMap ? value : Math.Clamp(value, 1f, 2f));
    }
}
