using System.Reflection;
using System.Runtime.InteropServices;

namespace SVMono.GameFixes;

/// <summary>Connects finger drags from the touch layer to <see cref="MenuDrag"/> and draws the dragged item.</summary>
public static partial class MobileTouchController
{
    [DllImport("__Internal", EntryPoint = "sv_touch_set_menu_drag_mode")]
    private static extern void NativeSetMenuDragMode(int mode);

    [DllImport("__Internal", EntryPoint = "sv_touch_get_menu_drag")]
    private static extern int NativeGetMenuDrag(out int startX, out int startY, out int x, out int y);

    [DllImport("__Internal", EntryPoint = "sv_touch_answer_menu_drag")]
    private static extern void NativeAnswerMenuDrag(int answer);

    // Must match the SV_DRAG_ values in sdl_shim.m.
    private const int DragIdle = 0, DragPressed = 1, DragStarted = 2, DragReleased = 4;
    private const int AnswerNotHandled = 0, AnswerItem = 1, AnswerScroll = 2;

    private static readonly MenuDrag menuDrag = new(GetHeldItem, GetCurrentMenuPage);
    private static int lastMenuDragMode = -1;
    private static bool menuDragCancelled;
    private static bool menuDragErrorLogged;
    private static PropertyInfo? cursorSlotItemProp;
    private static MethodInfo? drawInMenuMethod;

    private static void TickMenuDrag(object? effectiveMenu, int curMode)
    {
        object? menu = GetMenuPage(effectiveMenu);
        if (menu != null && menu.GetType().Name == "TitleMenu")
            menu = menu.GetType().GetField("subMenu", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        if (curMode != 3 && !MenuDrag.WorksOutsideGame(menu))
            menu = null;
        int mode = MenuDrag.ModeFor(menu);
        if (mode != lastMenuDragMode)
        {
            lastMenuDragMode = mode;
            NativeSetMenuDragMode(mode);
        }

        int phase = NativeGetMenuDrag(out int startX, out int startY, out int x, out int y);
        if (phase == DragIdle)
        {
            menuDrag.Cancel();
            menuDragCancelled = false;
            return;
        }

        object? options = GetGameOptions();
        float uiScale = options != null ? GetFloat(options, effectiveUiScaleProp, uiScaleField, 1.0f) : 1.0f;
        if (uiScale <= 0.1f) uiScale = 1.0f;
        startX = (int)(startX / uiScale);
        startY = (int)(startY / uiScale);
        x = (int)(x / uiScale);
        y = (int)(y / uiScale);

        try
        {
            if (phase == DragPressed)
            {
                if (menu == null || !MenuDrag.CanScrollFrom(menu, startX, startY))
                    NativeAnswerMenuDrag(AnswerNotHandled);
                return;
            }

            if (menuDrag.Active == MenuDrag.Kind.None && !menuDragCancelled)
            {
                if (menu == null || !menuDrag.Begin(menu, startX, startY, x, y))
                {
                    NativeAnswerMenuDrag(AnswerNotHandled);
                    return;
                }
                if (phase == DragStarted)
                    NativeAnswerMenuDrag(menuDrag.Active == MenuDrag.Kind.Item ? AnswerItem : AnswerScroll);
            }
            else if (menuDrag.Active != MenuDrag.Kind.None && !ReferenceEquals(menuDrag.Menu, menu))
            {
                menuDrag.Cancel(); // the menu closed or changed under the finger
                menuDragCancelled = true;
            }

            if (phase == DragReleased)
            {
                int answer = menuDrag.Active == MenuDrag.Kind.Item ? AnswerItem : AnswerScroll;
                NativeAnswerMenuDrag(answer);
                menuDragCancelled = false;
                menuDrag.Drop(x, y);
            }
            else if (menuDrag.Active != MenuDrag.Kind.None)
            {
                menuDrag.Move(x, y);
            }
        }
        catch (Exception ex)
        {
            menuDrag.Cancel();
            menuDragCancelled = phase != DragReleased;
            if (!menuDragErrorLogged)
            {
                menuDragErrorLogged = true;
                Console.WriteLine($"[SVMono] Menu drag failed: {(ex as TargetInvocationException)?.InnerException ?? ex}");
            }
        }
    }

    private static object? GetMenuPage(object? menu) =>
        menu != null && menu.GetType().Name == "GameMenu" ? GetGameMenuCurrentPage(menu) : menu;

    private static object? GetCurrentMenuPage()
    {
        object? menu = GetMenuPage(ResolveEffectiveMenu(getActiveMenuFast != null ? getActiveMenuFast() : activeMenuProp?.GetValue(null)));
        if (menu != null && menu.GetType().Name == "TitleMenu")
            menu = menu.GetType().GetField("subMenu", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) ?? menu;
        return menu;
    }

    private static object? GetHeldItem(object menu)
    {
        if (menu.GetType().Name == "InventoryPage")
        {
            object? player = getPlayerFast != null ? getPlayerFast() : playerProp?.GetValue(null);
            if (player == null)
                return null;
            cursorSlotItemProp ??= player.GetType().GetProperty("CursorSlotItem", BindingFlags.Public | BindingFlags.Instance);
            return cursorSlotItemProp?.GetValue(player);
        }
        PropertyInfo? held = menu.GetType().GetProperty("heldItem", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return held != null ? held.GetValue(menu) : GetFieldValue(menu, "heldItem");
    }

    /// <summary>Patched into the end of GameMenu.draw and ItemGrabMenu.draw: shows the dragged item by the finger.</summary>
    public static void OnMenuDrawn(object? menu, object? spriteBatch)
    {
        object? item = menuDrag.Item;
        if (item == null || spriteBatch == null)
            return;
        try
        {
            drawInMenuMethod ??= item.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "drawInMenu" && m.GetParameters().Length == 3)?.GetBaseDefinition();
            if (drawInMenuMethod == null)
                return;
            // Items are drawn 64 pixels wide; sit a little above the fingertip so it stays visible.
            object? position = Activator.CreateInstance(drawInMenuMethod.GetParameters()[1].ParameterType, menuDrag.X - 32f, menuDrag.Y - 72f);
            drawInMenuMethod.Invoke(item, new[] { spriteBatch, position, 1f });
        }
        catch
        {
            // Only the preview is affected.
        }
    }
}
