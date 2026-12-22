using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SVMono.GameFixes;

public sealed class CrashSentinelRecord
{
    [JsonPropertyName("modId")]
    public string ModId { get; set; } = "";

    [JsonPropertyName("modName")]
    public string ModName { get; set; } = "";

    [JsonPropertyName("phase")]
    public string Phase { get; set; } = "";

    [JsonPropertyName("timestamp")]
    public long Timestamp { get; set; }
}

/// <summary>
/// Writes a flushed WriteThrough sentinel file before each SMAPI mod loads/initializes.
/// If a mod triggers a native crash or Mono abort, the next launch auto-quarantines it
/// so the game never gets stuck in a boot crash loop.
/// </summary>
public static class ModCrashSentinel
{
    private static readonly object Sync = new();
    private static string? activeModId;
    private static string? activeModName;

    public static string SentinelPath => Path.Combine(ModControlStore.DotnetDir, "mod_loading.sentinel");

    /// <summary>Written by the native bridge at launch when the last run caught a crash signal.</summary>
    public static string CrashSignalLastPath => Path.Combine(ModControlStore.DotnetDir, "crash_signal.last");

    /// <summary>Written by the native bridge at launch when the last run ended while the app was in the
    /// background or app switcher, where iOS or a swipe-away closes it with no crash at all.</summary>
    public static string AppInactiveLastPath => Path.Combine(ModControlStore.DotnetDir, "app_inactive.last");

    /// <summary>A mod that was loading once when the game stopped without a crash report. Only a second
    /// time in a row turns it off.</summary>
    public static string StrikePath => Path.Combine(ModControlStore.DotnetDir, "mod_loading.strike");

    private static string? pendingStrikeId;

    public static CrashSentinelRecord? CheckAndQuarantinePreviousCrash()
    {
        lock (Sync)
        {
            try
            {
                pendingStrikeId = ReadStrike();
                if (!File.Exists(SentinelPath))
                    return null;

                string text = File.ReadAllText(SentinelPath, Encoding.UTF8);
                TryDeleteSentinel();

                CrashSentinelRecord? record = JsonSerializer.Deserialize<CrashSentinelRecord>(text);
                if (record == null || string.IsNullOrWhiteSpace(record.ModId))
                    return null;

                string phaseText = string.IsNullOrWhiteSpace(record.Phase) ? "loading" : record.Phase;

                // Closed from the background or app switcher (by iOS or a swipe) while this mod was loading:
                // nothing crashed, so the mod isn't to blame.
                if (File.Exists(AppInactiveLastPath))
                {
                    TryDelete(StrikePath);
                    pendingStrikeId = null;
                    Console.WriteLine($"[SVMono] Crash sentinel: the game was closed while it was in the background during '{record.ModId}' ({phaseText}); not blaming the mod");
                    return null;
                }

                // Stopped with no crash caught (a memory or watchdog kill, or a closed app): give the mod a
                // second chance, and only turn it off if the same thing happens again on the next launch.
                if (!File.Exists(CrashSignalLastPath)
                    && !string.Equals(pendingStrikeId, record.ModId, StringComparison.OrdinalIgnoreCase))
                {
                    WriteStrike(record.ModId);
                    pendingStrikeId = record.ModId;
                    Console.WriteLine($"[SVMono] Crash sentinel: the game stopped while '{record.ModId}' was in the '{phaseText}' stage, with no crash caught; trying it again (it's turned off only if this happens twice in a row)");
                    return null;
                }

                TryDelete(StrikePath);
                pendingStrikeId = null;
                string reason = $"The last launch crashed while this mod was in the '{phaseText}' stage, so it was turned off to let the game start.";
                ModControlStore.QuarantineMod(record.ModId, phaseText, reason);

                ModCompatEntry entry = ModControlStore.GetOrCreateReportEntry(record.ModId);
                entry.Name = string.IsNullOrWhiteSpace(record.ModName) ? record.ModId : record.ModName;
                entry.Status = "quarantined";
                entry.Summary = reason;
                if (!entry.Errors.Contains(reason))
                    entry.Errors.Add(reason);
                ModControlStore.FlushReport();

                Console.WriteLine($"[SVMono] Crash sentinel quarantined '{record.ModId}' (phase: {phaseText})");
                return record;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SVMono] Crash sentinel check error: {ex.Message}");
                TryDeleteSentinel();
                return null;
            }
        }
    }

    public static void Enter(string modId, string? modName, string phase)
    {
        if (string.IsNullOrWhiteSpace(modId))
            return;

        lock (Sync)
        {
            activeModId = modId;
            activeModName = string.IsNullOrWhiteSpace(modName) ? modId : modName;
            WriteSentinel(new CrashSentinelRecord
            {
                ModId = modId,
                ModName = activeModName,
                Phase = phase,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            });
        }
    }

    public static void UpdatePhase(string phase)
    {
        lock (Sync)
        {
            if (string.IsNullOrWhiteSpace(activeModId))
                return;

            WriteSentinel(new CrashSentinelRecord
            {
                ModId = activeModId,
                ModName = activeModName ?? activeModId,
                Phase = phase,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            });
        }
    }

    public static void Leave()
    {
        lock (Sync)
        {
            // The mod with a strike got through loading this time: forget the strike.
            if (pendingStrikeId != null && string.Equals(pendingStrikeId, activeModId, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(StrikePath);
                pendingStrikeId = null;
            }
            activeModId = null;
            activeModName = null;
            TryDeleteSentinel();
        }
    }

    private static void WriteSentinel(CrashSentinelRecord record)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SentinelPath)!);
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record));
            using var stream = new FileStream(SentinelPath, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SVMono] Failed to write crash sentinel: {ex.Message}");
        }
    }

    private static string? ReadStrike()
    {
        try
        {
            if (!File.Exists(StrikePath))
                return null;
            string id = File.ReadAllText(StrikePath, Encoding.UTF8).Trim();
            return string.IsNullOrWhiteSpace(id) ? null : id;
        }
        catch
        {
            return null;
        }
    }

    private static void WriteStrike(string modId)
    {
        try
        {
            File.WriteAllText(StrikePath, modId, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SVMono] Failed to write crash strike: {ex.Message}");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static void TryDeleteSentinel()
    {
        try
        {
            if (File.Exists(SentinelPath))
                File.Delete(SentinelPath);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
