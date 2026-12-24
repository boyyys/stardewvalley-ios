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
