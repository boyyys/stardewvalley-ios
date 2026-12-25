// Lets the real tModLoader client start on a test machine that has no copy of Terraria: whenever
// the game asks for one of Terraria's own pictures, sounds or fonts, this writes a stand-in file
// (a plain coloured square, silence, a generated font) and hands that over. Nothing of Terraria's
// is used or needed, and none of this goes into the iPhone app.
//
// run_client.sh makes Program.RunGame call Early, and Main.InitTMLContentManager, the first thing
// that touches the content folder, call Run. STANDIN_DIR is the folder tModLoader takes for
// Terraria's own Content.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;
using MonoMod.RuntimeDetour;
using ReLogic.Content.Sources;
using Terraria;
using Terraria.ModLoader;
using Terraria.Social;

public static class StandIn
{
    private static readonly string Dir = Environment.GetEnvironmentVariable("STANDIN_DIR") is "auto"
        ? Path.GetFullPath("../Terraria/Content")      // in the iPhone app
        : Environment.GetEnvironmentVariable("STANDIN_DIR") ?? "";
    private static readonly bool closeMessages = Environment.GetEnvironmentVariable("STANDIN_CLOSE_MESSAGES") == "1";
    private static readonly List<Hook> hooks = new();
    private static readonly Stopwatch clock = Stopwatch.StartNew();
    private static readonly Dictionary<string, int> made = new();
    private static byte[] effect = Array.Empty<byte>();
    private static int frames, lastFrames, lastMenu = -1;
    private static double lastReport, lastFrame, slowest, menuSince;

    private static void Say(string text) => Console.WriteLine($"[client] {clock.Elapsed.TotalSeconds,6:0.0} {text}");

    // There is no Steam for ARM Linux (tModLoader itself knows that), so start in the mode without
    // it. The iPhone app gets to this mode by tModLoader's own check of the owner's Terraria program.
    public static void Early()
    {
        // tModLoader only logs the innermost line of errors that the game swallows.
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (e.Exception is IndexOutOfRangeException or NullReferenceException or MissingMethodException or MethodAccessException or InvalidProgramException && swallowed++ < 8)
                Say($"{e.Exception.GetType().Name}: {e.Exception.Message}\n{string.Join("\n", new StackTrace(1).ToString().Split('\n').Take(30))}");
        };
        if (Dir != "")
            hooks.Add(new Hook(typeof(SocialAPI).GetMethod(nameof(SocialAPI.Initialize))!,
                (Action<SocialMode?> orig, SocialMode? mode) => orig(SocialMode.None)));
    }

    /// <summary>For the simulated iPhone, where this answers instead of the app's own launcher: the
    /// same system as in the ARM Linux test. Only in this test library, never in the real app.</summary>
    public static bool IsOSPlatform(OSPlatform platform) => platform == OSPlatform.Linux;
    public static Architecture ProcessArchitecture() => Architecture.Arm64;

    /// <summary>Terraria's music files have no stand-in; sound effects do.</summary>
    public static Terraria.Audio.DisabledAudioSystem NoMusic() => new();

    // Terraria's music system itself, with MonoGame's test sounds (test_pack.sh gets them): opened next
    // to the sound effects and streamed from the file, as LegacyAudioSystem does.
    private static AudioEngine? engine;
    private static SoundBank? cues;
    private static WaveBank? waves;
    private static Cue? cue;
    private static double musicSince = -1;
    private static void Music(double now)
    {
        string dir = Path.Combine(Dir, "MusicTest");
        if (musicSince == -2 || !File.Exists(Path.Combine(dir, "Tests.xgs")))
            return;
        try
        {
            if (musicSince == -1)
            {
                musicSince = now;
                new SoundEffect(new byte[8820], 44100, AudioChannels.Mono).Play();
                engine = new AudioEngine(Path.Combine(dir, "Tests.xgs"));
                cues = new SoundBank(engine, Path.Combine(dir, "Tests.xsb"));
                engine.Update();
                waves = new WaveBank(engine, Path.Combine(dir, "Tests.xwb"), 0, 512);
                engine.Update();
                Say("[music] opened next to the sound effects");
            }
            engine!.Update();
            if (cue == null && waves!.IsPrepared)
            {
                cue = cues!.GetCue("rock_loop_stereo");
                cue.Play();
            }
            if (now - musicSince < 4)
                return;
            Say(cue is { IsPlaying: true } ? "[music] plays" : $"[music] silent, prepared: {waves!.IsPrepared}, stopped: {cue?.IsStopped}");
            cue?.Stop(AudioStopOptions.Immediate);
        }
        catch (Exception e)
        {
            Say("[music] failed: " + e.ToString().Replace("\n", " | "));
        }
        musicSince = -2;
    }

    public static void Run()
    {
        if (Dir == "")
            return;
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        using (Stream s = typeof(Game).Assembly.GetManifestResourceStream(
                   typeof(Game).Assembly.GetManifestResourceNames().First(n => n.EndsWith("SpriteEffect.fxb")))!)
        using (var m = new MemoryStream()) { s.CopyTo(m); effect = m.ToArray(); }
        // tModLoader looks for these two before anything else.
        Make("Images/Projectile_651");
        Make("Images/Projectile_981");

        hooks.Add(new Hook(typeof(ContentSource).GetMethod(nameof(ContentSource.GetExtension))!,
            (Func<ContentSource, string, string?> orig, ContentSource self, string name) =>
            {
                string? ext = orig(self, name);
                if (ext == null && self is XnaDirectContentSource && Make(name))
                {
                    var known = (Dictionary<string, string>)typeof(ContentSource).GetField("assetExtensions", any)!.GetValue(self)!;
                    lock (known)
                        known[name.Replace('\\', '/')] = ext = ".xnb";
                }
                return ext;
            }));
        hooks.Add(new Hook(typeof(ContentManager).GetMethod("OpenStream", any)!,
            (Func<ContentManager, string, Stream> orig, ContentManager self, string name) =>
            {
                if (!File.Exists(Path.Combine(self.RootDirectory, name.Replace('\\', '/') + ".xnb")))
                    Make(name);
                return orig(self, name);
            }));
        Say($"stand-ins ready, graphics: {Main.graphics.GraphicsDevice.Adapter.Description}");
    }

    // Called at the start of Main.DoDraw.
    public static void Frame()
    {
        if (Dir == "")
            return;
        frames++;
        double now = clock.Elapsed.TotalSeconds;
        slowest = Math.Max(slowest, now - lastFrame);
        lastFrame = now;
#if WITH_INSET
        // In the iPhone app its own launcher does this (terraria/app/Host).
        Inset.Update(int.TryParse(Environment.GetEnvironmentVariable("STANDIN_INSET"), out int inset) ? inset : 0);
        if (frames % 30 == 0 && OperatingSystem.IsLinux())
        {
            int own = (int)Own();
            ownPeak = Math.Max(ownPeak, own);
            Cleanup.Check(own, 3200 - own);         // iOS allows 3500; Terraria's own pictures are missing here
        }
#endif
#if WITH_INSET
        if (frames == 1)
            GameActions.Settings();                     // as on the phone
#endif
        Music(now);
        if (Main.menuMode != lastMenu)
            menuSince = now;
        // 1212: the choice of language at the first start; 888: a message
        // (888 is also the screen while a world is being made, so not once AutoPlay is at work)
        if (closeMessages && !AutoPlay.Started && Main.menuMode is (888 or 1212) && now - menuSince > 6)
        {
            // Nobody can tap in the simulated iPhone: go on to the main menu, as "Continue" does.
            // Both the language choice and the first message lead to loading the mods.
            Say($"closing screen {Main.menuMode}");
            bool loaded = ModLoader.Mods.Length > 0 && !(bool)typeof(ModLoader).GetField("isLoading", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            Main.menuMode = loaded ? 0 : 10002;
        }
        if (Main.showSplash && splashes++ < 4 || !Main.showSplash && splashes is > 0 and < 100)
        {
            if (!Main.showSplash) splashes = 100;                       // and once after it, to compare
            var view = Main.graphics.GraphicsDevice.Viewport;
            var back = Main.graphics.GraphicsDevice.PresentationParameters;
            Say($"start screen: game {Main.screenWidth} x {Main.screenHeight}, view {view.X},{view.Y} {view.Width} x {view.Height}, picture {back.BackBufferWidth} x {back.BackBufferHeight}, " +
                $"window {Main.instance.Window.ClientBounds.Width} x {Main.instance.Window.ClientBounds.Height}, size {Main.UIScale}/{Main.GameZoomTarget}, " +
                string.Join(", ", typeof(Terraria.GameContent.TextureAssets).GetFields(BindingFlags.Static | BindingFlags.Public).Where(f => f.Name.Contains("Splash"))
                    .Select(f => f.GetValue(null) is ReLogic.Content.Asset<Microsoft.Xna.Framework.Graphics.Texture2D> { IsLoaded: true } a ? $"{f.Name} {a.Value.Width} x {a.Value.Height}" : f.Name + " not there")));
        }
        if (AutoPlay.Wanted)
            AutoPlay.Frame(now, Say);
        if (Main.menuMode == lastMenu && now - lastReport <= 5)
            return;
        Say($"frame {frames}, menu {Main.menuMode}, in menu {Main.gameMenu}, splash {Main.showSplash}, " +
            $"{(frames - lastFrames) / Math.Max(0.001, now - lastReport):0} fps, slowest {slowest * 1000:0} ms, " +
            $"game's own work {(Cpu() - lastCpu) * 1000 / Math.Max(1, frames - lastFrames):0.0} ms per frame, " +
            $"{(OperatingSystem.IsIOS() ? 0 : Process.GetCurrentProcess().WorkingSet64) / 1048576} MB, own {Own()} MB, at most {ownPeak} MB, .NET objects {GC.GetTotalMemory(false) / 1048576} MB, cleanups {GC.CollectionCount(0)}/{GC.CollectionCount(1)}, stand-ins: {string.Join(", ", made.Select(k => $"{k.Value} {k.Key}"))}");
        (lastMenu, lastReport, lastFrames, slowest, lastCpu) = (Main.menuMode, now, frames, 0, Cpu());
    }

    private static int ownPeak, splashes, swallowed;

    // Memory that isn't just a copy of a file, in MB: about what iOS counts for its limit.
    private static long Own()
    {
        try
        {
            return File.ReadLines("/proc/self/smaps_rollup").Where(l => l.StartsWith("Anonymous:") || l.StartsWith("Swap:"))
                .Sum(l => long.Parse(l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1])) / 1024;
        }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }

    // Processor time of the main thread. Leaves out waiting, and the worker threads that stand in
    // for a graphics chip on a test machine; still includes some of that work.
    [StructLayout(LayoutKind.Sequential)] private struct TimeSpec { public long Seconds, Nanoseconds; }
    [DllImport("libc")] private static extern int clock_gettime(int clock, out TimeSpec time);
    private static double lastCpu;
    private static double Cpu() => OperatingSystem.IsLinux() && clock_gettime(3, out TimeSpec t) == 0 ? t.Seconds + t.Nanoseconds / 1e9 : 0;

    private static bool Make(string name)
    {
        name = name.Replace('\\', '/');
        string file = Path.Combine(Dir, name + ".xnb");
        string kind = name.Split('/')[0];
        lock (made)
        {
            if (File.Exists(file))
                return true;
            byte[]? data = kind switch
            {
                "Images" => Picture(name),
                "Sounds" => Silence(),
                "Fonts" => null,      // written by make_fonts.py
                _ => name.EndsWith("Shader") || name.Contains("Effect") ? Shader() : Picture(name),
            };
            if (data == null)
            {
                Say("no stand-in for " + name);
                return false;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, data);
            made[kind] = made.GetValueOrDefault(kind) + 1;
        }
        return true;
    }

    private static byte[] Xnb(string reader, Action<BinaryWriter> body)
    {
        var m = new MemoryStream();
        var w = new BinaryWriter(m);
        w.Write(Encoding.ASCII.GetBytes("XNBw"));
        w.Write((byte)5);
        w.Write((byte)0);
        w.Write(0);
        w.Write((byte)1);                 // one reader
        w.Write(reader);
        w.Write(0);
        w.Write((byte)0);                 // no shared resources
        w.Write((byte)1);                 // the object uses reader 1
        body(w);
        m.Position = 6;
        w.Write((int)m.Length);
        return m.ToArray();
    }

    private static byte[] Picture(string name)
    {
        int size = name.EndsWith("MagicPixel") ? 1 : 64;
        uint hash = 2166136261;
        foreach (char c in name)
            hash = (hash ^ c) * 16777619;
        byte r = (byte)(80 + hash % 150), g = (byte)(80 + (hash >> 8) % 150), b = (byte)(80 + (hash >> 16) % 150);
        return Xnb("Microsoft.Xna.Framework.Content.Texture2DReader", w =>
        {
            w.Write(0);                   // plain RGBA
            w.Write(size); w.Write(size); w.Write(1);
            w.Write(size * size * 4);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    bool edge = size > 1 && (x < 2 || y < 2 || x >= size - 2 || y >= size - 2);
                    w.Write(size == 1 ? (byte)255 : edge ? (byte)(r / 2) : r);
                    w.Write(size == 1 ? (byte)255 : edge ? (byte)(g / 2) : g);
                    w.Write(size == 1 ? (byte)255 : edge ? (byte)(b / 2) : b);
                    w.Write((byte)255);
                }
        });
    }

    private static byte[] Silence() => Xnb("Microsoft.Xna.Framework.Content.SoundEffectReader", w =>
    {
        const int rate = 22050, bytes = 2205 * 2;
        w.Write(18);
        w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write((short)0);
        w.Write(bytes); w.Write(new byte[bytes]);
        w.Write(0); w.Write(2205); w.Write(100);
    });

    private static byte[] Shader() => Xnb("Microsoft.Xna.Framework.Content.EffectReader", w => { w.Write(effect.Length); w.Write(effect); });
}
