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
// The test workflow makes tModLoader's Main call Initialize first (tmlpatch call:...).
//
// Environment:
//   INTERPHOOKS_MODE     interp (default)  hooks through the interpreter redirect
//                        native            MonoMod's own machine-code hooks (Mono with JIT)
//                        log               like native, and lists the hooked methods
//   INTERPHOOKS_LOG      file for the list of hooked methods
//   INTERPHOOKS_RESOLVE  1: hand out loaded mod assemblies by name (see ResolveModAssembly)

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

public static class StartupHook
{
    public static void Initialize()
    {
        if (Environment.GetEnvironmentVariable("INTERPHOOKS_RESOLVE") == "1")
            AppDomain.CurrentDomain.AssemblyResolve += ResolveModAssembly;
        Install();
    }

    // MonoMod's Cecil generator writes each hook's helper method into a small assembly of its own
    // and loads it with Assembly.Load(byte[]), which gives it a load context of its own. When that
    // helper mentions a mod's type, the runtime looks for the mod's assembly there and in the
    // default context, but tModLoader loads every mod into the mod's own context, so it isn't
    // found ("Could not load file or assembly 'CalamityMod'"). AssemblyResolve is the runtime's
    // last question before giving up; answer it with the newest loaded assembly of that name.
    private static Assembly? ResolveModAssembly(object? sender, ResolveEventArgs args)
    {
        string? name = new AssemblyName(args.Name).Name;
        Assembly? found = null;
        foreach (AssemblyLoadContext context in AssemblyLoadContext.All)
            if (context != AssemblyLoadContext.Default)
                foreach (Assembly assembly in context.Assemblies)
                    if (assembly.GetName().Name == name)
                        found = assembly;
        if (found != null && Interlocked.Increment(ref resolved) <= 3)
            Console.WriteLine($"[interp-hooks] resolved {name} for {args.RequestingAssembly?.GetName().Name ?? "?"}");
        return found;
    }

    private static int resolved;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Install()
    {
        string mode = Environment.GetEnvironmentVariable("INTERPHOOKS_MODE") ?? "interp";
        if (mode == "native")
        {
            Console.WriteLine("[interp-hooks] using MonoMod's own hooks");
            return;
        }
        string? log = Environment.GetEnvironmentVariable("INTERPHOOKS_LOG");
        if (mode == "log" && log != null)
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
                FastHooks.Changed();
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
            FastHooks.Changed();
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
            Console.WriteLine($"[interp-hooks] summary: {applied} hooks applied, {failed} failed, {undone} undone; {FastHooks.Report()}");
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
