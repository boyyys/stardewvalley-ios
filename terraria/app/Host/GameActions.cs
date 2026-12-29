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

    /// <summary>0 menus, 1 in the world, 2 the inventory or another window is open, 3 the full map.</summary>
    public static int State()
    {
        Find();
        return On(menu!) ? 0 : On(map!) ? 3 : Array.Exists(windows!, On) ? 2 : 1;
    }
    public static bool BagOpen() { Find(); return On(windows![0]); }

    /// <summary>The cross that is moved by hand, not the smart cursor's circle (the game's own switch).</summary>
    public static bool Manual() { Find(); return !On(smart!); }

    /// <summary>Whether a tool or something to place is in hand, for which the exact block matters.</summary>
    public static bool ForBlocks()
    {
        Find();
        return !On(menu!) && (Of(Pick) > 0 || Of(Axe) > 0 || Of(Hammer) > 0 || Of(Block) >= 0 || Of(Wall) > 0);
    }

    /// <summary>Whether the player stands next to something to open or somebody to talk to, so the
    /// hook's button does that instead (the game marks it with a yellow outline).</summary>
    public static bool ToUse() { Find(); return !On(menu!) && On(use!); }

    /// <summary>While the menu to change the touch controls is open the world stands still: with the
    /// game's own auto-pause, which works while a window such as the inventory is open.</summary>
    public static void Wait(bool now)
    {
        if (now == waiting)
            return;
        Find();
        waiting = now;
        if (now)
            pausedBefore = On(pause!);
        pause!.SetValue(null, now || pausedBefore);
    }
    private static bool waiting, pausedBefore;

    private static PropertyInfo? locked, held, padPointer;
    private static FieldInfo? use, pause, release, swinging, players, me, menu, map, smart, pointer, corner, place, wide, x, turns;
    private static FieldInfo[]? numbers, windows;
    private static MethodInfo? turn;
    private const int Damage = 0, Pick = 1, Axe = 2, Hammer = 3, Fishing = 4, Potion = 5, Block = 6, Wall = 7;
    private static int hitting;

    private static void Find()
    {
        if (held != null)
            return;
        Assembly game = Assembly.GetEntryAssembly()!;
        Type main = game.GetType("Terraria.Main")!, player = game.GetType("Terraria.Player")!, item = game.GetType("Terraria.Item")!;
        FieldInfo F(Type t, string name) => t.GetField(name, any) ?? throw new MissingFieldException(t.Name, name);
        (menu, map, players, me, smart) = (F(main, "gameMenu"), F(main, "mapFullscreen"), F(main, "player"), F(main, "myPlayer"), F(main, "SmartCursorWanted_GamePad"));
        (use, pause) = (F(main, "SmartInteractShowingGenuine"), F(main, "autoPause"));
        windows = Array.ConvertAll(new[] { "playerInventory", "ingameOptionsWindow", "inFancyUI", "drawingPlayerChat" }, n => F(main, n));
        (pointer, corner, place, wide) = (F(main, "mouseX"), F(main, "screenPosition"), F(player, "position"), F(player, "width"));
        x = F(corner.FieldType, "X");
        (release, swinging, turns) = (F(player, "releaseUseItem"), F(player, "itemAnimation"), F(item, "useTurn"));
        numbers = Array.ConvertAll(new[] { "damage", "pick", "axe", "hammer", "fishingPole", "buffType", "createTile", "createWall" }, n => F(item, n));
        turn = player.GetMethod("ChangeDir", any, new[] { typeof(int) }) ?? throw new MissingMethodException("ChangeDir");
        padPointer = game.GetType("Terraria.GameInput.PlayerInput+SettingsForUI")!.GetProperty("ShowGamepadCursor", any) ?? throw new MissingMemberException("ShowGamepadCursor");
        held = player.GetProperty("HeldItem", any)!;
    }
    private static bool On(FieldInfo flag) => (bool)flag.GetValue(null)!;
    private static object Me() => ((Array)players!.GetValue(null)!).GetValue((int)me!.GetValue(null)!)!;
    private static int Of(int number) => (int)numbers![number].GetValue(held!.GetValue(Me())!)!;

    /// <summary>Many weapons and tools swing once per press; on a phone they go on for as long as the
    /// finger stays. The game waits for "released" before it swings again, so tell it that when a
    /// swing is over. Not for what is used up or should happen once (potions, summons, fishing).</summary>
    /// <param name="now">1 the right stick is held, 2 the hit button is.</param>
    public static void KeepHitting(int now)
    {
        hitting = now;
        if (now == 0)
            return;
        Find();
        if (On(menu!))
            return;
        object p = Me();
        if ((int)swinging!.GetValue(p)! != 0)
            return;
        if ((Of(Damage) > 0 || Of(Pick) > 0 || Of(Axe) > 0 || Of(Hammer) > 0) && Of(Fishing) == 0 && Of(Potion) == 0)
            release!.SetValue(p, true);
    }

    /// <summary>When a swing or shot starts ("after:" in pack.py): towards where the player aims now. The
    /// game turns the player only by walking, and while a weapon goes on by itself not even then.</summary>
    public static void TurnAtStart()
    {
        if (hitting == 0)
            return;
        Find();
        object p = Me();
        float aim = (int)pointer!.GetValue(null)! + (float)x!.GetValue(corner!.GetValue(null)!)!
            - (float)x.GetValue(place!.GetValue(p)!)! - (int)wide!.GetValue(p)! / 2f;
        if (Math.Abs(aim) > 8)                  // straight up or down: as it is
            turn!.Invoke(p, new object[] { aim > 0 ? 1 : -1 });
    }

    /// <summary>Before each step of using an item: with tools and some swords the game lets walking turn
    /// the player during a swing; aiming comes first.</summary>
    public static void TurnWhile()
    {
        if (hitting == 0)
            return;
        Find();
        object p = Me();
        if ((int)swinging!.GetValue(p)! > 0 && (bool)turns!.GetValue(held!.GetValue(p)!)!)
            TurnAtStart();
    }

    /// <summary>The mouse's arrow is hidden ("unless:" in pack.py), as in the Stardew app: a finger needs
    /// none. The game's pointer for controllers stays while playing: the circle of the smart cursor,
    /// or the cross that is moved by hand.</summary>
    public static bool HidePointer() => State() != 1 || !(bool)padPointer!.GetValue(null)!;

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
