// A short way through hooks that mods put around a method.
//
// The interpreter runs the few lines that MonoMod makes for each hook, and going from precompiled
// code into the interpreter and back takes a while. For something that happens once a frame that
// doesn't matter; the game asks for the light of every block on the screen, though, and Calamity
// has a hook around that. So tmlpatch (slots:) gives each method on the hook list a field that can
// hold a delegate, and the game's own calls look there first (<method>__fast). This fills the
// fields: hook by hook, each delegate holds the next one, down to the method's own code, without
// the interpreter in between.
//
// Any change to a hook empties all fields at once, which puts everything back on MonoMod's normal
// way; they are filled again when nothing has changed for a while.
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;

public static class FastHooks
{
    public sealed class Slot
    {
        public string Name = "";
        public MethodBase Method = null!;
        public FieldInfo Field = null!;
        // The method's own code (hooks only wrap it), its edited copy and an unchanged copy. Each
        // has a second method for the end of a chain, which takes an object more in front.
        public MethodInfo? BodyStart, Edited, EditedStart, Plain, PlainStart;
        public bool Filled;
    }

    public static Type? SlotsType { get; private set; }
    // MonoMod's method for an edited method (Baked.PassOn) -> the precompiled copy's start
    public static readonly ConcurrentDictionary<MethodInfo, MethodInfo> Starts = new();

    private static readonly object nothing = new();
    private static readonly bool off = Environment.GetEnvironmentVariable("INTERPHOOKS_FAST") == "0";
    private static Dictionary<IntPtr, Slot>? slots;
    private static int version, seen, quiet;
    private static volatile bool filled;
    private static string report = "no short ways";
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static Dictionary<IntPtr, Slot> Slots()
    {
        if (slots != null)
            return slots;
        var found = new Dictionary<IntPtr, Slot>();
        SlotsType = off ? null : AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "tModLoader")?.GetType("HookSlots");
        if (SlotsType != null)
        {
            // Six for each: the method, its own code, the edited copy and its start, the unchanged copy and its start.
            var handles = (RuntimeMethodHandle[])SlotsType.GetMethod("Methods")!.Invoke(null, null)!;
            MethodInfo? Get(int i) => handles[i].Value == IntPtr.Zero ? null : (MethodInfo?)MethodBase.GetMethodFromHandle(handles[i]);
            for (int i = 0; i < handles.Length; i += 6)
            {
                MethodInfo m = Get(i)!;
                found[handles[i].Value] = new Slot
                {
                    Name = $"{m.DeclaringType!.Name}.{m.Name}({m.GetParameters().Length})", Method = m, Field = SlotsType.GetField("S" + i / 6)!,
                    BodyStart = Get(i + 1), Edited = Get(i + 2), EditedStart = Get(i + 3), Plain = Get(i + 4), PlainStart = Get(i + 5),
                };
            }
        }
        return slots = found;
    }

    public static Slot? Find(MethodBase method)
    {
        lock (nothing)
            return Slots().GetValueOrDefault(method.MethodHandle.Value);
    }

    public static void Changed()
    {
        Interlocked.Increment(ref version);
        if (filled)
            lock (nothing)
                Empty();
    }

    private static void Empty()
    {
        filled = false;
        foreach (Slot slot in slots!.Values)
            if (slot.Filled)
            {
                slot.Field.SetValue(null, null);
                slot.Filled = false;
            }
    }

    public static string Report() => report;

    // Called by the game before each of its steps (tmlpatch call:).
    public static void Refresh()
    {
        int now = Volatile.Read(ref version);
        if (filled || off)
            return;
        if (now != seen)
        {
            seen = now;
            quiet = 0;
            return;
        }
        if (++quiet != 60)
            return;
        lock (nothing)
        {
            var normal = new List<string>();
            int short_ = 0, copies = 0;
            filled = true;
            var states = new Dictionary<IntPtr, object>();
            var known = typeof(MonoMod.RuntimeDetour.DetourManager).GetField("detourStates", Any)?.GetValue(null) as IDictionary
                ?? throw new MissingFieldException("detourStates");
            foreach (DictionaryEntry e in known)
                if (e.Key is MethodInfo m and not System.Reflection.Emit.DynamicMethod)
                    states[m.MethodHandle.Value] = e.Value!;
            foreach (Slot slot in Slots().Values)
            {
                string why;
                try { why = Fill(slot, states, ref copies); }
                catch (Exception e) { why = $"{e.GetType().Name}: {e.Message}"; }
                if (why == "")
                    short_++;
                else if (why != "-")
                    normal.Add($"{slot.Name} ({why})");
            }
            report = $"{short_} hooked methods take the short way, {copies} of them a precompiled copy";
            Console.WriteLine($"[interp-hooks] {report}{(normal.Count == 0 ? "" : "; the normal way: " + string.Join(", ", normal))}");
            string other = Baked.Report();
            if (other != "")
                Console.WriteLine("[interp-hooks] edited, but not as in the precompiled copy: " + other);
            if (now != Volatile.Read(ref version))
                Empty();
        }
    }

    private static string Fill(Slot slot, Dictionary<IntPtr, object> states, ref int copies)
    {
        MethodInfo? end = slot.BodyStart ?? slot.PlainStart;
        var hooks = new List<MethodInfo>();
        if (states.TryGetValue(slot.Method.MethodHandle.Value, out object? state))
        {
            object list = Field(state, "detourList")!;
            if ((bool)Field(list, "HasILHook")!)
            {
                var edited = (MethodInfo?)Field(state, "EndOfChain");
                if (edited == null || !Starts.TryGetValue(edited, out end))
                    return "edited";
            }
            for (object? node = Field(list, "Next"); node != null; node = Field(node, "Next"))
                hooks.Add((MethodInfo)Field(Field(node, "Detour")!, "PublicTarget")!);
        }
        if (end == null)
            return "-";
        MethodInfo next = end;
        object bound = nothing;
        int count = slot.Method.GetParameters().Length + (slot.Method.IsStatic ? 0 : 1);
        for (int i = hooks.Count - 1; i >= 0; i--)
        {
            ParameterInfo[] takes = hooks[i].GetParameters();
            if (!hooks[i].IsStatic || takes.Length != count + 1 || !typeof(Delegate).IsAssignableFrom(takes[0].ParameterType))
                return $"{hooks[i].DeclaringType?.Name}.{hooks[i].Name}{(hooks[i].IsStatic ? "" : " belongs to an object")}";
            bound = Delegate.CreateDelegate(takes[0].ParameterType, bound, next);
            next = hooks[i];
        }
        slot.Field.SetValue(null, Delegate.CreateDelegate(slot.Field.FieldType, bound, next));
        slot.Filled = true;
        if (end == slot.EditedStart || end == slot.PlainStart)
            copies++;
        return "";
    }

    private static object? Field(object of, string name)
    {
        for (Type? t = of.GetType(); t != null; t = t.BaseType)
            if (t.GetField(name, Any | BindingFlags.DeclaredOnly) is { } f)
                return f.GetValue(of);
        throw new MissingFieldException(of.GetType().Name, name);
    }
}
