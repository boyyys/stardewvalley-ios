// Spreads the game's drawing work evenly over frames.
//
// Every 4th frame the game draws all blocks on the screen again, and every 4th frame it works out
// how much light each of them gets, by its own count. Which frames those are depends on chance, and
// when both land on the same one, that frame takes too long and the picture stutters. Then this
// moves the blocks one frame on, right after the new light is ready.
// Also used by the test on Linux (terraria-scout/client).
using System;
using System.Linq;
using System.Reflection;

public static class Balance
{
    private static FieldInfo? turn, menu, step;
    private static object? engine;
    private static int light = -1;
    private static bool looked;
    public static int Moved { get; private set; }

    // Called before each frame is drawn. The game then adds one to its count and draws the blocks at 3.
    public static void Before()
    {
        if (!looked)
            Look();
        if (light < 0 || (bool)menu!.GetValue(null)!)
            return;
        int count = (int)turn!.GetValue(null)!;
        if (count % 4 == 2 && Convert.ToInt32(step!.GetValue(engine)) == light)
        {
            turn.SetValue(null, count - 1);
            Moved++;
            if (Moved <= 3)
                Console.WriteLine("[host] blocks and light are drawn in different frames now");
        }
    }

    private static void Look()
    {
        looked = true;
        const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Assembly game = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "tModLoader");
        Type main = game.GetType("Terraria.Main")!, lighting = game.GetType("Terraria.Lighting")!, kind = game.GetType("Terraria.Graphics.Light.LightingEngine")!;
        turn = main.GetField("renderCount", any);
        menu = main.GetField("gameMenu", any);
        step = kind.GetFields(any).FirstOrDefault(f => f.FieldType.IsEnum && Enum.GetNames(f.FieldType).Contains("Scan"));
        engine = lighting.GetFields(any).FirstOrDefault(f => f.IsStatic && f.FieldType == kind)?.GetValue(null);
        if (turn != null && menu != null && step != null && engine != null)
            light = Convert.ToInt32(Enum.Parse(step.FieldType, "Scan"));
        else
            Console.WriteLine($"[host] the light engine looks different: {turn != null} {menu != null} {step != null} {engine != null}; {string.Join(", ", kind.GetFields(any).Select(f => f.FieldType.Name + " " + f.Name))}");
    }
}
