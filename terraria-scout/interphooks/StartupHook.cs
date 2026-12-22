// Makes MonoMod's hooks (which tModLoader mods like Calamity use for their code changes) work
// in Mono's interpreter, the way the iPhone has to run them.
//
// MonoMod normally applies a hook by rewriting the target method's machine code. In the
// interpreter there is no machine code, and on iOS code can't be rewritten anyway. The
// project's Mono build has mono_interp_redirect_method instead (mono/patch-mono.ps1): calls of
// one interpreted method run another. This installs a MonoMod detour factory that uses it.
// MonoMod's own hook chains, trampolines and IL edits are unchanged; only the last step, "make
// calls to A go to B", is done by the interpreter.
//
// Loaded with DOTNET_STARTUP_HOOKS before tModLoader's Main runs.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading;
using MonoMod.Core;

internal static class StartupHook
{
    public static void Initialize()
    {
        string? libraries = Environment.GetEnvironmentVariable("TML_LIBRARIES");
        if (libraries != null)
            AssemblyLoadContext.Default.Resolving += (context, name) => FindLibrary(context, name, libraries);
        Install();
    }

    // MonoMod lives in tModLoader's Libraries folder; the startup hook runs before tModLoader
    // has set up its own lookups.
    private static Assembly? FindLibrary(AssemblyLoadContext context, AssemblyName name, string libraries)
    {
        var matches = Directory.EnumerateFiles(libraries, name.Name + ".dll", SearchOption.AllDirectories)
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + "ref" + Path.DirectorySeparatorChar))
            .Select(p => (path: p, version: AssemblyName.GetAssemblyName(p).Version))
            .OrderByDescending(m => m.version)
            .ToList();
        var best = matches.FirstOrDefault(m => name.Version == null || m.version == name.Version);
        if (best.path == null && matches.Count > 0)
            best = matches[0];
        return best.path == null ? null : context.LoadFromAssemblyPath(best.path);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Install()
    {
        // INTERPHOOKS_MODE=log: keep MonoMod's normal factory and only record which methods get
        // hooked (one line each in INTERPHOOKS_LOG), to know what must stay out of AOT.
        string? log = Environment.GetEnvironmentVariable("INTERPHOOKS_LOG");
        if (Environment.GetEnvironmentVariable("INTERPHOOKS_MODE") == "log" && log != null)
        {
            DetourFactory.SetCurrentFactory(inner => new LoggingDetourFactory(inner, log));
            Console.WriteLine("[interp-hooks] logging hook targets to " + log);
            return;
        }
        // Set the factory directly rather than with SetCurrentFactory, which would first build
        // MonoMod's default (machine-code) factory.
        FieldInfo? current = typeof(DetourFactory).GetField("lazyCurrent", BindingFlags.NonPublic | BindingFlags.Static);
        if (current == null)
        {
            DetourFactory.SetCurrentFactory(_ => new InterpDetourFactory());
            Console.WriteLine("[interp-hooks] installed (SetCurrentFactory)");
        }
        else
        {
            current.SetValue(null, new InterpDetourFactory());
            Console.WriteLine("[interp-hooks] installed");
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) => InterpCoreDetour.PrintSummary();
        new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(30000);
                InterpCoreDetour.PrintSummary();
            }
        }) { IsBackground = true, Name = "interp-hooks summary" }.Start();
    }
}

internal sealed class LoggingDetourFactory : IDetourFactory
{
    private readonly IDetourFactory inner;
    private readonly string path;
    private readonly HashSet<string> seen = new();

    public LoggingDetourFactory(IDetourFactory inner, string path)
    {
        this.inner = inner;
        this.path = path;
    }

    public ICoreDetour CreateDetour(CreateDetourRequest request)
    {
        MethodBase m = request.Source;
        string asm = m.DeclaringType?.Assembly.GetName().Name ?? "?";
        string line = $"{asm}\t{m.DeclaringType?.FullName}\t{m.Name}\t{string.Join(",", m.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name))}";
        lock (seen)
            if (seen.Add(line))
                File.AppendAllText(path, line + "\n");
        return inner.CreateDetour(request);
    }

    public ICoreNativeDetour CreateNativeDetour(CreateNativeDetourRequest request) => inner.CreateNativeDetour(request);
    public bool SupportsNativeDetourOrigEntrypoint => inner.SupportsNativeDetourOrigEntrypoint;
}

internal sealed class InterpDetourFactory : IDetourFactory
{
    public ICoreDetour CreateDetour(CreateDetourRequest request)
    {
        var detour = new InterpCoreDetour(request.Source, request.Target);
        if (request.ApplyByDefault)
            detour.Apply();
        return detour;
    }

    // Native (machine code to machine code) detours can't work in the interpreter; Calamity and
    // tModLoader don't need them for gameplay.
    public ICoreNativeDetour CreateNativeDetour(CreateNativeDetourRequest request) =>
        throw new NotSupportedException("native detours aren't available in the interpreter");

    public bool SupportsNativeDetourOrigEntrypoint => false;
}

internal sealed class InterpCoreDetour : ICoreDetour
{
    [DllImport("libcoreclr", EntryPoint = "mono_interp_redirect_method")]
    private static extern int RedirectMethod(IntPtr from, IntPtr to);

    private static readonly MethodInfo? createDynMethod =
        typeof(DynamicMethod).GetMethod("CreateDynMethod", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? dynamicMethodHandle =
        typeof(DynamicMethod).GetField("_mhandle", BindingFlags.Instance | BindingFlags.NonPublic);

    // Mono frees a DynamicMethod's code once it's collected; keep every target alive.
    private static readonly HashSet<MethodBase> keepAlive = new();
    private static readonly object gate = new();
    private static int applied, failed, undone;
    private static readonly List<string> failures = new();

    public MethodBase Source { get; }
    public MethodBase Target { get; }
    public bool IsApplied { get; private set; }

    public InterpCoreDetour(MethodBase source, MethodBase target)
    {
        Source = source;
        Target = target;
    }

    public void Apply()
    {
        if (IsApplied)
            return;
        lock (gate)
        {
            int rc;
            try
            {
                rc = RedirectMethod(Handle(Source), Handle(Target));
            }
            catch (Exception e)
            {
                rc = -2;
                Record($"{Describe(Source)}: {e.GetType().Name}: {e.Message}");
            }
            if (rc == 0)
            {
                applied++;
                keepAlive.Add(Target);
                IsApplied = true;
            }
            else
            {
                failed++;
                if (rc == -1)
                    Record($"{Describe(Source)}: precompiled (AOT), can't be redirected");
            }
        }
    }

    public void Undo()
    {
        if (!IsApplied)
            return;
        lock (gate)
        {
            RedirectMethod(Handle(Source), IntPtr.Zero);
            IsApplied = false;
            undone++;
        }
    }

    public void Dispose() => Undo();

    private static void Record(string what)
    {
        if (failures.Count < 60)
        {
            failures.Add(what);
            Console.WriteLine("[interp-hooks] failed: " + what);
        }
    }

    public static void PrintSummary()
    {
        lock (gate)
            Console.WriteLine($"[interp-hooks] summary: {applied} hooks applied, {failed} failed, {undone} undone");
    }

    private static IntPtr Handle(MethodBase method)
    {
        if (method is DynamicMethod dm)
        {
            if (createDynMethod == null || dynamicMethodHandle == null)
                throw new NotSupportedException("DynamicMethod without CreateDynMethod/_mhandle");
            createDynMethod.Invoke(dm, null);
            return ((RuntimeMethodHandle)dynamicMethodHandle.GetValue(dm)!).Value;
        }
        return method.MethodHandle.Value;
    }

    private static string Describe(MethodBase m) =>
        m.DeclaringType == null ? m.Name : $"{m.DeclaringType.FullName}::{m.Name}";
}
