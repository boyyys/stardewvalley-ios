using System.Runtime.InteropServices;

namespace SVMono.GameFixes;

/// <summary>
/// Keeps the mine, Skull Cavern and volcano level number (top-left corner, placed by the game's "title
/// safe area") clear of the Dynamic Island and the rounded corners. On PC that area is the whole screen;
/// the patcher (SafeAreaPatcher) passes the safe area that MineShaft and VolcanoDungeon get through
/// <see cref="Adjust"/>, which narrows it by the iPhone's unsafe left and right edges. The rest of the
/// HUD is left alone, so the clock box and journal button take taps where they're drawn.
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
