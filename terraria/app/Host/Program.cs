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
}
