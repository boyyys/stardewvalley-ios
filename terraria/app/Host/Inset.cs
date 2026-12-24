// Moves the game's own interface (hotbar, hearts, minimap, inventory) in from the sides while
// playing, away from a phone's rounded corners and island. The world still fills the screen.
//
// The game draws its interface with one matrix (Main.UIScaleMatrix), and PlayerInput.SetZoom_UI
// gives the interface's code its own screen width and mouse position. So: the matrix also shifts,
// the width shrinks by both margins, and the mouse shifts back. pack.py adds Width and Mouse to the
// end of SetZoom_UI ("adjust:"), and Update runs at the start of each frame.
// Also used by the test on Linux (terraria-scout/client).
using System;
using System.Reflection;

public static class Inset
{
    private static int shift;                 // in the interface's own pixels
    private static float margin = -1, scale;
    private static PropertyInfo? uiScale;
    private static FieldInfo? matrix, offset, inMenu, map;

    public static int Width(int width) => width - 2 * shift;
    public static int Mouse(int x) => x - shift;

    /// <param name="wanted">The margin on each side, in pixels of the picture.</param>
    public static void Update(int wanted)
    {
        if (uiScale == null)
        {
            Type main = Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!;
            const BindingFlags any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            matrix = main.GetField("_uiScaleMatrix", any)!;
            offset = matrix.FieldType.GetField("M41")!;
            inMenu = main.GetField("gameMenu", any)!;
            map = main.GetField("mapFullscreen", any)!;
            uiScale = main.GetProperty("UIScale")!;
        }
        // Menus and the full map use the whole screen.
        float now = (bool)inMenu!.GetValue(null)! || (bool)map!.GetValue(null)! ? 0 : wanted, size = (float)uiScale.GetValue(null)!;
        // The game makes the matrix anew when the size changes.
        if (now == margin && size == scale)
            return;
        object m = matrix!.GetValue(null)!;
        offset!.SetValue(m, now);
        matrix.SetValue(null, m);
        (margin, scale, shift) = (now, size, (int)MathF.Round(now / size));
        Console.WriteLine($"[host] interface {now} pixels in from the sides, size {size}");
    }
}
