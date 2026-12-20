using System.Reflection;
using System.Runtime.InteropServices;

namespace SVMono.GameFixes;

/// <summary>
/// "Mobile style": hides the PC mouse cursor, points tools at the tile the farmer is facing (so the
/// on-screen buttons act where you look, like the phone version), and tells the SwiftUI overlay what
/// is on screen so it only shows controls when they are useful.
/// </summary>
public static partial class MobileTouchController
{
    [DllImport("__Internal", EntryPoint = "sv_touch_get_mobile_style")]
    private static extern int NativeGetMobileStyle();

    [DllImport("__Internal", EntryPoint = "sv_touch_set_ui_context")]
    private static extern void NativeSetUiContext(int context);

    [DllImport("__Internal", EntryPoint = "sv_touch_has_controller")]
    private static extern int NativeHasController();

    [DllImport("__Internal", EntryPoint = "sv_input_push_mouse_move")]
    private static extern void NativeMoveMouse(float normX, float normY);

    // Shared with SVOverlayState.uiContext in SVOverlayHost.swift.
    public const int UiPlaying = 0;    // the player can move (includes fishing, festivals and arcade games)
    public const int UiGameMenu = 1;   // inventory / skills / map / options
    public const int UiOtherMenu = 2;  // shops, chests, dialogue, letters...
    public const int UiNotPlaying = 3; // title screen or loading
    public const int UiCutscene = 4;   // event the player can only watch

    /// <summary>
    /// Remembers whether the current touch began while a menu was open. Menus close on touch-down but
    /// taps count on lift, so without this the tap that closes a menu also sends the farmer walking.
    /// </summary>
    public sealed class TouchMenuTracker
    {
        private int lastDownGeneration;
        private bool menuWasOpen;

        public bool StartedInMenu { get; private set; }

        /// <summary>Call once per game tick, before the game handles input.</summary>
        public void Tick(int downGeneration, bool menuOpen)
        {
            if (downGeneration != lastDownGeneration)
            {
                lastDownGeneration = downGeneration;
                StartedInMenu = menuOpen || menuWasOpen;
            }
            menuWasOpen = menuOpen;
        }
    }

    private const int AimDelayAfterTouch = 4;
    private const int CursorHookGraceTicks = 300;

    private static readonly TouchMenuTracker touchMenuTracker = new();
    private static bool hideGameCursor;
    private static bool cursorHookSeen;
    private static bool setHardwareCursorOption;
    private static int cursorHookWaitTicks;
    private static int lastUiContext = -1;
    private static int aimDelayTicks;
    private static PropertyInfo? facingDirectionProp;
    private static readonly Dictionary<(Type, string), MemberInfo?> boolMemberCache = new();

    /// <summary>
    /// Patched onto every read of Options.hardwareCursor in the game's drawing code. The game skips its
    /// own cursor when that option is on, and iOS has no system cursor, so nothing is drawn.
    /// </summary>
    public static bool HideGameCursor(bool hardwareCursor)
    {
        cursorHookSeen = true;
        return hardwareCursor || hideGameCursor;
    }

    private static void TickMobileStyle(object? activeMenu, int curMode)
    {
        bool mobile = NativeGetMobileStyle() != 0;
        // With a controller the cursor is how you see what's selected, so leave it alone.
        hideGameCursor = mobile && NativeHasController() == 0;
        EnsureCursorHiddenWithoutHook(curMode);

        object? curEvent = getCurrentEventFast != null ? getCurrentEventFast() : currentEventProp?.GetValue(null);
        object? minigame = getCurrentMinigameFast != null ? getCurrentMinigameFast() : currentMinigameProp?.GetValue(null);
        int context = GetUiContext(curMode, activeMenu, curEvent, minigame);
        if (context != lastUiContext)
        {
            lastUiContext = context;
            NativeSetUiContext(context);
        }

        if (hideGameCursor && context == UiPlaying && minigame == null)
            AimAtFacingTile();

        bool targeted = hideGameCursor && context == UiPlaying && activeMenu == null && minigame == null && curEvent == null;
        if (targeted != worldTapsTargeted)
        {
            worldTapsTargeted = targeted;
            NativeSetWorldTapsTargeted(targeted ? 1 : 0);
        }
    }

    [DllImport("__Internal", EntryPoint = "sv_touch_set_world_taps_targeted")]
    private static extern void NativeSetWorldTapsTargeted(int on);

    [DllImport("__Internal", EntryPoint = "sv_touch_click_at")]
    private static extern void NativeClickAt(int x, int y);

    /// <summary>With the mobile style, taps on the game world only do something on purpose.</summary>
    private static bool worldTapsTargeted;
    private static PropertyInfo? activeObjectProp;

    public enum WorldTap { Ignore, ClickHud, Place }

    /// <summary>
    /// What a tap on the game world does with buttons-only controls: press HUD buttons (toolbar, clock,
    /// journal), or put down a held placeable item (furniture, chests, seeds) near the farmer. Anything
    /// else is left to the Tool and Use buttons, so a missed button doesn't swing a tool or pick something up.
    /// </summary>
    public static WorldTap DecideWorldTap(bool overHud, bool holdingPlaceable, int tapTileX, int tapTileY, int playerTileX, int playerTileY)
    {
        if (overHud)
            return WorldTap.ClickHud;
        if (holdingPlaceable && Math.Abs(tapTileX - playerTileX) <= PlaceReach && Math.Abs(tapTileY - playerTileY) <= PlaceReach)
            return WorldTap.Place;
        return WorldTap.Ignore;
    }

    private const int PlaceReach = 2;

    /// <summary>Handles a world tap if taps are targeted. Returns false if the tap should be handled as before.</summary>
    private static bool HandleTargetedWorldTap(float screenX, float screenY)
    {
        if (!worldTapsTargeted)
            return false;
        object? options = GetGameOptions();
        object? player = getPlayerFast != null ? getPlayerFast() : playerProp?.GetValue(null);
        if (options == null || player == null)
            return true;

        float uiScale = GetFloat(options, effectiveUiScaleProp, uiScaleField, 1.0f);
        if (uiScale <= 0.1f) uiScale = 1.0f;
        bool overHud = false;
        if (onScreenMenusField?.GetValue(null) is System.Collections.IEnumerable hudMenus && isWithinBoundsMethod != null)
        {
            foreach (object? menu in hudMenus)
            {
                // The chat box covers the bottom left but isn't something to tap.
                if (menu != null && menu.GetType().Name != "ChatBox"
                    && isWithinBoundsMethod.Invoke(menu, new object[] { (int)(screenX / uiScale), (int)(screenY / uiScale) }) is true)
                {
                    overHud = true;
                    break;
                }
            }
        }

        activeObjectProp ??= player.GetType().GetProperty("ActiveObject", BindingFlags.Public | BindingFlags.Instance);
        object? held = activeObjectProp?.GetValue(player);
        bool placeable = held != null && held.GetType().GetMethod("isPlaceable", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)?.Invoke(held, null) is true;

        int tapTileX = 0, tapTileY = 0, playerTileX = int.MinValue / 2, playerTileY = int.MinValue / 2;
        object? viewport = viewportField?.GetValue(null);
        object? position = characterPosProp?.GetValue(player);
        if (placeable && viewport != null && position != null && vec2XField != null && vec2YField != null)
        {
            float zoom = GetFloat(options, zoomLevelProp, zoomLevelField, 1.0f);
            if (zoom <= 0.1f) zoom = 1.0f;
            int viewX = vpXProp?.GetValue(viewport) is int vx ? vx : 0;
            int viewY = vpYProp?.GetValue(viewport) is int vy ? vy : 0;
            tapTileX = (int)MathF.Floor((screenX / zoom + viewX) / 64f);
            tapTileY = (int)MathF.Floor((screenY / zoom + viewY) / 64f);
            // A farmer's feet are centred 32 px right and 16 px down from Position.
            playerTileX = (int)MathF.Floor(((vec2XField.GetValue(position) is float px ? px : 0f) + 32f) / 64f);
            playerTileY = (int)MathF.Floor(((vec2YField.GetValue(position) is float py ? py : 0f) + 16f) / 64f);
        }

        if (DecideWorldTap(overHud, placeable, tapTileX, tapTileY, playerTileX, playerTileY) != WorldTap.Ignore)
            NativeClickAt((int)screenX, (int)screenY); // the finger already pointed there, so the game aims at the tap
        return true;
    }

    public static int GetUiContext(int gameMode, object? activeMenu, object? currentEvent, object? minigame)
    {
        if (gameMode != 3)
            return UiNotPlaying;
        if (minigame != null)
            return UiPlaying;
        if (activeMenu != null)
        {
            return activeMenu.GetType().Name switch
            {
                "BobberBar" => UiPlaying, // the fishing bar is a menu, but it's played with the tool button
                "GameMenu" => UiGameMenu,
                _ => UiOtherMenu,
            };
        }
        if (currentEvent != null)
        {
            bool? festival = ReadBool(currentEvent, "isFestival");
            bool? playerControl = ReadBool(currentEvent, "playerControlSequence");
            // If neither can be read, keep the controls: being unable to move is worse than clutter.
            if (festival == null && playerControl == null)
                return UiPlaying;
            return festival == true || playerControl == true ? UiPlaying : UiCutscene;
        }
        return UiPlaying;
    }

    /// <summary>
    /// Whether a text box that just became active should open the iPhone keyboard. Boxes the player can
    /// type in sit in a menu; the hidden chat box can also become active while a new farm loads.
    /// </summary>
    public static bool ShouldOpenKeyboard(string boxType, int gameMode, bool menuOpen, bool inCutscene, bool inMinigame)
    {
        if (inMinigame)
            return false;
        if (boxType == "ChatTextBox")
            return gameMode == 3 && !menuOpen && !inCutscene;
        return menuOpen || !inCutscene;
    }

    private static bool ShouldOpenKeyboardFor(object textBox)
    {
        string type = textBox.GetType().Name;
        try
        {
            int mode = ReadGameModeFast();
            bool menu = (getActiveMenuFast != null ? getActiveMenuFast() : activeMenuProp?.GetValue(null)) != null;
            object? curEvent = getCurrentEventFast != null ? getCurrentEventFast() : currentEventProp?.GetValue(null);
            object? minigame = getCurrentMinigameFast != null ? getCurrentMinigameFast() : currentMinigameProp?.GetValue(null);
            bool open = ShouldOpenKeyboard(type, mode, menu, curEvent != null, minigame != null);
            Console.WriteLine($"[SVMono] Text box active: {type} (keyboard={open}, menu={menu}, cutscene={curEvent != null}, minigame={minigame != null})");
            return open;
        }
        catch
        {
            return true; // not being able to type is worse than an extra keyboard
        }
    }

    /// <summary>Reads IKeyboardSubscriber.Selected, or true if it can't be read.</summary>
    private static bool IsTextBoxSelected(object textBox)
    {
        try
        {
            keyboardSelectedProp ??= kbSubscriberProp?.PropertyType.GetProperty("Selected");
            return keyboardSelectedProp?.GetValue(textBox) is not bool selected || selected;
        }
        catch
        {
            return true;
        }
    }

    private static PropertyInfo? keyboardSelectedProp;

    /// <summary>World-pixel centre of the tile in front of a farmer at the given position.</summary>
    public static (float X, float Y) GetFacingTileCenter(float positionX, float positionY, int facingDirection)
    {
        // A farmer's feet are centred 32 px right and 16 px down from Position.
        float tileX = MathF.Floor((positionX + 32f) / 64f);
        float tileY = MathF.Floor((positionY + 16f) / 64f);
        switch (facingDirection)
        {
            case 0: tileY--; break;
            case 1: tileX++; break;
            case 2: tileY++; break;
            case 3: tileX--; break;
        }
        return (tileX * 64f + 32f, tileY * 64f + 32f);
    }

    /// <summary>
    /// The PC game uses tools and places items at the mouse. With no finger on the world, keep the
    /// hidden cursor on the tile in front of the farmer; a tap still acts exactly where it lands.
    /// </summary>
    private static void AimAtFacingTile()
    {
        if (NativeGetActiveFingerCount() != 0 || pendingToolbarUnhoverTicks > 0)
        {
            aimDelayTicks = AimDelayAfterTouch; // let the game finish handling the tap first
            return;
        }
        if (aimDelayTicks > 0)
        {
            aimDelayTicks--;
            return;
        }
        if ((frameTickCounter & 1) != 0 || characterPosProp == null || vec2XField == null || vec2YField == null)
            return;

        object? player = getPlayerFast != null ? getPlayerFast() : playerProp?.GetValue(null);
        object? viewport = viewportField?.GetValue(null);
        object? options = GetGameOptions();
        if (player == null || viewport == null || options == null || farmerUsingToolProp?.GetValue(player) is true)
            return;

        facingDirectionProp ??= player.GetType().GetProperty("FacingDirection", BindingFlags.Public | BindingFlags.Instance);
        object? position = characterPosProp.GetValue(player);
        if (position == null || facingDirectionProp?.GetValue(player) is not int facing)
            return;

        (float worldX, float worldY) = GetFacingTileCenter(
            vec2XField.GetValue(position) is float px ? px : 0f,
            vec2YField.GetValue(position) is float py ? py : 0f,
            facing);

        float zoom = GetFloat(options, zoomLevelProp, zoomLevelField, 1.0f);
        if (zoom <= 0.1f) zoom = 1.0f;
        int viewX = vpXProp?.GetValue(viewport) is int vx ? vx : 0;
        int viewY = vpYProp?.GetValue(viewport) is int vy ? vy : 0;
        NativeGetDrawableSize(out int width, out int height);
        if (width <= 0 || height <= 0)
            return;

        float screenX = (worldX - viewX) * zoom;
        float screenY = (worldY - viewY) * zoom;
        float normX = screenX / width;
        float normY = screenY / height;
        if (normX <= 0f || normX >= 1f || normY <= 0f || normY >= 1f)
            return;
        // Near the top or bottom edge the tile can be behind the toolbar or clock; don't hover those.
        if ((normY > 0.80f || normY < 0.20f) && IsOverHud(options, screenX, screenY))
            return;

        NativeMoveMouse(normX, normY);
    }

    private static bool IsOverHud(object options, float screenX, float screenY)
    {
        if (onScreenMenusField?.GetValue(null) is not System.Collections.IEnumerable hudMenus || isWithinBoundsMethod == null)
            return false;
        float uiScale = GetFloat(options, effectiveUiScaleProp, uiScaleField, 1.0f);
        if (uiScale <= 0.1f) uiScale = 1.0f;
        var point = new object[] { (int)(screenX / uiScale), (int)(screenY / uiScale) };
        foreach (object? menu in hudMenus)
        {
            if (menu != null && isWithinBoundsMethod.Invoke(menu, point) is true)
                return true;
        }
        return false;
    }

    /// <summary>If the game was packaged without the cursor patch, use the game's own setting instead.</summary>
    private static void EnsureCursorHiddenWithoutHook(int curMode)
    {
        if (cursorHookSeen)
            return;
        if (hideGameCursor && !setHardwareCursorOption)
        {
            if (curMode != 3 || ++cursorHookWaitTicks < CursorHookGraceTicks)
                return;
            setHardwareCursorOption = WriteHardwareCursorOption(true);
            cursorHookWaitTicks = 0;
        }
        else if (!hideGameCursor && setHardwareCursorOption)
        {
            setHardwareCursorOption = false;
            WriteHardwareCursorOption(false);
        }
    }

    private static bool WriteHardwareCursorOption(bool value)
    {
        object? options = GetGameOptions();
        if (options == null)
            return false;
        Type type = options.GetType();
        PropertyInfo? prop = type.GetProperty("hardwareCursor", BindingFlags.Public | BindingFlags.Instance);
        FieldInfo? field = type.GetField("hardwareCursor", BindingFlags.Public | BindingFlags.Instance);
        if (prop == null && field == null)
            return false;
        SetBool(options, prop, field, value);
        return true;
    }

    private static bool? ReadBool(object obj, string name)
    {
        Type type = obj.GetType();
        if (!boolMemberCache.TryGetValue((type, name), out MemberInfo? member))
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            member = (MemberInfo?)type.GetProperty(name, flags) ?? type.GetField(name, flags);
            boolMemberCache[(type, name)] = member;
        }
        object? value = member switch
        {
            PropertyInfo p => p.GetValue(obj),
            FieldInfo f => f.GetValue(obj),
            _ => null,
        };
        return value as bool?;
    }
}
