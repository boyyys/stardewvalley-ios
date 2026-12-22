using System.Runtime.InteropServices;

namespace SVMono.GameFixes;

/// <summary>
/// Keeps text the game places by its "title safe area" (the mine and Skull Cavern level number in the
/// top-left corner, and other screen-edge HUD) clear of the Dynamic Island and the rounded corners.
/// On PC that area is the whole screen; the patcher (SafeAreaPatcher) makes the game's
/// GetTitleSafeArea pass its result through <see cref="Adjust"/>, which narrows it by the iPhone's
/// unsafe left and right edges.
/// </summary>
public static class SafeArea
{
    [DllImport("__Internal", EntryPoint = "sv_bridge_get_safe_area_fraction")]
    private static extern void NativeGetSafeAreaFraction(out float left, out float right);

    private static float leftFraction, rightFraction;
    private static long nextRefresh;

    /// <summary>For tests and other platforms: set the edges instead of asking iOS.</summary>
    public static Func<(float Left, float Right)>? EdgeSource { get; set; }

    /// <summary>Narrows the rectangle (x, y, width, height) by the unsafe left and right edges.</summary>
    public static void Adjust(ref int x, ref int y, ref int width, ref int height)
    {
        (float left, float right) = Edges();
        if (left <= 0 && right <= 0)
            return;
        int insetLeft = (int)MathF.Round(width * left);
        int insetRight = (int)MathF.Round(width * right);
        if (insetLeft + insetRight >= width / 2)
            return; // nonsense values; leave the game's area alone
        x += insetLeft;
        width -= insetLeft + insetRight;
    }

    private static (float, float) Edges()
    {
        if (EdgeSource != null)
            return EdgeSource();
        long now = Environment.TickCount64;
        if (now >= nextRefresh)
        {
            nextRefresh = now + 1000; // the edges only change when the phone turns
            try
            {
                NativeGetSafeAreaFraction(out leftFraction, out rightFraction);
            }
            catch
            {
                leftFraction = rightFraction = 0;
                nextRefresh = long.MaxValue; // not on iOS
            }
        }
        return (leftFraction, rightFraction);
    }
}
