// Precompiled copies of methods that mods edit.
//
// Mods like Calamity change the code of tModLoader's methods while they load ("IL edits"). The
// result only exists at run time, so an iPhone has to interpret it, which made drawing the blocks
// slow. The edits are the same every time, though:
//   1. A test run on GitHub notes what they change (HOOKS_RECORD=<folder>; Recorder below).
//   2. Packing makes a changed copy of each method with that, <method>__edited, which is then
//      precompiled like everything else (tmlpatch bake:). What the edits call lies in static fields.
//   3. Here, at run time: once a mod has edited a method, its code is compared with the copy. If
//      they are the same, the copy runs instead. If not (another version of the mod, another
//      setting), everything works as before, only slower.
// tmlpatch makes MonoMod call Generate where it would turn edited code into a method.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Utils;

public static class Baked
{
    private const string References = "MonoMod.Utils.DynamicReferenceManager";
    private static readonly string? record = Environment.GetEnvironmentVariable("HOOKS_RECORD");
    public static int Used, Unchanged, Different;
    private static readonly List<string> different = new();

    // state is MonoMod's record of the hooked method (DetourManager.ManagedDetourState).
    public static MethodInfo Generate(DynamicMethodDefinition edited, object state)
    {
        try
        {
            var source = (MethodBase)state.GetType().GetField("Source")!.GetValue(state)!;
            if (record != null)
            {
                try { Recorder.Note(source, edited.Definition, record); }
                catch (Exception e) { Console.WriteLine($"[edits] {source.DeclaringType}::{source.Name}: {e}"); }
            }
            else if (FastHooks.Find(source) is { } slot)
            {
                MethodInfo? copy = null, start = null;
                string why = "no copy";
                if (slot.Edited != null && Same(edited.Definition, slot.Edited, out why))
                    (copy, start) = (slot.Edited, slot.EditedStart);
                else if (slot.Plain != null && Same(edited.Definition, slot.Plain, out _))
                    (copy, start) = (slot.Plain, slot.PlainStart);
                lock (different)
                {
                    different.RemoveAll(d => d.StartsWith(slot.Name + ": "));
                    if (copy == null)
                        different.Add($"{slot.Name}: {why}");
                }
                if (copy != null)
                {
                    MethodInfo passOn = PassOn(source, copy);
                    FastHooks.Starts[passOn] = start!;
                    return passOn;
                }
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"[interp-hooks] precompiled copy: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
        }
        return edited.Generate();
    }

    public static string Report() { lock (different) return string.Join("; ", different); }

    // What MonoMod gets instead: a tiny method that calls the copy.
    private static MethodInfo PassOn(MethodBase source, MethodInfo copy)
    {
        Type[] types = source.GetParameters().Select(p => p.ParameterType).ToArray();
        if (!source.IsStatic)
            types = types.Prepend(source.DeclaringType!).ToArray();
        using var small = new DynamicMethodDefinition(copy.Name, copy.ReturnType, types);
        ILProcessor il = small.GetILProcessor();
        foreach (ParameterDefinition p in small.Definition.Parameters)
            il.Emit(Mono.Cecil.Cil.OpCodes.Ldarg, p);
        il.Emit(Mono.Cecil.Cil.OpCodes.Call, small.Module.ImportReference(copy));
        il.Emit(Mono.Cecil.Cil.OpCodes.Ret);
        return small.Generate();
    }

    private sealed class Code
    {
        public readonly List<string> Lines = new();
        public readonly List<string> Cells = new();                 // names of the fields (copy)
        public readonly List<int> CellLines = new();
        public readonly List<(int, int)> References = new();        // MonoMod's numbers (edited)
        public readonly Dictionary<int, MethodReference> Calls = new();     // by line
        public string Frame = "";
    }

    private static readonly Dictionary<MethodInfo, Code> copies = new();

    private static bool Same(MethodDefinition edited, MethodInfo copy, out string why)
    {
        Code? b;
        lock (copies)
            if (!copies.TryGetValue(copy, out b))
            {
                using var read = new DynamicMethodDefinition(copy);
                copies[copy] = b = Read(read.Definition);
            }
        Code a = Read(edited);
        why = "";
        if (a.Frame != b.Frame)
            why = $"other variables: {a.Frame} / {b.Frame}";
        for (int i = 0; why == "" && i < Math.Max(a.Lines.Count, b.Lines.Count); i++)
            if (i >= a.Lines.Count || i >= b.Lines.Count || a.Lines[i] != b.Lines[i])
                why = $"line {i} of {a.Lines.Count}/{b.Lines.Count}: {a.Lines.ElementAtOrDefault(i)} / {b.Lines.ElementAtOrDefault(i)}";
        if (why == "" && a.References.Count != b.Cells.Count)
            why = "other references";
        if (why != "")
        {
            why = why.Length > 300 ? why[..300] : why;
            return false;
        }
        for (int i = 0; i < b.Cells.Count; i++)
        {
            FieldInfo field = FastHooks.SlotsType!.GetField(b.Cells[i])!;
            object? value = DynamicReferenceManager.GetValue(new DynamicReferenceCell(a.References[i].Item1, a.References[i].Item2));
            // A delegate that a stand-in calls right after becomes one of the stand-in's own kind.
            if (value is Delegate call && b.Calls.TryGetValue(b.CellLines[i] + 1, out var passOn) && passOn.DeclaringType?.FullName == CodeLines.Slots
                && passOn.Name.StartsWith(CodeLines.PassOn))
                value = Delegate.CreateDelegate(FastHooks.SlotsType.GetNestedType("T" + passOn.Name.Split('#')[1])!, call.Target, call.Method);
            field.SetValue(null, value);
        }
        foreach (var (line, call) in b.Calls)
            if (call.DeclaringType?.FullName == CodeLines.Slots && call.Name.StartsWith(CodeLines.Mod))
            {
                FieldInfo field = FastHooks.SlotsType!.GetField("M" + call.Name.Split('#')[1])!;
                field.SetValue(null, Delegate.CreateDelegate(field.FieldType, (MethodInfo)a.Calls[line].ResolveReflection()));
            }
        return true;
    }

    // Lines with their jumps. "The object with number n" (MonoMod: two numbers and a call) and a
    // static field of HookSlots read the same.
    private static Code Read(MethodDefinition m)
    {
        var code = new Code();
        var body = m.Body;
        var all = body.Instructions;
        var place = new Dictionary<Instruction, int>();
        var kept = new List<(Instruction, string?)>();
        for (int i = 0; i < all.Count; i++)
        {
            place[all[i]] = kept.Count;
            if (i + 2 < all.Count && IsCell(all[i + 2], out string type) && CodeLines.Plain(all[i], false) is ("ldc.i4", int index)
                && CodeLines.Plain(all[i + 1], false) is ("ldc.i4", int hash))
            {
                place[all[i + 1]] = place[all[i + 2]] = kept.Count;
                code.References.Add((index, hash));
                kept.Add((all[i], "object " + type));
                i += 2;
            }
            else if (all[i].Operand is FieldReference f && f.DeclaringType.FullName == CodeLines.Slots)
            {
                code.Cells.Add(f.Name);
                code.CellLines.Add(kept.Count);
                kept.Add((all[i], "object " + CodeLines.Full(f.FieldType)));
            }
            else
                kept.Add((all[i], null));
        }
        string At(Instruction? i) => i == null ? "end" : place.TryGetValue(i, out int n) ? n.ToString() : "?";
        foreach (var (i, text) in kept)
        {
            var targets = CodeLines.Targets(i);
            if (i.Operand is MethodReference call)
                code.Calls[code.Lines.Count] = call;
            code.Lines.Add((text ?? CodeLines.Line(i, m.HasThis)) + (targets.Length == 0 ? "" : " -> " + string.Join(",", targets.Select(At))));
        }
        code.Frame = string.Join(",", body.Variables.Select(v => CodeLines.Full(v.VariableType))) + " | " + string.Join(",",
            body.ExceptionHandlers.Select(h => $"{h.HandlerType} {At(h.TryStart)}-{At(h.TryEnd)} {At(h.HandlerStart)}-{At(h.HandlerEnd)} {(h.FilterStart == null ? "" : At(h.FilterStart))} {CodeLines.Full(h.CatchType)}"));
        return code;
    }

    internal static bool IsCell(Instruction i, out string type)
    {
        type = "";
        if (i.Operand is not MethodReference m || m.DeclaringType.FullName != References || !m.Name.StartsWith("GetValue"))
            return false;
        type = m is GenericInstanceMethod g ? CodeLines.Full(g.GenericArguments[0]) : "System.Object";
        return true;
    }
}

// Writes down what mods change in a method: edits.json (which lines stay, where new ones go; the
// method's own lines only as check numbers, so none of the game's code is in it) and edits.dll (the
// new lines themselves, one method each).
internal static class Recorder
{
    private static readonly SortedDictionary<string, object> methods = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, MethodDefinition> parts = new();
    private static readonly Dictionary<string, string> files = new();
    private static ModuleDefinition? module;
    private static TypeDefinition? holder;
    private static System.Threading.Timer? writer;

    public static void Note(MethodBase source, MethodDefinition edited, string folder)
    {
        lock (methods)
        {
            string key = $"{source.DeclaringType!.FullName}::{source.Name}({string.Join(",", source.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name))})";
            if (module == null)
            {
                Directory.CreateDirectory(folder);
                module = ModuleDefinition.CreateModule("edits", ModuleKind.Dll);
                holder = new TypeDefinition("", "Edits", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
                module.Types.Add(holder);
                writer = new System.Threading.Timer(_ => Write(folder), null, 5000, 5000);
            }
            if (parts.Remove(key, out var old))
                holder!.Methods.Remove(old);
            methods.Remove(key);
            using var read = new DynamicMethodDefinition(source);
            MethodDefinition original = read.Definition;
            uint[] a = CodeLines.Hashes(original.Body), b = CodeLines.Hashes(edited.Body);
            int[]? map = CodeLines.Align(a, b);
            if (map == null)
            {
                Console.WriteLine($"[edits] {key}: too different");
                return;
            }
            var back = new int[b.Length];
            Array.Fill(back, -1);
            for (int i = 0; i < map.Length; i++)
                if (map[i] >= 0)
                    back[map[i]] = i;
            var part = new MethodDefinition("E" + ++number,
                Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
            foreach (var p in edited.Parameters)
                part.Parameters.Add(new ParameterDefinition(module.ImportReference(p.ParameterType)));
            var outside = new SortedSet<string>();
            foreach (var v in edited.Body.Variables)
                part.Body.Variables.Add(new VariableDefinition(module.ImportReference(v.VariableType)));
            foreach (var v in edited.Body.Variables.Skip(original.Body.Variables.Count))
                Where(v.VariableType, outside);
            var place = new Dictionary<Instruction, int>();
            for (int i = 0; i < edited.Body.Instructions.Count; i++)
                place[edited.Body.Instructions[i]] = i;
            var placeBefore = new Dictionary<Instruction, int>();
            for (int i = 0; i < original.Body.Instructions.Count; i++)
                placeBefore[original.Body.Instructions[i]] = i;
            int At(Instruction? i) => i == null ? -1 : place.TryGetValue(i, out int n) ? n : -2;
            var lines = new List<int>();            // for each line of the edited method: the old line, or -1 - new line
            var jumps = new List<int[]>();          // [line, its targets...] where they aren't simply the old ones
            var stop = Instruction.Create(Mono.Cecil.Cil.OpCodes.Nop);
            for (int i = 0; i < b.Length; i++)
            {
                Instruction line = edited.Body.Instructions[i];
                int[] targets = CodeLines.Targets(line).Select(At).ToArray();
                if (back[i] >= 0)
                {
                    lines.Add(back[i]);
                    int[] usual = CodeLines.Targets(original.Body.Instructions[back[i]]).Select(t => t == null ? -1 : map[placeBefore[t]]).ToArray();
                    if (!usual.SequenceEqual(targets) || usual.Contains(-1))
                        jumps.Add(targets.Prepend(i).ToArray());
                    continue;
                }
                lines.Add(-1 - part.Body.Instructions.Count);
                if (targets.Length > 0)
                    jumps.Add(targets.Prepend(i).ToArray());
                part.Body.Instructions.Add(Copy(line, part, stop));
                if (line.Operand is MemberReference used && line.OpCode.OperandType != OperandType.InlineNone)
                    Where(used, outside);
            }
            part.Body.Instructions.Add(stop);
            part.Body.Instructions.Add(Instruction.Create(Mono.Cecil.Cil.OpCodes.Ret));
            holder!.Methods.Add(part);
            parts[key] = part;
            methods[key] = new
            {
                type = source.DeclaringType.FullName, name = source.Name, count = source.GetParameters().Length,
                parameters = source.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name).ToArray(),
                part = part.Name, old = string.Concat(a.Select(h => h.ToString("x8"))), lines, jumps,
                variables = original.Body.Variables.Count,
                handlers = edited.Body.ExceptionHandlers.Select(h => new[] { At(h.TryStart), At(h.TryEnd), At(h.HandlerStart), At(h.HandlerEnd), At(h.FilterStart) }).ToArray(),
                handlersBefore = original.Body.ExceptionHandlers.Count,
                uses = outside.ToArray(),
            };
            Console.WriteLine($"[edits] {key}: {a.Length} lines, {map.Count(x => x < 0)} removed, {part.Body.Instructions.Count - 2} new, uses {string.Join(" ", outside)}");
        }
    }

    private static Instruction Copy(Instruction i, MethodDefinition to, Instruction stop)
    {
        var copy = Instruction.Create(Mono.Cecil.Cil.OpCodes.Nop);
        copy.OpCode = i.OpCode.Code == Code.Ldc_I4_S ? Mono.Cecil.Cil.OpCodes.Ldc_I4 : i.OpCode;
        if (i.OpCode.OperandType == OperandType.InlineNone)
            return copy;
        if (i.OpCode.Code == Code.Ldc_I4_S)
        {
            copy.Operand = Convert.ToInt32(i.Operand);
            return copy;
        }
        copy.Operand = i.Operand switch
        {
            MethodReference { DeclaringType: null } m => Standin(m),
            Instruction => stop,
            Instruction[] many => many.Select(_ => stop).ToArray(),
            ParameterDefinition p => to.Parameters[p.Index],
            VariableDefinition v => to.Body.Variables[v.Index],
            MethodReference m => module!.ImportReference(m),
            FieldReference f => module!.ImportReference(f),
            TypeReference t => module!.ImportReference(t),
            _ => i.Operand,
        };
        return copy;
    }

    private static MethodReference Standin(MethodReference m)
    {
        MethodInfo real = ((DynamicMethodReference)m).DynamicMethod;
        var standin = new MethodDefinition(CodeLines.Full(m) + "#" + holder!.Methods.Count,
            Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static, module!.ImportReference(real.ReturnType));
        // The last one is the delegate, often of a kind that only the mod knows; any delegate will do.
        foreach (var p in real.GetParameters().SkipLast(1))
            standin.Parameters.Add(new ParameterDefinition(module.ImportReference(p.ParameterType)));
        standin.Parameters.Add(new ParameterDefinition(module.ImportReference(typeof(Delegate))));
        standin.Body.Instructions.Add(Instruction.Create(Mono.Cecil.Cil.OpCodes.Ldnull));
        standin.Body.Instructions.Add(Instruction.Create(Mono.Cecil.Cil.OpCodes.Throw));
        holder.Methods.Add(standin);
        return standin;
    }

    // The libraries that something is from, its type arguments included.
    private static void Where(MemberReference? used, SortedSet<string> names)
    {
        switch (used)
        {
            case null or GenericParameter: return;
            case GenericInstanceType g: Where(g.ElementType, names); foreach (var t in g.GenericArguments) Where(t, names); return;
            case TypeSpecification s: Where(s.ElementType, names); return;
            case TypeReference t: names.Add(t.Scope?.Name ?? "?"); return;
            case GenericInstanceMethod g: foreach (var t in g.GenericArguments) Where(t, names); break;
            // Calls of a mod's static method get a stand-in; what matters is what they take.
            case DynamicMethodReference d:
                foreach (var p in d.DynamicMethod.GetParameters().SkipLast(1)) Where(module!.ImportReference(p.ParameterType), names);
                return;
            case MethodReference { HasThis: false } m when m is not GenericInstanceMethod && (m.DeclaringType == null || IsMod(m.DeclaringType)):
                foreach (var p in m.Parameters) Where(p.ParameterType, names);
                Where(m.ReturnType, names);
                return;
        }
        Where(used.DeclaringType, names);
    }

    private static bool IsMod(TypeReference t) => t is not TypeSpecification && t.Scope?.Name is { } name
        && !name.StartsWith("System") && name is not ("tModLoader" or "FNA" or "ReLogic" or "MonoMod.Utils" or "mscorlib" or "netstandard");

    private static int number, written;

    private static void Write(string folder)
    {
        lock (methods)
        {
            if (written == number)
                return;
            try
            {
                module!.Write(Path.Combine(folder, "edits.dll"));
                File.WriteAllText(Path.Combine(folder, "edits.json"), JsonSerializer.Serialize(methods));
                written = number;
                Console.WriteLine($"[edits] {methods.Count} methods written");
            }
            catch (Exception e) { Console.WriteLine("[edits] " + e); written = number; }
        }
    }
}
