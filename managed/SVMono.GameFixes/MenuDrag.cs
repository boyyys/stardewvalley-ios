using System.Collections;
using System.Reflection;

namespace SVMono.GameFixes;

/// <summary>
/// Phone-style dragging in the PC menus: drag items between a chest and the backpack, rearrange the
/// backpack, drop items on equipment slots or the trash, and swipe lists to scroll them.
///
/// Nothing is picked up while the finger is moving; the move happens in one go on release, using the
/// game's own click handlers. Closing the menu or cancelling halfway therefore can't lose or copy an item.
/// </summary>
public sealed class MenuDrag
{
    public const int ModeNone = 0, ModeItems = 1, ModeList = 2;

    public enum Kind { None, Item, Scroll }

    private readonly Func<object, object?> getHeldItem;
    private readonly Func<object?> getCurrentMenu;
    private object? sourceGrid;
    private int startX, startY, rowHeight;
    private float scrollCarry;

    /// <param name="getHeldItem">The item currently on the cursor for a menu, if any.</param>
    /// <param name="getCurrentMenu">The menu (or game menu page) on screen right now.</param>
    public MenuDrag(Func<object, object?> getHeldItem, Func<object?> getCurrentMenu)
    {
        this.getHeldItem = getHeldItem;
        this.getCurrentMenu = getCurrentMenu;
    }

    public Kind Active { get; private set; }
    public object? Menu { get; private set; }
    public object? Item { get; private set; }
    public int X { get; private set; }
    public int Y { get; private set; }

    public static int ModeFor(object? menu) => menu?.GetType().Name switch
    {
        "ItemGrabMenu" or "InventoryPage" or "CraftingPage" or "ShopMenu" => ModeItems,
        "OptionsPage" or "SocialPage" or "AnimalPage" or "ModConfigMenu" or "SpecificModConfigMenu" => ModeList,
        _ => ModeNone,
    };

    /// <summary>Whether the menu can be swiped on the title screen too (Generic Mod Config Menu opens there).</summary>
    public static bool WorksOutsideGame(object? menu) => menu != null && IsModConfigMenu(menu);

    private static bool IsModConfigMenu(object menu) => menu.GetType().Name is "ModConfigMenu" or "SpecificModConfigMenu";

    /// <summary>Whether a swipe starting here scrolls a list (rather than pressing something in it).</summary>
    public static bool CanScrollFrom(object menu, int x, int y) => GetScrollRowHeight(menu, x, y) > 0;

    /// <summary>
    /// Starts a drag from the given point, the finger now being at (nowX, nowY) if known. Returns false
    /// if there's nothing to drag there.
    /// </summary>
    public bool Begin(object menu, int x, int y, int nowX = int.MinValue, int nowY = int.MinValue)
    {
        Cancel();
        int height = GetScrollRowHeight(menu, x, y);
        // Mod config pages mix sliders into their list: a sideways drag moves the slider instead.
        if (height > 0 && IsModConfigMenu(menu) && nowX != int.MinValue && Math.Abs(nowX - x) > Math.Abs(nowY - y))
            return false;
        if (height > 0)
        {
            rowHeight = height;
            scrollCarry = 0;
            Start(Kind.Scroll, menu, x, y);
            return true;
        }

        if (menu.GetType().Name is not ("ItemGrabMenu" or "InventoryPage" or "CraftingPage"))
            return false;
        if (getHeldItem(menu) != null)
            return false; // already carrying something: let the game place it

        foreach (object grid in GetGrids(menu))
        {
            object? item = ItemAt(grid, x, y);
            if (item == null)
                continue;
            sourceGrid = grid;
            Item = item;
            Start(Kind.Item, menu, x, y);
            return true;
        }
        return false;
    }

    public void Move(int x, int y)
    {
        if (Active == Kind.Scroll)
        {
            scrollCarry += y - Y;
            // Mod config rows are short, so they scroll one row per row of finger travel.
            float step = Math.Max(24f, rowHeight * (IsModConfigMenu(Menu!) ? 1f : 0.6f));
            while (Math.Abs(scrollCarry) >= step)
            {
                int direction = scrollCarry > 0 ? 1 : -1; // the list follows the finger
                Call(Menu!, "receiveScrollWheelAction", direction * 120); // one mouse wheel notch
                scrollCarry -= direction * step;
            }
        }
        X = x;
        Y = y;
    }

    /// <summary>Finishes the drag at the given point.</summary>
    public void Drop(int x, int y)
    {
        try
        {
            if (Active == Kind.Scroll)
                Move(x, y);
            else if (Active == Kind.Item)
                DropItem(Menu!, sourceGrid!, Item!, x, y);
        }
        finally
        {
            Cancel();
        }
    }

    public void Cancel()
    {
        Active = Kind.None;
        Menu = null;
        Item = null;
        sourceGrid = null;
    }

    private void Start(Kind kind, object menu, int x, int y)
    {
        Active = kind;
        Menu = menu;
        startX = X = x;
        startY = Y = y;
    }

    private void DropItem(object menu, object source, object item, int x, int y)
    {
        if (menu.GetType().Name == "InventoryPage" && IsOverEquipmentOrTrash(menu, x, y))
        {
            Click(menu, startX, startY);
            if (getHeldItem(menu) != null)
                Click(menu, x, y);
            if (getHeldItem(menu) != null)
                Click(menu, startX, startY); // not accepted, or swapped with what was worn there
            return;
        }

        object? backpack = GetField(menu, "inventory");
        object? target = FindGrid(menu, x, y);

        if (target != null && ReferenceEquals(target, source))
        {
            // Chests keep their items packed together in order, so only the backpack can be rearranged.
            if (ReferenceEquals(source, backpack) && FindSlot(source, x, y) is { } slot)
                MoveWithinGrid(source, startX, startY, slot.CenterX, slot.CenterY);
            return;
        }

        if (target != null)
        {
            Box? wantedSlot = ReferenceEquals(target, backpack) ? FindSlot(target, x, y) : null;
            if (wantedSlot is { } wanted && ItemAt(target, wanted.CenterX, wanted.CenterY) != null)
                wantedSlot = null; // taken: let the game choose, like a tap does

            Click(menu, startX, startY); // the game sends a tapped item to the other side
            if (ReferenceEquals(getCurrentMenu(), menu) && getHeldItem(menu) != null)
                Click(menu, startX, startY); // it didn't fit: put it back

            if (wantedSlot is { } to)
            {
                foreach (Box from in GetSlots(target))
                {
                    if (!ReferenceEquals(ItemAt(target, from.CenterX, from.CenterY), item))
                        continue;
                    if (from.X != to.X || from.Y != to.Y)
                        MoveWithinGrid(target, from.CenterX, from.CenterY, to.CenterX, to.CenterY);
                    break;
                }
            }
            return;
        }

        // Anywhere else: leave everything where it was.
    }

    /// <summary>
    /// Moves an item to another slot of the same grid, swapping or stacking like the game does. Whatever
    /// is left over goes back to the first slot.
    /// </summary>
    private static void MoveWithinGrid(object grid, int fromX, int fromY, int toX, int toY)
    {
        if (fromX == toX && fromY == toY)
            return;
        object? held = GridClick(grid, fromX, fromY, null);
        if (held == null)
            return;
        try
        {
            if (TryAttach(grid, toX, toY, held, out object? leftOver))
                held = leftOver; // bait or tackle went onto the rod; anything it replaced goes back
            else
                held = GridClick(grid, toX, toY, held);
        }
        finally
        {
            if (held != null)
                held = GridClick(grid, fromX, fromY, held);
            if (held != null)
            {
                foreach (Box slot in GetSlots(grid))
                {
                    if (held == null)
                        break;
                    if (ItemAt(grid, slot.CenterX, slot.CenterY) == null)
                        held = GridClick(grid, slot.CenterX, slot.CenterY, held);
                }
            }
        }
    }

    /// <summary>
    /// Attaches bait, tackle or ammo when it's dropped on a tool that takes it, using the game's own
    /// right-click rule for attachments. Returns false if nothing was attached.
    /// </summary>
    private static bool TryAttach(object grid, int x, int y, object held, out object? leftOver)
    {
        leftOver = held;
        object? target = ItemAt(grid, x, y);
        if (target == null || FindMethod(target.GetType(), "attach", 1) == null || FindMethod(grid.GetType(), "rightClick", 5) == null)
            return false;
        int before = GetStack(held);
        leftOver = Call(grid, "rightClick", x, y, held, true, true);
        return !ReferenceEquals(leftOver, held) || GetStack(held) != before;
    }

    private static int GetStack(object item) =>
        (item.GetType().GetProperty("Stack")?.GetValue(item) ?? GetField(item, "Stack")) is int stack ? stack : 1;

    private static IEnumerable<object> GetGrids(object menu)
    {
        object? other = GetField(menu, "ItemsToGrabMenu");
        if (other != null && GetField(menu, "showReceivingMenu") is not false)
            yield return other;
        object? backpack = GetField(menu, "inventory");
        if (backpack != null && GetField(backpack, "actualInventory") != null)
            yield return backpack;
    }

    /// <summary>The grid under a point, or the nearest one if the finger landed just outside it.</summary>
    private static object? FindGrid(object menu, int x, int y)
    {
        object? best = null;
        int bestDistance = 33;
        foreach (object grid in GetGrids(menu))
        {
            int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
            foreach (Box slot in GetSlots(grid))
            {
                left = Math.Min(left, slot.X);
                top = Math.Min(top, slot.Y);
                right = Math.Max(right, slot.X + slot.Width);
                bottom = Math.Max(bottom, slot.Y + slot.Height);
            }
            if (left == int.MaxValue)
                continue;
            int dx = Math.Max(0, Math.Max(left - x, x - right)), dy = Math.Max(0, Math.Max(top - y, y - bottom));
            int distance = Math.Max(dx, dy);
            if (distance < bestDistance)
            {
                best = grid;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>The slot under a point, or the closest one if the finger landed just beside it.</summary>
    private static Box? FindSlot(object grid, int x, int y)
    {
        Box? best = null;
        double bestDistance = 56;
        foreach (Box slot in GetSlots(grid))
        {
            if (slot.Contains(x, y))
                return slot;
            double distance = Math.Sqrt(Math.Pow(x - slot.CenterX, 2) + Math.Pow(y - slot.CenterY, 2));
            if (distance < bestDistance)
            {
                best = slot;
                bestDistance = distance;
            }
        }
        return best;
    }

    private static IEnumerable<Box> GetSlots(object grid)
    {
        if (GetField(grid, "inventory") is not IEnumerable slots)
            yield break;
        foreach (object? slot in slots)
        {
            if (slot != null && TryGetBounds(slot, out Box bounds))
                yield return bounds;
        }
    }

    private static bool IsOverEquipmentOrTrash(object page, int x, int y)
    {
        if (GetField(page, "trashCan") is { } trash && TryGetBounds(trash, out Box trashBounds) && trashBounds.Contains(x, y))
            return true;
        if (GetField(page, "equipmentIcons") is IEnumerable icons)
        {
            foreach (object? icon in icons)
            {
                if (icon != null && TryGetBounds(icon, out Box bounds) && bounds.Contains(x, y))
                    return true;
            }
        }
        return false;
    }

    private static int GetScrollRowHeight(object menu, int x, int y)
    {
        if (IsModConfigMenu(menu))
            return GetModConfigRowHeight(menu, x, y);
        string? rowsField = menu.GetType().Name switch
        {
            "ShopMenu" => "forSaleButtons",
            "OptionsPage" => "optionSlots",
            "SocialPage" or "AnimalPage" => "characterSlots",
            _ => null,
        };
        if (rowsField == null || GetField(menu, rowsField) is not IEnumerable rows)
            return 0;

        int index = 0;
        foreach (object? row in rows)
        {
            if (row != null && TryGetBounds(row, out Box bounds) && bounds.Contains(x, y))
                return IsHeldControl(menu, index, x - bounds.X, y - bounds.Y) ? 0 : bounds.Height;
            index++;
        }
        return 0;
    }

    /// <summary>Generic Mod Config Menu: anywhere in its list, unless a dropdown or key prompt is open.</summary>
    private static int GetModConfigRowHeight(object menu, int x, int y)
    {
        if (GetMember(menu, "IsBindingKey") is true)
            return 0;
        Type? dropdown = menu.GetType().Assembly.GetType("SpaceShared.UI.Dropdown");
        if (dropdown?.GetField("ActiveDropdown", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) != null)
            return 0;
        object? table = GetMember(menu, "Table");
        object? rect = table != null ? GetMember(table, "Bounds") : null;
        if (rect == null || !TryReadRectangle(rect, out Box bounds) || !bounds.Contains(x, y))
            return 0;
        return GetMember(table!, "RowHeight") is int height && height > 0 ? height : 50;
    }

    /// <summary>Sliders and dropdowns on the options page need the finger held down on them.</summary>
    private static bool IsHeldControl(object menu, int row, int x, int y)
    {
        if (GetField(menu, "options") is not IList options || GetField(menu, "currentItemIndex") is not int first)
            return false;
        int index = first + row;
        if (index < 0 || index >= options.Count || options[index] is not { } option)
            return false;
        string type = option.GetType().Name;
        return (type.Contains("Slider", StringComparison.Ordinal) || type.Contains("DropDown", StringComparison.Ordinal))
            && TryGetBounds(option, out Box bounds) && bounds.Contains(x, y);
    }

    private static object? ItemAt(object grid, int x, int y) => Call(grid, "getItemAt", x, y);

    private static object? GridClick(object grid, int x, int y, object? toPlace) => Call(grid, "leftClick", x, y, toPlace, true);

    private static void Click(object menu, int x, int y) => Call(menu, "receiveLeftClick", x, y, true);

    private static object? Call(object target, string name, params object?[] args)
    {
        MethodInfo method = FindMethod(target.GetType(), name, args.Length)
            ?? throw new MissingMethodException(target.GetType().Name, name);
        return method.Invoke(target, args);
    }

    private static readonly Dictionary<(Type, string, int), MethodInfo?> MethodCache = new();
    private static readonly Dictionary<(Type, string), FieldInfo?> FieldCache = new();

    private static MethodInfo? FindMethod(Type type, string name, int parameterCount)
    {
        var key = (type, name, parameterCount);
        if (!MethodCache.TryGetValue(key, out MethodInfo? method))
        {
            method = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == parameterCount);
            MethodCache[key] = method;
        }
        return method;
    }

    private static object? GetField(object target, string name)
    {
        var key = (target.GetType(), name);
        if (!FieldCache.TryGetValue(key, out FieldInfo? field))
        {
            for (Type? t = target.GetType(); t != null && field == null; t = t.BaseType)
                field = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            FieldCache[key] = field;
        }
        return field?.GetValue(target);
    }

    private static bool TryGetBounds(object component, out Box box)
    {
        box = default;
        object? rect = GetField(component, "bounds");
        return rect != null && TryReadRectangle(rect, out box);
    }

    private static bool TryReadRectangle(object rect, out Box box)
    {
        box = default;
        if (GetField(rect, "X") is not int x || GetField(rect, "Y") is not int y
            || GetField(rect, "Width") is not int width || GetField(rect, "Height") is not int height)
            return false;
        box = new Box(x, y, width, height);
        return true;
    }

    /// <summary>Reads a field or property, public or not.</summary>
    private static object? GetMember(object target, string name)
    {
        object? value = GetField(target, name);
        if (value != null)
            return value;
        for (Type? t = target.GetType(); t != null; t = t.BaseType)
        {
            PropertyInfo? property = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (property != null && property.GetIndexParameters().Length == 0)
                return property.GetValue(target);
        }
        return null;
    }

    private readonly record struct Box(int X, int Y, int Width, int Height)
    {
        public int CenterX => X + Width / 2;
        public int CenterY => Y + Height / 2;
        public bool Contains(int x, int y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
    }
}
