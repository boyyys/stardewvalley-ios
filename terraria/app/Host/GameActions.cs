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

    // The same numbers as app_frame's flags in native/controls.m
    public const int UpTaken = 32, CanHook = 64, CanRide = 128, CanHeal = 256, CanMana = 512, CanBuff = 1024, CanLock = 2048, CanHit = 4096;
    public const int InReach = 16384, Tool = 32768, Talks = 65536;
    private const int Everything = InReach | CanHook | CanRide | CanHeal | CanMana | CanBuff | CanLock | CanHit;

    /// <summary>What the buttons that come and go could do right now, by the game's own rules, and whether
    /// the game has its own use for up (a rope to climb, gravity to turn round).</summary>
    public static int Possible()
    {
        Find();
        if (On(menu!))
            return 0;
        if (cannotTell)
            return Everything;
        try
        {
            object p = Me();
            if (uses?.Player != p)
                uses = new Uses(p);
            return uses.Now(held!.GetValue(p)!) | (Of(UseStyle) != 0 ? CanHit : 0) | (Of(Pick) > 0 || Of(Axe) > 0 || Of(Hammer) > 0 ? Tool : 0);
        }
        catch (Exception e) when (e is MissingMemberException or InvalidCastException or ArgumentException or TargetInvocationException or NullReferenceException)
        {
            cannotTell = true;                  // a newer tModLoader: then they simply stay
            Console.WriteLine("[app] buttons: can't tell what is usable: " + e);
            return Everything;
        }
    }
    private static Uses? uses;
    private static bool cannotTell;

    private sealed class Uses
    {
        public readonly object Player;
        private readonly Func<object?> hook, mount, heal, mana, food;
        private readonly Func<bool> riding, voidBag, locked;
        private readonly Func<int, bool> worthIt;
        private readonly Func<int, int, bool> rope;
        private readonly FieldInfo life, lifeMost, manaNow, manaMost, delay, dead, cursed, pulley, gravity, gravity2, stack, buff, damage, y;
        private readonly Array items, bag;
        private readonly MethodInfo refresh;
        private readonly MethodInfo? reach;
        private readonly Func<int> talks;
        private readonly FieldInfo sign;
        private readonly PropertyInfo mouse;
        private readonly System.Collections.IList targets;
        private long nextBuff, nextLock;
        private bool canBuff, canLock;

        public Uses(object player)
        {
            Player = player;
            Assembly game = Assembly.GetEntryAssembly()!;
            Type t = player.GetType(), item = game.GetType("Terraria.Item")!, lockOn = game.GetType("Terraria.GameInput.LockOnHelper")!, main = game.GetType("Terraria.Main")!;
            FieldInfo F(Type of, string name) => of.GetField(name, any) ?? throw new MissingFieldException(of.Name, name);
            MethodInfo M(Type of, string name, params Type[] takes) => of.GetMethod(name, any, takes) ?? throw new MissingMethodException(of.Name, name);
            T Call<T>(object? on, MethodInfo m) where T : Delegate => on == null ? m.CreateDelegate<T>() : m.CreateDelegate<T>(on);
            hook = Call<Func<object?>>(player, M(t, "QuickGrapple_GetItemToUse"));
            mount = Call<Func<object?>>(player, M(t, "QuickMount_GetItemToUse"));
            heal = Call<Func<object?>>(player, M(t, "QuickHeal_GetItemToUse"));
            mana = Call<Func<object?>>(player, M(t, "QuickMana_GetItemToUse"));
            food = Call<Func<object?>>(player, M(t, "QuickBuff_PickBestFoodItem"));
            worthIt = Call<Func<int, bool>>(player, M(t, "QuickBuff_ShouldBotherUsingThisBuff", typeof(int)));
            voidBag = Call<Func<bool>>(player, M(t, "useVoidBag"));
            object mounted = F(t, "mount").GetValue(player)!;
            riding = Call<Func<bool>>(mounted, M(mounted.GetType(), "get_Active"));
            rope = Call<Func<int, int, bool>>(null, M(game.GetType("Terraria.WorldGen")!, "IsRope", typeof(int), typeof(int)));
            (life, lifeMost, manaNow, manaMost, delay) = (F(t, "statLife"), F(t, "statLifeMax2"), F(t, "statMana"), F(t, "statManaMax2"), F(t, "potionDelay"));
            (dead, cursed, pulley, gravity, gravity2) = (F(t, "dead"), F(t, "cursed"), F(t, "pulley"), F(t, "gravControl"), F(t, "gravControl2"));
            (stack, buff, damage) = (F(item, "stack"), F(item, "buffType"), F(item, "damage"));
            y = F(corner!.FieldType, "Y");
            items = (Array)F(t, "inventory").GetValue(player)!;
            object bank = F(t, "bank4").GetValue(player)!;
            bag = (Array)F(bank.GetType(), "item").GetValue(bank)!;
            mouse = main.GetProperty("MouseWorld", any) ?? throw new MissingMemberException("Main", "MouseWorld");
            refresh = M(lockOn, "RefreshTargets", mouse.PropertyType, typeof(float));
            targets = (System.Collections.IList)F(lockOn, "_targets").GetValue(null)!;
            locked = Call<Func<bool>>(null, M(lockOn, "get_Enabled"));
            reach = t.GetMethod("IsTargetTileInItemRange", any, new[] { item });
            if (reach == null)
                Console.WriteLine("[app] buttons: this game can't tell what is within reach");
            talks = Call<Func<int>>(player, M(t, "get_talkNPC"));
            sign = F(t, "sign");
        }

        public int Now(object item)
        {
            int I(FieldInfo f) => (int)f.GetValue(Player)!;
            bool B(FieldInfo f) => (bool)f.GetValue(Player)!;
            if (B(dead))
                return 0;
            int can = (hook() != null ? CanHook : 0) | (riding() || mount() != null ? CanRide : 0);
            if (!B(cursed))
            {
                if (I(life) < I(lifeMost) && I(delay) <= 0 && heal() != null) can |= CanHeal;
                if (I(manaNow) < I(manaMost) && mana() != null) can |= CanMana;
                long now = Environment.TickCount64;
                if (now >= nextBuff) { nextBuff = now + 500; canBuff = food() != null || Drinks(items, 58) || (voidBag() && Drinks(bag, bag.Length)); }
                if (canBuff) can |= CanBuff;
            }
            if (Target()) can |= CanLock;
            if (reach == null || (bool)reach.Invoke(Player, new[] { item })!) can |= InReach;
            if (talks() >= 0 || I(sign) >= 0) can |= Talks;
            // Where the game looks for a rope when up is pushed: just above the head; and at the middle.
            object at = place!.GetValue(Player)!;
            int column = (int)((float)x!.GetValue(at)! + (int)wide!.GetValue(Player)! / 2) / 16;
            float top = (float)y.GetValue(at)!;
            if (B(pulley) || B(gravity) || B(gravity2) || rope(column, (int)(top - 8) / 16) || rope(column, (int)(top + 21) / 16)) can |= UpTaken;
            return can;
        }

        // As Player.QuickBuff picks them: whatever gives something the player doesn't have yet. What does
        // damage too calls a helper, and isn't drunk.
        private bool Drinks(Array from, int count)
        {
            for (int i = 0; i < count; i++)
            {
                object? it = from.GetValue(i);
                if (it != null && (int)buff.GetValue(it)! is int kind and > 0 && (int)stack.GetValue(it)! > 0 && (int)damage.GetValue(it)! <= 0 && worthIt(kind))
                    return true;
            }
            return false;
        }

        // The enemies the lock-on could take. Only while it is off: it keeps this list itself.
        private bool Target()
        {
            if (locked())
                return true;
            long now = Environment.TickCount64;
            if (now < nextLock)
                return canLock;
            nextLock = now + 250;
            refresh.Invoke(null, new[] { mouse.GetValue(null), 2000f });
            canLock = targets.Count > 0;
            targets.Clear();
            return canLock;
        }
    }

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
    private const int Damage = 0, Pick = 1, Axe = 2, Hammer = 3, Fishing = 4, Potion = 5, Block = 6, Wall = 7, UseStyle = 8;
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
        numbers = Array.ConvertAll(new[] { "damage", "pick", "axe", "hammer", "fishingPole", "buffType", "createTile", "createWall", "useStyle" }, n => F(item, n));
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
    public static bool HidePointer() => State() != 1 ? !Controller : !(bool)padPointer!.GetValue(null)!;

    /// <summary>Whether a real controller is in use. Then the game's pointer shows what it is on in the
    /// inventory and the menus, and its hints about the buttons are there where they are right.</summary>
    public static bool Controller { get; private set; }
    public static void UseController(bool now)
    {
        if (Controller == now)
            return;
        Controller = now;
        Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!.GetField("GamepadDisableInstructionsDisplay", any)!.SetValue(null, !now);
    }

    /// <summary>With a window open a finger is a mouse. After the joystick the game still takes the player for one
    /// with a controller and minds the pointer itself: the first tap then goes where the pointer was before.
    /// Called before each picture, unless a real controller is in use.</summary>
    /// <param name="window">Whether one is open (State).</param>
    public static void FingerPoints(bool window)
    {
        if (mode == null)
        {
            mode = Assembly.GetEntryAssembly()!.GetType("Terraria.GameInput.PlayerInput")!.GetField("CurrentInputMode", any)!;
            mouse = Enum.Parse(mode.FieldType, "Mouse");
            pad = (int)Enum.Parse(mode.FieldType, "XBoxGamepad");
        }
        if ((int)mode.GetValue(null)! >= pad && (window || BagOpen()))
            mode.SetValue(null, mouse);
    }
    private static FieldInfo? mode;
    private static object? mouse;
    private static int pad;

    /// <summary>With the inventory open: whether the pointer is outside of it, with a tool or something to place on
    /// it or in hand. Then a finger that rests uses that; a right click there would throw it.</summary>
    public static bool Outside()
    {
        if (!BagOpen())
            return false;
        main ??= Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!;
        over ??= players!.FieldType.GetElementType()!.GetField("mouseInterface", any)!;
        carried ??= main.GetField("mouseItem", any)!;
        kind ??= carried.FieldType.GetField("type", any)!;
        object me = Me();
        if (On(menu!) || (bool)over.GetValue(me)!)
            return false;
        object item = carried.GetValue(null)!;
        if ((int)kind.GetValue(item)! <= 0)
            item = held!.GetValue(me)!;
        int It(int number) => (int)numbers![number].GetValue(item)!;
        return It(Pick) > 0 || It(Axe) > 0 || It(Hammer) > 0 || It(Block) >= 0 || It(Wall) > 0;
    }
    private static FieldInfo? over, carried, kind;

    /// <summary>For console.txt: what the first taps in the inventory were on.</summary>
    public static void TellTaps()
    {
        if (told >= 40 || !BagOpen())
            return;
        main ??= Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!;
        left ??= main.GetField("mouseLeft", any)!;
        bool now = On(left);
        if (was)                                    // the last picture was drawn with it
        {
            told++;
            Type input = main.Assembly.GetType("Terraria.GameInput.PlayerInput")!;
            string Name(string item) { object it = main!.GetField(item, any)!.GetValue(null)!; return (string)it.GetType().GetProperty("Name", any)!.GetValue(it)!; }
            Console.WriteLine($"[host] bag: clicked at {input.GetField("MouseX", any)!.GetValue(null)},{input.GetField("MouseY", any)!.GetValue(null)}, on \"{Name("HoverItem")}\", holds \"{Name("mouseItem")}\"");
        }
        was = now && !before;
        before = now;
    }
    private static FieldInfo? left;
    private static bool was, before;
    private static int told;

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
