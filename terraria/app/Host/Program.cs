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
    private static int possible;
    private static bool window;
    public static void Frame()
    {
        if (frame == 0)
            InterfaceSize();
        StartScreen();
        if (app_hidden() != 0)
            Hidden();
        unsafe
        {
            float pinch = 1;
            int now = app_actions(&pinch);
            GameActions.Do(now, pinch);
            pressed |= now;
        }
        GameActions.KeepHitting(app_hitting());
        if (frame == 0)
            GameActions.Settings();
        Pace.DrawBegins();
        if (frame % 60 == 0)
            margin = app_inset_lines(720);
        if (app_controller() != 3)
            GameActions.FingerPoints(window);
        Inset.Update(margin);
        GameActions.TellTaps();
        if (window)
            app_outside(GameActions.Outside() ? 1 : 0);
        if (frame % 20 == 0)
            Cleanup.Check((int)(app_memory() >> 20), app_memory_left());
        if (frame++ % 4 != 0)
            return;
        Keyboard((pressed & 64) != 0);
        pressed = 0;
        int state = GameActions.State();
        window = state == 2;
        GameActions.UseController(state != 1 && app_controller() == 3);
        if (state == 1)
            possible = GameActions.Possible();
        app_frame(state, possible | (GameActions.BagOpen() ? 1 : 0) | (GameActions.LockedOn() ? 2 : 0)
            | (GameActions.Manual() ? 4 : 0) | (GameActions.ForBlocks() ? 8 : 0) | (GameActions.ToUse() ? 16 : 0));
        GameActions.Wait(app_editing() != 0);
    }

    // The player went to another app or locked the phone. Drawing has to stop there, and iOS may close
    // the app without a word before he returns, so this is the moment to save, the way the game's own
    // autosave does it (that one comes every ten minutes). In a multiplayer game only the character is
    // this player's to save.
    private static void Hidden()
    {
        inMenu ??= Flag("gameMenu");
        bool playing = !(bool)inMenu.GetValue(null)!;
        Console.WriteLine($"[host] in the background{(playing ? ", saving" : "")}");
        for (uint device = 2; device < 8; device++)
            SDL_PauseAudioDevice(device, 1);
        app_more_time(1);
        if (playing)
            try
            {
                Type world = Assembly.GetEntryAssembly()!.GetType("Terraria.WorldGen")!;
                world.GetMethod("saveToonWhilePlaying", Type.EmptyTypes)!.Invoke(null, null);
                if ((int)Flag("netMode").GetValue(null)! == 0)
                    world.GetMethod("saveAndPlay", Type.EmptyTypes)!.Invoke(null, null);
            }
            catch (Exception e)
            {
                Console.WriteLine("[host] not saved: " + e);
            }
        long start = Environment.TickCount64;
        bool time = true;
        while (app_hidden() != 0)
        {
            if (time && Environment.TickCount64 - start > (playing ? 20000 : 2000))
            {
                app_more_time(0);                       // iOS stops everything here until he returns
                time = false;
            }
            app_rest();
        }
        app_more_time(0);
        for (uint device = 2; device < 8; device++)
            SDL_PauseAudioDevice(device, 0);
        Console.WriteLine($"[host] back after {(Environment.TickCount64 - start) / 1000} s");
    }

    [DllImport("libcoreclr")] private static extern int app_hidden();
    [DllImport("libcoreclr")] private static extern void app_more_time(int wanted);
    [DllImport("libcoreclr")] private static extern void app_rest();
    [DllImport("SDL2")] private static extern void SDL_PauseAudioDevice(uint device, int pause);

    private static int margin;
    [DllImport("libcoreclr")] private static extern unsafe int app_actions(float* pinch);
    [DllImport("libcoreclr")] private static extern int app_inset_lines(int height);
    [DllImport("libcoreclr")] private static extern void app_outside(int now);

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

    /// <summary>Until its start screen (the Re-Logic picture) is over, the game takes the window's size
    /// for the picture's. On a phone the window is counted in points, fewer than the picture has
    /// pixels, so the start screen was small and in a corner. Give it the picture's size.</summary>
    public static void StartScreen()
    {
        if (started)
            return;
        Type main = Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!;
        FieldInfo width = main.GetField("screenWidth")!, height = main.GetField("screenHeight")!;
        started = !(bool)main.GetField("showSplash")!.GetValue(null)!;
        object graphics = main.GetField("graphics")!.GetValue(null)!;
        object device = graphics.GetType().GetProperty("GraphicsDevice")!.GetValue(graphics)!;
        object view = device.GetType().GetProperty("Viewport")!.GetValue(device)!;
        int w = (int)view.GetType().GetProperty("Width")!.GetValue(view)!, h = (int)view.GetType().GetProperty("Height")!.GetValue(view)!;
        if ((int)width.GetValue(null)! == w && (int)height.GetValue(null)! == h)
            return;
        Console.WriteLine($"[host] start screen: {width.GetValue(null)} x {height.GetValue(null)}, now {w} x {h}");
        width.SetValue(null, w);
        height.SetValue(null, h);
        Assembly.GetEntryAssembly()!.GetType("Terraria.GameInput.PlayerInput")!.GetMethod("CacheOriginalScreenDimensions")!.Invoke(null, null);
    }
    private static bool started;

    /// <summary>Called every frame (Main.HandleIME), after the game has decided whether it takes text.
    /// It never asks for a keyboard, since computers have one; Frame shows iOS's.</summary>
    public static void Typing()
    {
        writing ??= Assembly.GetEntryAssembly()!.GetType("Terraria.GameInput.PlayerInput")!.GetField("WritingText")!;
        if ((bool)writing.GetValue(null)!)
            lastTyping = Environment.TickCount64;
    }

    /// <summary>Called by the search box of tModLoader's mod lists (UIInputTextField), which takes text
    /// all the time it is on the screen, without being tapped.</summary>
    public static void SearchBox() => lastSearchBox = Environment.TickCount64;

    // The keyboard covers half of a phone's screen. It comes up by itself where the game waits for
    // text (names, chat, signs), but not for a search box that is merely there. The button switches it
    // on and off in both cases, and so does the keyboard's own Return key for off.
    private static void Keyboard(bool tapped)
    {
        long now = Environment.TickCount64;
        int kind = now - lastTyping > 400 ? 0 : now - lastSearchBox < 400 ? 1 : 2;
        if (kind != textKind)
        {
            Console.WriteLine($"[host] text: {(kind == 0 ? "no" : kind == 1 ? "a search box, keyboard on request" : "yes, keyboard")}");
            app_typing(textKind = kind);
            wanted = kind == 2;
        }
        else if (shown && SDL_IsTextInputActive() == 0)
            wanted = shown = false;                      // put away with Return
        if (tapped && kind != 0)
            wanted = !wanted;
        if (wanted == shown)
            return;
        shown = wanted;
        if (shown) SDL_StartTextInput(); else SDL_StopTextInput();
    }

    private static FieldInfo? writing;
    private static long lastTyping = -1000, lastSearchBox = -1000;
    private static int textKind, pressed;
    private static bool wanted, shown;
    [DllImport("libcoreclr")] private static extern void app_typing(int now);
    [DllImport("SDL2")] private static extern int SDL_IsTextInputActive();
    [DllImport("SDL2")] private static extern void SDL_StartTextInput();
    [DllImport("SDL2")] private static extern void SDL_StopTextInput();

    private static int frame;
    private static FieldInfo? inMenu;
    private static FieldInfo Flag(string name) => Assembly.GetEntryAssembly()!.GetType("Terraria.Main")!
        .GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static) ?? throw new MissingFieldException(name);

    [DllImport("libcoreclr")] private static extern void app_frame(int playing, int flags);
    [DllImport("libcoreclr")] private static extern int app_hitting();
    [DllImport("libcoreclr")] private static extern int app_editing();
    [DllImport("libcoreclr")] private static extern int app_controller();

    /// <summary>iOS has no text colours; the exception would keep tModLoader's error box from showing.</summary>
    public static void SetColor(ConsoleColor color) { }
    public static void ResetColor() { }

    /// <summary>.NET can't tell how much memory a process uses on iOS; asking is an exception, which
    /// would stop tModLoader when it has loaded the mods. This is what iOS counts for its limit.</summary>
    public static long Memory(System.Diagnostics.Process process) => app_memory();
    public static System.Diagnostics.Process[] NoProcesses() => Array.Empty<System.Diagnostics.Process>();
    [DllImport("libcoreclr")] private static extern long app_memory();
    [DllImport("libcoreclr")] private static extern int app_memory_left();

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
