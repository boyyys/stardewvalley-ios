// Moves the game's own interface (hotbar, hearts, minimap, inventory) in from the sides while
// playing, away from a phone's rounded corners and island. The world still fills the screen.
//
// The game draws its interface with one matrix (Main.UIScaleMatrix), and PlayerInput.SetZoom_UI
// gives the interface's code its own screen width and mouse position. So: the matrix also shifts,
// the width shrinks by both margins, and the mouse shifts back. pack.py adds Width and Mouse to the
// end of SetZoom_UI ("adjust:"), and Update runs at the start of each frame.
// With a controller the game puts the pointer on a slot itself, by the interface's own measure: then it
// must not shift back, or it is a slot and a half too far left.
// Also used by the test on Linux (terraria-scout/client).
using System;
using System.Reflection;

public static class Inset
{
    private static int shift;                 // in the interface's own pixels
    private static float margin = -1, scale;
    private static PropertyInfo? uiScale;
    private static FieldInfo? matrix, offset, inMenu, map, onSlots;
    private static bool placed;               // by the game, on a slot
    private static int told;

    public static int Width(int width) => width - 2 * shift;
    public static int Mouse(int x) => placed ? x : x - shift;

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
            onSlots = main.Assembly.GetType("Terraria.UI.Gamepad.UILinkPointNavigator")!.GetField("InUse", any)!;
        }
        placed = (bool)onSlots!.GetValue(null)!;
        // Menus and the full map use the whole screen.
        float now = (bool)inMenu!.GetValue(null)! || (bool)map!.GetValue(null)! ? 0 : wanted, size = (float)uiScale.GetValue(null)!;
        // The game makes the matrix anew when its size is set, also to what it was: then the interface is back
        // at the edge, while the finger would still be taken for one that is further in.
        object m = matrix!.GetValue(null)!;
        bool same = now == margin && size == scale;
        if (same && (float)offset!.GetValue(m)! == now)
            return;
        offset!.SetValue(m, now);
        matrix.SetValue(null, m);
        (margin, scale, shift) = (now, size, (int)MathF.Round(now / size));
        if (told++ < 60)
            Console.WriteLine($"[host] interface {now} pixels in from the sides, size {size}{(same ? "; the game had put it back to the edge" : "")}");
    }
}
