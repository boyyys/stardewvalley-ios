using Mono.Cecil;
using Mono.Cecil.Cil;
using SVMono.GameFixes;
using SVMono.SmapiPatcher;

namespace SVMono.Tests;

/// <summary>Checks menu dragging against small stand-ins that behave like the game's own menus.</summary>
internal static class MenuDragTests
{
    private static object? cursorItem;
    private static object? currentMenu;

    public static void Run(string fixesPath, Action<bool, string> assert)
    {
        TestRearrange(assert);
        TestChest(assert);
        TestEquipmentAndTrash(assert);
        TestBait(assert);
        TestNothingIsLost(assert);
        TestScrolling(assert);
        TestToolbarSwipe(assert);
        TestModConfigMenu(assert);
        TestDrawPatch(fixesPath, assert);
    }

    private static MenuDrag NewDrag() => new(
        menu => menu is ItemGrabMenu grab ? grab.heldItem : cursorItem,
        () => currentMenu);

    private static void Drag(object menu, (int X, int Y) from, (int X, int Y) to)
    {
        currentMenu = menu;
        MenuDrag drag = NewDrag();
        if (!drag.Begin(menu, from.X, from.Y))
            return;
        drag.Move((from.X + to.X) / 2, (from.Y + to.Y) / 2);
        drag.Drop(to.X, to.Y);
    }

    private static void TestRearrange(Action<bool, string> assert)
    {
        Item axe = new("axe", 1), hoe = new("hoe", 1), wood = new("wood", 10), moreWood = new("wood", 5);
        var page = new InventoryPage(new List<Item?> { axe, null, hoe, wood, moreWood, null });
        List<Item?> bag = page.inventory.actualInventory;
        Drag(page, page.inventory.Slot(0), page.inventory.Slot(1));
        assert(bag[0] == null && bag[1] == axe && cursorItem == null, "Drag: an item moves to an empty slot");
        Drag(page, page.inventory.Slot(1), page.inventory.Slot(2));
        assert(bag[1] == hoe && bag[2] == axe && cursorItem == null, "Drag: dropping on another item swaps them");
        Drag(page, page.inventory.Slot(4), page.inventory.Slot(3));
        assert(bag[3] == wood && wood.Stack == 15 && bag[4] == null, "Drag: dropping on the same kind of item stacks them");
        Drag(page, page.inventory.Slot(3), (5000, 5000));
        assert(bag[3] == wood && cursorItem == null && page.ThrownOnGround == 0, "Drag: dropping outside the menu puts the item back");
        Drag(page, page.inventory.Slot(3), page.inventory.Slot(8));
        assert(bag[3] == wood && cursorItem == null, "Drag: dropping on a locked backpack slot puts the item back");
        Drag(page, page.inventory.Slot(5), page.inventory.Slot(0));
        assert(bag[0] == null && bag.Count(i => i != null) == 3, "Drag: an empty slot can't be dragged");
    }

    private static void TestChest(Action<bool, string> assert)
    {
        Item axe = new("axe", 1), wood = new("wood", 10), stone = new("stone", 3), gem = new("gem", 1);
        var bag = new List<Item?> { axe, wood, null, null, null };
        var chest = new List<Item?> { stone, gem };
        var menu = new ItemGrabMenu(chest, bag);
        Drag(menu, menu.inventory.Slot(1), menu.ItemsToGrabMenu.Slot(7));
        assert(bag[1] == null && chest.Contains(wood) && wood.Stack == 10, "Drag: backpack to chest moves the whole stack");
        menu = (ItemGrabMenu)currentMenu!;
        Drag(menu, menu.ItemsToGrabMenu.Slot(1), menu.inventory.Slot(4));
        assert(bag[4] == gem && bag[1] == null && !chest.Contains(gem), "Drag: chest to backpack lands in the slot you chose");
        menu = (ItemGrabMenu)currentMenu!;
        Drag(menu, menu.ItemsToGrabMenu.Slot(0), menu.inventory.Slot(0));
        assert(bag[0] == axe && bag[1] == stone && !chest.Contains(stone), "Drag: chest to a taken slot uses the first free one");
        menu = (ItemGrabMenu)currentMenu!;
        Drag(menu, menu.inventory.Slot(0), menu.inventory.Slot(3));
        assert(bag[0] == null && bag[3] == axe, "Drag: the backpack can be rearranged while a chest is open");
        Drag(menu, menu.inventory.Slot(3), (5000, 5000));
        assert(bag[3] == axe && !chest.Contains(axe), "Drag: letting go outside a chest changes nothing");
        Drag(menu, menu.ItemsToGrabMenu.Slot(0), menu.ItemsToGrabMenu.Slot(5));
        assert(chest.Count == 1 && chest[0] == wood, "Drag: dropping a chest item back in the chest changes nothing");

        var full = new List<Item?> { new("a", 1), new("b", 1) };
        var fullChest = new List<Item?> { gem };
        var fullMenu = new ItemGrabMenu(fullChest, full);
        Drag(fullMenu, fullMenu.ItemsToGrabMenu.Slot(0), fullMenu.inventory.Slot(1));
        assert(fullChest.Contains(gem) && full.Count == 2 && !full.Contains(gem) && ((ItemGrabMenu)currentMenu!).heldItem == null,
            "Drag: with a full backpack the item stays in the chest");
    }

    private static void TestEquipmentAndTrash(Action<bool, string> assert)
    {
        Item hat = new("hat", 1), oldHat = new("hat2", 1), wood = new("wood", 10);
        var page = new InventoryPage(new List<Item?> { hat, wood }) { WornHat = oldHat };
        List<Item?> bag = page.inventory.actualInventory;
        Drag(page, page.inventory.Slot(0), page.HatSlot);
        assert(page.WornHat == hat && bag[0] == oldHat && cursorItem == null, "Drag: wearing a hat puts the old one in its place");
        Drag(page, page.inventory.Slot(1), page.HatSlot);
        assert(page.WornHat == hat && bag[1] == wood && cursorItem == null, "Drag: something that isn't a hat goes back");
        Drag(page, page.inventory.Slot(1), page.TrashSpot);
        assert(bag[1] == null && page.Trashed == wood, "Drag: dropping on the trash can throws the item away");
    }

    private static void TestBait(Action<bool, string> assert)
    {
        var rod = new FishingRod();
        Item bait = new("bait", 20), moreBait = new("bait", 990), magnet = new("bait-magnet", 5), wood = new("wood", 10);
        var page = new InventoryPage(new List<Item?> { rod, bait, moreBait, magnet, wood });
        List<Item?> bag = page.inventory.actualInventory;
        Drag(page, page.inventory.Slot(1), page.inventory.Slot(0));
        assert(rod.Attached == bait && bag[0] == rod && bag[1] == null, "Drag: bait dropped on a rod is attached");
        Drag(page, page.inventory.Slot(2), page.inventory.Slot(0));
        assert(rod.Attached!.Stack == 999 && bag[0] == rod && bag[2] == moreBait && moreBait.Stack == 11, "Drag: extra bait tops up the rod and the rest goes back");
        Drag(page, page.inventory.Slot(3), page.inventory.Slot(0));
        assert(rod.Attached == magnet && bag[0] == rod && bag[3] == bait, "Drag: different bait swaps with what's on the rod");
        Drag(page, page.inventory.Slot(4), page.inventory.Slot(0));
        assert(rod.Attached == magnet && bag[0] == wood && bag[4] == rod, "Drag: something a rod can't hold just swaps places");
    }

    private static void TestToolbarSwipe(Action<bool, string> assert)
    {
        var swipe = new MobileTouchController.ToolbarSwipe();
        swipe.Begin(300, 600);
        assert(swipe.Move(310, 590) == 0 && swipe.Active, "Toolbar: a tap with a little wobble isn't a swipe");
        assert(swipe.Move(305, 500) == 1 && swipe.Move(305, 300) == 0, "Toolbar: swiping up shows the next row, once per swipe");
        swipe.Begin(300, 600);
        assert(swipe.Move(400, 610) == -1, "Toolbar: swiping right shows the previous row");
        assert(swipe.Move(0, 0) == 0, "Toolbar: nothing happens without a touch on the toolbar");
    }

    private static void TestModConfigMenu(Action<bool, string> assert)
    {
        var list = new ModConfigMenu();
        currentMenu = list;
        assert(MenuDrag.ModeFor(list) == MenuDrag.ModeList && MenuDrag.WorksOutsideGame(list), "Mod config: its menus can be swiped, also on the title screen");
        assert(MenuDrag.CanScrollFrom(list, 400, 300) && !MenuDrag.CanScrollFrom(list, 400, 40) && !MenuDrag.CanScrollFrom(list, 1500, 300),
            "Mod config: only the list scrolls; the search box and scrollbar work as before");
        MenuDrag drag = NewDrag();
        assert(drag.Begin(list, 400, 500, 405, 470) && drag.Active == MenuDrag.Kind.Scroll, "Mod config: an upward swipe scrolls");
        for (int y = 470; y >= 300; y -= 10)
            drag.Move(400, y);
        drag.Drop(400, 300);
        assert(list.Table.Row == 4, $"Mod config: the list follows the finger (row {list.Table.Row})");
        assert(!NewDrag().Begin(list, 400, 500, 460, 505), "Mod config: a sideways drag is left for sliders");

        var page = new SpecificModConfigMenu { Binding = true };
        assert(!MenuDrag.CanScrollFrom(page, 400, 300), "Mod config: no scrolling while it waits for a key");
        page.Binding = false;
        assert(MenuDrag.CanScrollFrom(page, 400, 300), "Mod config: a mod's settings page scrolls too");
    }

    private static void TestNothingIsLost(Action<bool, string> assert)
    {
        // A long run of random drags between a backpack and a chest must never lose or copy anything.
        var random = new Random(1);
        var bag = new List<Item?>();
        var chest = new List<Item?>();
        string[] names = { "wood", "stone", "axe", "gem", "egg" };
        for (int i = 0; i < 12; i++)
            bag.Add(i % 3 == 2 ? null : new Item(names[random.Next(names.Length)], random.Next(1, 600)));
        for (int i = 0; i < 9; i++)
            chest.Add(new Item(names[random.Next(names.Length)], random.Next(1, 600)));

        Dictionary<string, int> Count() => bag.Concat(chest).Where(i => i != null).GroupBy(i => i!.Name).ToDictionary(g => g.Key, g => g.Sum(i => i!.Stack));
        Dictionary<string, int> before = Count();
        bool same = true;
        currentMenu = new ItemGrabMenu(chest, bag);
        for (int i = 0; i < 5000 && same; i++)
        {
            var menu = (ItemGrabMenu)currentMenu!;
            (int, int) Anywhere() => (random.Next(0, 900), random.Next(0, 700));
            (int, int) from = random.Next(2) == 0 ? menu.inventory.Slot(random.Next(12)) : menu.ItemsToGrabMenu.Slot(random.Next(12));
            (int, int) to = random.Next(4) switch
            {
                0 => Anywhere(),
                1 => menu.ItemsToGrabMenu.Slot(random.Next(12)),
                _ => menu.inventory.Slot(random.Next(12)),
            };
            Drag(menu, from, to);
            Dictionary<string, int> after = Count();
            same = ((ItemGrabMenu)currentMenu!).heldItem == null && after.Count == before.Count && before.All(p => after.TryGetValue(p.Key, out int n) && n == p.Value);
        }
        assert(same, "Drag: 5000 random drags never lose or copy an item");
    }

    private static void TestScrolling(Action<bool, string> assert)
    {
        var shop = new ShopMenu();
        currentMenu = shop;
        MenuDrag drag = NewDrag();
        assert(drag.Begin(shop, 100, 250) && drag.Active == MenuDrag.Kind.Scroll, "Swipe: starts on a shop's list");
        for (int y = 250; y >= 50; y -= 5)
            drag.Move(100, y);
        drag.Drop(100, 50);
        assert(shop.Scrolled == -3 && shop.Clicks == 0 && shop.LastWheel == -120, $"Swipe: moving up scrolls down the shop without buying (scrolled {shop.Scrolled})");
        assert(!drag.Begin(shop, 2000, 250), "Swipe: the rest of the shop works as before");

        var options = new OptionsPage();
        assert(MenuDrag.CanScrollFrom(options, 50, 120), "Swipe: option rows can be swiped");
        assert(!MenuDrag.CanScrollFrom(options, 50, 20), "Swipe: a slider still gets held and dragged");
        assert(MenuDrag.CanScrollFrom(options, 350, 20), "Swipe: the space beside a slider can be swiped");
        assert(!MenuDrag.CanScrollFrom(options, 900, 20), "Swipe: buttons outside the list react right away");
        assert(MenuDrag.ModeFor(null) == MenuDrag.ModeNone && MenuDrag.ModeFor(new object()) == MenuDrag.ModeNone
            && MenuDrag.ModeFor(options) == MenuDrag.ModeList && MenuDrag.ModeFor(shop) == MenuDrag.ModeItems, "Drag: only known menus are affected");
    }

    private static void TestDrawPatch(string fixesPath, Action<bool, string> assert)
    {
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("MenuDrawTestGame", new Version(1, 0)), "MenuDrawTestGame", ModuleKind.Dll);
        ModuleDefinition mod = asm.MainModule;
        var batch = new TypeDefinition("Test", "SpriteBatch", TypeAttributes.Public | TypeAttributes.Class, mod.TypeSystem.Object);
        mod.Types.Add(batch);
        MethodDefinition AddMenu(string name)
        {
            var type = new TypeDefinition("StardewValley.Menus", name, TypeAttributes.Public | TypeAttributes.Class, mod.TypeSystem.Object);
            mod.Types.Add(type);
            var draw = new MethodDefinition("draw", MethodAttributes.Public | MethodAttributes.HideBySig, mod.TypeSystem.Void);
            draw.Parameters.Add(new ParameterDefinition("b", ParameterAttributes.None, batch));
            type.Methods.Add(draw);
            ILProcessor il = draw.Body.GetILProcessor();
            Instruction lastReturn = il.Create(OpCodes.Ret); // reached by a jump and an early return before it
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Brfalse, lastReturn);
            il.Emit(OpCodes.Ret);
            il.Append(lastReturn);
            return draw;
        }
        MethodDefinition gameMenu = AddMenu("GameMenu"), grabMenu = AddMenu("ItemGrabMenu");

        using var fixesAsm = AssemblyDefinition.ReadAssembly(fixesPath);
        int patched = MenuDragPatcher.PatchMenuDraw(mod, fixesAsm.MainModule.GetType("SVMono.GameFixes.MobileTouchController"));
        assert(patched == 2, $"MenuDragPatcher found both menus (patched {patched})");
        foreach (MethodDefinition draw in new[] { gameMenu, grabMenu })
        {
            List<Instruction> code = draw.Body.Instructions.ToList();
            List<Instruction> returns = code.Where(i => i.OpCode == OpCodes.Ret).ToList();
            assert(returns.Count == 2 && returns.All(r => r.Previous?.Operand is MethodReference { Name: "OnMenuDrawn" }), "MenuDragPatcher runs before every return");
            var jump = (Instruction)code.First(i => i.OpCode.FlowControl == FlowControl.Cond_Branch).Operand;
            assert(jump.OpCode == OpCodes.Ldarg_0 && jump.Next.OpCode == OpCodes.Ldarg_1 && jump.Next.Next.Operand is MethodReference, "MenuDragPatcher keeps jumps pointing at the new code");
        }
        using var output = new MemoryStream();
        asm.Write(output);
        assert(output.Length > 0, "MenuDragPatcher output can be saved");
    }

    // ---- Stand-ins for the game's types -------------------------------------

#pragma warning disable CS0649, IDE1006
    private class Item(string name, int stack)
    {
        public readonly string Name = name;
        public int Stack = stack;
    }

    private sealed class FishingRod() : Item("rod", 1)
    {
        public Item? Attached;

        public Item? attach(Item item)
        {
            if (Attached != null && Attached.Name == item.Name)
            {
                int moved = Math.Min(item.Stack, 999 - Attached.Stack);
                Attached.Stack += moved;
                item.Stack -= moved;
                return item.Stack > 0 ? item : null;
            }
            Item? old = Attached;
            Attached = item;
            return old;
        }
    }

    private struct Rectangle(int x, int y, int width, int height)
    {
        public int X = x, Y = y, Width = width, Height = height;
        public readonly bool Contains(int px, int py) => px >= X && px < X + Width && py >= Y && py < Y + Height;
    }

    private sealed class ClickableComponent(Rectangle bounds)
    {
        public Rectangle bounds = bounds;
    }

    private sealed class InventoryMenu
    {
        public List<ClickableComponent> inventory = new();
        public List<Item?> actualInventory;

        public InventoryMenu(int top, List<Item?> items)
        {
            actualInventory = items;
            for (int i = 0; i < 12; i++)
                inventory.Add(new ClickableComponent(new Rectangle(100 + i * 64, top, 64, 64)));
        }

        public (int X, int Y) Slot(int i) => (inventory[i].bounds.X + 20, inventory[i].bounds.Y + 40);

        private int IndexAt(int x, int y) => inventory.FindIndex(c => c.bounds.Contains(x, y));

        public Item? getItemAt(int x, int y)
        {
            int i = IndexAt(x, y);
            return i >= 0 && i < actualInventory.Count ? actualInventory[i] : null;
        }

        public Item? rightClick(int x, int y, Item? toAddTo, bool playSound = true, bool onlyCheckToolAttachments = false) =>
            getItemAt(x, y) is FishingRod rod && toAddTo != null && toAddTo.Name.StartsWith("bait") ? rod.attach(toAddTo) : toAddTo;

        public Item? leftClick(int x, int y, Item? toPlace, bool playSound = true)
        {
            int i = IndexAt(x, y);
            if (i < 0 || i >= actualInventory.Count)
                return toPlace;
            Item? there = actualInventory[i];
            if (there == null)
            {
                actualInventory[i] = toPlace;
                return null;
            }
            if (toPlace == null)
            {
                actualInventory[i] = null;
                return there;
            }
            if (there.Name == toPlace.Name)
            {
                int moved = Math.Min(toPlace.Stack, 999 - there.Stack);
                there.Stack += moved;
                toPlace.Stack -= moved;
                return toPlace.Stack > 0 ? toPlace : null;
            }
            actualInventory[i] = toPlace;
            return there;
        }
    }

    private sealed class InventoryPage(List<Item?> items)
    {
        public InventoryMenu inventory = new(400, items);
        public List<ClickableComponent> equipmentIcons = new() { new(new Rectangle(100, 600, 64, 64)) };
        public ClickableComponent trashCan = new(new Rectangle(1000, 400, 64, 104));
        public Item? WornHat, Trashed;
        public int ThrownOnGround;

        public (int, int) HatSlot => (130, 630);
        public (int, int) TrashSpot => (1030, 450);

        public void receiveLeftClick(int x, int y, bool playSound = true)
        {
            var held = (Item?)cursorItem;
            if (equipmentIcons[0].bounds.Contains(x, y) && (held == null || held.Name.StartsWith("hat")))
            {
                (cursorItem, WornHat) = (WornHat, held);
                return;
            }
            cursorItem = held = inventory.leftClick(x, y, held, playSound);
            if (held != null && trashCan.bounds.Contains(x, y))
            {
                Trashed = held;
                cursorItem = null;
            }
            else if (held != null && x > 2000)
            {
                ThrownOnGround++;
                cursorItem = null;
            }
        }
    }

    /// <summary>A chest: tapping an item sends it across, then the game opens a fresh menu.</summary>
    private sealed class ItemGrabMenu(List<Item?> chest, List<Item?> bag)
    {
        public InventoryMenu ItemsToGrabMenu = new(100, chest);
        public InventoryMenu inventory = new(400, bag);
        public bool showReceivingMenu = true;
        public Item? heldItem { get; set; }

        public void receiveLeftClick(int x, int y, bool playSound = true)
        {
            if (heldItem == null && inventory.getItemAt(x, y) is { } mine)
            {
                int room = chest.Count < 12 ? int.MaxValue : chest.Where(i => i!.Name == mine.Name).Sum(i => 999 - i!.Stack);
                if (room < mine.Stack)
                    return;
                bag[bag.IndexOf(mine)] = null;
                Add(chest, mine, canGrow: true);
                currentMenu = new ItemGrabMenu(chest, bag);
            }
            else if (heldItem == null && ItemsToGrabMenu.getItemAt(x, y) is { } theirs)
            {
                chest.Remove(theirs);
                int room = bag.Contains(null) ? int.MaxValue : bag.Where(i => i!.Name == theirs.Name).Sum(i => 999 - i!.Stack);
                if (room < theirs.Stack)
                {
                    heldItem = theirs; // stays on the cursor
                    return;
                }
                Add(bag, theirs, canGrow: false);
                currentMenu = new ItemGrabMenu(chest, bag);
            }
            else if (heldItem != null)
            {
                Add(chest, heldItem, canGrow: true);
                heldItem = null;
                currentMenu = new ItemGrabMenu(chest, bag);
            }
        }

        private static void Add(List<Item?> list, Item item, bool canGrow)
        {
            foreach (Item? same in list.Where(i => i != null && i.Name == item.Name))
            {
                int moved = Math.Min(item.Stack, 999 - same!.Stack);
                same.Stack += moved;
                item.Stack -= moved;
                if (item.Stack == 0)
                    return;
            }
            if (canGrow)
                list.Add(item);
            else
                list[list.IndexOf(null)] = item;
        }
    }

    private sealed class ShopMenu
    {
        public List<ClickableComponent> forSaleButtons = Enumerable.Range(0, 4).Select(i => new ClickableComponent(new Rectangle(0, i * 100, 800, 100))).ToList();
        public int Scrolled, Clicks, LastWheel;
        public void receiveScrollWheelAction(int direction)
        {
            Scrolled += Math.Sign(direction);
            LastWheel = direction;
        }
        public void receiveLeftClick(int x, int y, bool playSound = true) => Clicks++;
    }

    private sealed class ConfigTable
    {
        public int Row;
        public Rectangle Bounds => new(200, 114, 800, 500);
        public int RowHeight => 50;
        public void ScrollBy(int rows) => Row = Math.Max(0, Row + rows);
    }

    private sealed class ModConfigMenu
    {
        public readonly ConfigTable Table = new();
        public void receiveScrollWheelAction(int direction) => Table.ScrollBy(direction / -120);
    }

    private sealed class SpecificModConfigMenu
    {
        private readonly ConfigTable Table = new();
        public bool Binding;
        private bool IsBindingKey => Binding;
        public void receiveScrollWheelAction(int direction) => Table.ScrollBy(direction / -120);
    }

    private sealed class OptionsSlider
    {
        public Rectangle bounds = new(10, 5, 200, 40);
    }

    private sealed class OptionsCheckbox
    {
        public Rectangle bounds = new(10, 5, 40, 40);
    }

    private sealed class OptionsPage
    {
        public List<ClickableComponent> optionSlots = Enumerable.Range(0, 2).Select(i => new ClickableComponent(new Rectangle(0, i * 100, 800, 100))).ToList();
        public List<object> options = new() { new OptionsCheckbox(), new OptionsSlider(), new OptionsCheckbox() };
        public int currentItemIndex = 1;
    }
#pragma warning restore CS0649, IDE1006
}
