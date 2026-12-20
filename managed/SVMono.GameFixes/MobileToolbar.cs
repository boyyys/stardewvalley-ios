using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SVMono.GameFixes;

/// <summary>Phone touches outside menus: swiping the toolbar to change rows and a buzz when a fish bites.</summary>
public static partial class MobileTouchController
{
    [DllImport("__Internal", EntryPoint = "sv_touch_cancel_press")]
    private static extern void NativeCancelPress();

    [DllImport("__Internal", EntryPoint = "sv_overlay_haptic_alert")]
    private static extern void NativeHapticAlert();

    /// <summary>Recognises one swipe per touch. Up or left is the next row, down or right the previous one.</summary>
    public sealed class ToolbarSwipe
    {
        private const int MinDistance = 72;
        private int startX, startY;

        public bool Active { get; private set; }

        public void Begin(int x, int y)
        {
            Active = true;
            startX = x;
            startY = y;
        }

        public void Cancel() => Active = false;

        /// <summary>Returns 1 for the next row, -1 for the previous row, or 0 if it isn't a swipe (yet).</summary>
        public int Move(int x, int y)
        {
            if (!Active)
                return 0;
            int dx = x - startX, dy = y - startY;
            int main = Math.Abs(dx) > Math.Abs(dy) ? dx : dy;
            if (Math.Abs(main) < MinDistance)
                return 0;
            Active = false;
            return main < 0 ? 1 : -1;
        }
    }

    private static readonly ToolbarSwipe toolbarSwipe = new();
    private static int toolbarSwipeDownGeneration;
    private static int toolIndexBeforeSwipe;
    private static PropertyInfo? currentToolIndexProp;
    private static MethodInfo? shiftToolbarMethod;
    private static bool fishWasBiting;

    private static void TickToolbarSwipe(object? activeMenu, int curMode)
    {
        int downGeneration = NativeGetTouchDownGeneration();
        bool newTouch = downGeneration != toolbarSwipeDownGeneration;
        toolbarSwipeDownGeneration = downGeneration;
        if (curMode != 3 || activeMenu != null || NativeGetActiveFingerCount() != 1)
        {
            toolbarSwipe.Cancel();
            return;
        }
        if (!newTouch && !toolbarSwipe.Active)
            return;

        object? options = GetGameOptions();
        object? player = getPlayerFast != null ? getPlayerFast() : playerProp?.GetValue(null);
        if (options == null || player == null)
            return;
        float uiScale = GetFloat(options, effectiveUiScaleProp, uiScaleField, 1.0f);
        if (uiScale <= 0.1f) uiScale = 1.0f;
        NativeGetMousePos(out int mouseX, out int mouseY);
        int x = (int)(mouseX / uiScale), y = (int)(mouseY / uiScale);
        currentToolIndexProp ??= player.GetType().GetProperty("CurrentToolIndex", BindingFlags.Public | BindingFlags.Instance);

        if (newTouch)
        {
            toolbarSwipe.Cancel();
            if (IsOverToolbar(x, y) && currentToolIndexProp?.GetValue(player) is int index)
            {
                toolIndexBeforeSwipe = index;
                toolbarSwipe.Begin(x, y);
            }
            return;
        }

        int direction = toolbarSwipe.Move(x, y);
        if (direction == 0)
            return;
        // The touch also pressed a slot: let go of it and keep the slot that was selected before.
        NativeCancelPress();
        currentToolIndexProp?.SetValue(player, toolIndexBeforeSwipe);
        shiftToolbarMethod ??= player.GetType().GetMethod("shiftToolbar", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(bool) }, null);
        shiftToolbarMethod?.Invoke(player, new object[] { direction > 0 });
    }

    private static bool IsOverToolbar(int uiX, int uiY)
    {
        if (onScreenMenusField?.GetValue(null) is not IEnumerable hudMenus || isWithinBoundsMethod == null)
            return false;
        foreach (object? menu in hudMenus)
        {
            if (menu != null && menu.GetType().Name == "Toolbar" && isWithinBoundsMethod.Invoke(menu, new object[] { uiX, uiY }) is true)
                return true;
        }
        return false;
    }

    private static void TickFishBite(int curMode)
    {
        object? player = curMode == 3 ? (getPlayerFast != null ? getPlayerFast() : playerProp?.GetValue(null)) : null;
        object? tool = player != null ? farmerCurrentToolProp?.GetValue(player) : null;
        bool biting = tool != null && tool.GetType().Name == "FishingRod" && GetFieldValue(tool, "isNibbling") is true;
        if (biting && !fishWasBiting)
            NativeHapticAlert();
        fishWasBiting = biting;
    }
}
