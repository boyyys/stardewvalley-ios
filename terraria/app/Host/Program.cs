// The .NET side of the iPhone app: starts tModLoader the way its own launcher does.
// native/main.m has prepared the folders and calls Run on the main thread.
using System;
using System.Reflection;
using System.Runtime.InteropServices;

public static class TerrariaHost
{
    [UnmanagedCallersOnly]
    public static int Run()
    {
        try
        {
            StartupHook.Initialize();           // MonoMod's hooks through the interpreter
            string saves = Environment.GetEnvironmentVariable("TERRARIA_SAVES") ?? throw new InvalidOperationException("TERRARIA_SAVES");
            Assembly game = Assembly.Load("tModLoader");
            Assembly.SetEntryAssembly(game);
            MethodInfo main = game.EntryPoint ?? throw new MissingMethodException("tModLoader has no entry point");
            main.Invoke(null, new object[] { new[] { "-console", "-tmlsavedirectory", saves } });
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("[host] tModLoader stopped: " + e);
            return 1;
        }
    }

    /// <summary>tModLoader asks "Windows, Linux or macOS?" and gives up on anything else. iOS is a
    /// relative of macOS, so pack.py sends those questions here. The check that the owner has
    /// Terraria (InstallVerifier) stays as it is and compares with the Mac version's program.</summary>
    public static bool IsOSPlatform(OSPlatform platform) => platform == OSPlatform.OSX;

    /// <summary>Where FNA looks for the game's files. On iOS it asks SDL, which names the app itself;
    /// tModLoader expects its own folder, as on a computer (main.m makes it the current one).</summary>
    public static string BasePath() => Environment.CurrentDirectory + "/";

    /// <summary>Called at the start of every frame (Main.DoDraw): shows the touch controls while playing.</summary>
    public static void Frame()
    {
        if (frame == 0)
            InterfaceSize();
        Actions();
        if (frame % 60 == 0)
            margin = app_inset_lines(720);
        Inset.Update(margin);
        if (frame++ % 4 != 0)
            return;
        bool typing = Environment.TickCount64 - lastTyping < 400;
        if (typing != keyboard)
        {
            keyboard = typing;
            if (typing) SDL_StartTextInput(); else SDL_StopTextInput();
        }
        inMenu ??= Flag("gameMenu");
        map ??= Flag("mapFullscreen");
        windows ??= new[] { Flag("playerInventory"), Flag("ingameOptionsWindow"), Flag("inFancyUI"), Flag("drawingPlayerChat") };
        app_frame((bool)inMenu.GetValue(null)! ? 0 : (bool)map.GetValue(null)! ? 3 : Array.Exists(windows, w => (bool)w.GetValue(null)!) ? 2 : 1);
    }

    /// <summary>The touch buttons for things without a controller button, and zooming with two fingers.</summary>
    private static unsafe void Actions()
    {
        float pinch = 1;
        int pressed = app_actions(&pinch);
        if ((pressed == 0 && pinch == 1) || (bool)(inMenu ??= Flag("gameMenu")).GetValue(null)!)
            return;
        Type main = Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!;
        if ((pressed & 7) != 0)
        {
            object player = main.GetProperty("LocalPlayer")!.GetValue(null)!;
            string[] names = { "QuickHeal", "QuickMana", "QuickBuff" };
            for (int i = 0; i < names.Length; i++)
                if ((pressed & 1 << i) != 0)
                    player.GetType().GetMethod(names[i], Type.EmptyTypes)!.Invoke(player, null);
        }
        bool onMap = (bool)(map ??= Flag("mapFullscreen")).GetValue(null)!;
        float zoom = pinch * ((pressed & 8) != 0 ? 1.03f : 1) * ((pressed & 16) != 0 ? 1 / 1.03f : 1);
        if (zoom == 1)
            return;
        // The game keeps the map's zoom within its limits by itself.
        FieldInfo field = main.GetField(onMap ? "mapFullscreenScale" : "GameZoomTarget")!;
        float value = (float)field.GetValue(null)! * zoom;
        field.SetValue(null, onMap ? value : Math.Clamp(value, 1f, 2f));
    }

    private static int margin;
    private static FieldInfo? map;
    [DllImport("libcoreclr")] private static extern unsafe int app_actions(float* pinch);
    [DllImport("libcoreclr")] private static extern int app_inset_lines(int height);

    /// <summary>The game picks its first interface size from the height of the display. iOS gives that
    /// in points, about 400, so the game takes it for a tiny monitor and draws the hotbar, the text and
    /// the map at half size. Full size suits the 720 lines it draws here; the game's own setting for it
    /// still works, except for that smallest value. Called when the game has read its settings, before
    /// it draws its first screen, and once more with the first frame.</summary>
    public static void InterfaceSize()
    {
        PropertyInfo scale = Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!.GetProperty("UIScale")!;
        float before = (float)scale.GetValue(null)!;
        if (before < 0.55f)
            scale.SetValue(null, 1f);
        Console.WriteLine($"[host] interface size {before} -> {scale.GetValue(null)}");
    }

    /// <summary>Called before the game reads its settings. It starts with its smallest size, 800 x
    /// 720, which makes everything as large as possible on a phone; make the smallest width fit the
    /// screen's shape, or FNA stretches the picture. FNA scales it up to the whole screen.</summary>
    public static void ScreenSize()
    {
        int width = app_screen_width(720);
        Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!.GetField("minScreenW")!.SetValue(null, width);
        Console.WriteLine($"[host] screen {width} x 720");
    }

    [DllImport("libcoreclr")] private static extern int app_screen_width(int height);

    /// <summary>Called every frame (Main.HandleIME), after the game has decided whether it takes text.
    /// It never asks for a keyboard, since computers have one; Frame shows iOS's.</summary>
    public static void Typing()
    {
        writing ??= Assembly.GetEntryAssembly()!.GetType("Terraria.GameInput.PlayerInput")!.GetField("WritingText")!;
        if ((bool)writing.GetValue(null)!)
            lastTyping = Environment.TickCount64;
    }

    private static FieldInfo? writing;

    private static long lastTyping = -1000;
    private static bool keyboard;
    [DllImport("SDL2")] private static extern void SDL_StartTextInput();
    [DllImport("SDL2")] private static extern void SDL_StopTextInput();

    private static int frame;
    private static FieldInfo? inMenu;
    private static FieldInfo[]? windows;
    private static FieldInfo Flag(string name) => Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!
        .GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static) ?? throw new MissingFieldException(name);

    [DllImport("libcoreclr")] private static extern void app_frame(int playing);

    /// <summary>iOS has no text colours; the exception would keep tModLoader's error box from showing.</summary>
    public static void SetColor(ConsoleColor color) { }
    public static void ResetColor() { }

    /// <summary>.NET can't tell how much memory a process uses on iOS; asking is an exception, which
    /// would stop tModLoader when it has loaded the mods. This is what iOS counts for its limit.</summary>
    public static long Memory(System.Diagnostics.Process process) => app_memory();
    public static System.Diagnostics.Process[] NoProcesses() => Array.Empty<System.Diagnostics.Process>();
    [DllImport("libcoreclr")] private static extern long app_memory();

    /// <summary>tModLoader opens links by starting the browser, which an app can't do on iOS.</summary>
    public static System.Diagnostics.Process? Open(string program, string arguments)
    {
        string link = arguments.Trim('"');
        Console.WriteLine($"[host] open {link}");
        if (link.StartsWith("https://", StringComparison.Ordinal) || link.StartsWith("http://", StringComparison.Ordinal))
            SDL_OpenURL(link);
        return null;
    }

    [DllImport("SDL2")] private static extern int SDL_OpenURL([MarshalAs(UnmanagedType.LPUTF8Str)] string url);
}
