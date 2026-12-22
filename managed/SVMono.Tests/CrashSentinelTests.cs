using SVMono.GameFixes;

namespace SVMono.Tests;

/// <summary>
/// Checks that the mod Crash Sentinel turns a mod off only for a real crash: not when the game was closed
/// from the background, and not on a single stop with no crash caught.
/// </summary>
internal static class CrashSentinelTests
{
    public static void Run(Action<bool, string> assert)
    {
        string root = Path.Combine(Path.GetTempPath(), "svmono-sentinel-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            ModControlStore.SetDocumentsDirectoryForTesting(root);
            Directory.CreateDirectory(ModControlStore.DotnetDir);
            ModControlStore.BeginSessionReport("1.6.15");

            // Closed from the background while a mod loaded: not that mod's fault.
            NewLaunch(crashCaught: false, wasInactive: true, () => ModCrashSentinel.Enter("Test.QuickSave", "QuickSave", "loading and startup"));
            var rec = ModCrashSentinel.CheckAndQuarantinePreviousCrash();
            assert(rec == null && !ModControlStore.TryGetQuarantine("Test.QuickSave", out _),
                "Crash sentinel: closing the game from the background doesn't turn the loading mod off");
            assert(!File.Exists(ModCrashSentinel.SentinelPath) && !File.Exists(ModCrashSentinel.StrikePath),
                "Crash sentinel: the leftover record is cleared and no strike is kept");

            // Stopped in the foreground with no crash caught: one strike, then a second time turns it off.
            NewLaunch(crashCaught: false, wasInactive: false, () => ModCrashSentinel.Enter("Test.QuickSave", "QuickSave", "loading and startup"));
            rec = ModCrashSentinel.CheckAndQuarantinePreviousCrash();
            assert(rec == null && !ModControlStore.TryGetQuarantine("Test.QuickSave", out _) && File.Exists(ModCrashSentinel.StrikePath),
                "Crash sentinel: one stop with no crash caught gives the mod a second try");
            NewLaunch(crashCaught: false, wasInactive: false, () => ModCrashSentinel.Enter("Test.QuickSave", "QuickSave", "loading and startup"));
            rec = ModCrashSentinel.CheckAndQuarantinePreviousCrash();
            assert(rec != null && ModControlStore.TryGetQuarantine("Test.QuickSave", out _) && !File.Exists(ModCrashSentinel.StrikePath),
                "Crash sentinel: the same stop twice in a row turns the mod off");
            ModControlStore.ClearQuarantine("Test.QuickSave");

            // A strike is forgotten once the mod loads fine.
            NewLaunch(crashCaught: false, wasInactive: false, () => ModCrashSentinel.Enter("Test.Other", "Other", "loading and startup"));
            ModCrashSentinel.CheckAndQuarantinePreviousCrash();
            ModCrashSentinel.Enter("Test.Other", "Other", "loading and startup");
            ModCrashSentinel.Leave();
            assert(!File.Exists(ModCrashSentinel.StrikePath), "Crash sentinel: a strike is cleared when the mod loads fine");
            NewLaunch(crashCaught: false, wasInactive: false, () => ModCrashSentinel.Enter("Test.Other", "Other", "loading and startup"));
            rec = ModCrashSentinel.CheckAndQuarantinePreviousCrash();
            assert(rec == null && !ModControlStore.TryGetQuarantine("Test.Other", out _),
                "Crash sentinel: after a clean load, a later one-off stop is a first strike again");
            File.Delete(ModCrashSentinel.StrikePath);

            // A real crash caught by the bridge still turns the mod off right away.
            NewLaunch(crashCaught: true, wasInactive: false, () => ModCrashSentinel.Enter("Test.BadMod", "Bad Mod", "loading and startup"));
            rec = ModCrashSentinel.CheckAndQuarantinePreviousCrash();
            assert(rec != null && rec.ModId == "Test.BadMod" && ModControlStore.TryGetQuarantine("Test.BadMod", out _),
                "Crash sentinel: a real crash turns the mod off right away");

            // Mods turned off under the old rules get one fresh try, once.
            int released = ModControlStore.ReleaseQuarantinesFromOldSentinelRules();
            assert(released == 1 && !ModControlStore.TryGetQuarantine("Test.BadMod", out _),
                "Crash sentinel: mods turned off under the old rules get a fresh try");
            ModControlStore.QuarantineMod("Test.BadMod", "loading and startup", "test");
            assert(ModControlStore.ReleaseQuarantinesFromOldSentinelRules() == 0 && ModControlStore.TryGetQuarantine("Test.BadMod", out _),
                "Crash sentinel: the fresh try happens only once");
        }
        catch (Exception ex)
        {
            assert(false, $"Crash sentinel tests threw: {ex}");
        }
        finally
        {
            ModControlStore.SetDocumentsDirectoryForTesting(null);
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    /// <summary>Plays out the end of one run and the bridge's start of the next.</summary>
    private static void NewLaunch(bool crashCaught, bool wasInactive, Action duringRun)
    {
        duringRun();
        File.Delete(ModCrashSentinel.CrashSignalLastPath);
        File.Delete(ModCrashSentinel.AppInactiveLastPath);
        if (crashCaught)
            File.WriteAllText(ModCrashSentinel.CrashSignalLastPath, "");
        if (wasInactive)
            File.WriteAllText(ModCrashSentinel.AppInactiveLastPath, "");
    }
}
