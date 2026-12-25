// The parts of tmlpatch that make mods' hooks and edits fast on an iPhone; what they are for is
// in ../interphooks/FastHooks.cs and Baked.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

static class Copies
{
    const MethodAttributes Hidden = MethodAttributes.Assembly | MethodAttributes.HideBySig;

    // The methods of a hook list (see interp: in Program.cs), and whether mods only wrap each.
    public static IEnumerable<(MethodDefinition Method, bool Wrapped)> Listed(ModuleDefinition module, string list)
    {
        var seen = new HashSet<MethodDefinition>();
        foreach (string line in File.ReadAllLines(list))
        {
            string[] f = line.Split('\t');
            if (f.Length < 4 || f[0] != module.Assembly.Name.Name)
                continue;
            int count = f[3].Length == 0 ? 0 : Program.SplitTypes(f[3]).Length;
            foreach (var m in module.GetType(f[1].Split('[')[0].Replace('+', '/'))?.Methods.Where(m => m.Name == f[2] && m.HasBody && m.Parameters.Count == count) ?? Array.Empty<MethodDefinition>())
                if (seen.Add(m))
                    yield return (m, f.Length > 4 && f[4] == "wrap");
        }
    }

    static bool Possible(MethodDefinition m) => !m.HasGenericParameters && !m.DeclaringType.HasGenericParameters && !m.DeclaringType.IsValueType
        && !m.IsConstructor && !m.IsAbstract && !m.IsVirtual && m.HasBody && m.ReturnType is not ByReferenceType;

    static MethodDefinition? Sibling(MethodDefinition m, string ending) => m.DeclaringType.Methods.FirstOrDefault(o => o.Name == m.Name + ending
        && o.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(m.Parameters.Select(p => p.ParameterType.FullName)));

    static TypeDefinition Holder(ModuleDefinition module)
    {
        var holder = module.GetType(CodeLines.Slots);
        if (holder == null)
            module.Types.Add(holder = new TypeDefinition("", CodeLines.Slots, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, module.TypeSystem.Object));
        return holder;
    }

    // An empty method like m next to it.
    static MethodDefinition Like(MethodDefinition m, string ending)
    {
        var like = new MethodDefinition(m.Name + ending, Hidden | (m.IsStatic ? MethodAttributes.Static : 0), m.ReturnType) { HasThis = m.HasThis };
        foreach (var p in m.Parameters)
            like.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes & (ParameterAttributes.In | ParameterAttributes.Out), p.ParameterType));
        m.DeclaringType.Methods.Add(like);
        return like;
    }

    static ParameterDefinition Argument(MethodDefinition m, int index) => m.HasThis ? index == 0 ? m.Body.ThisParameter : m.Parameters[index - 1] : m.Parameters[index];

    // The same instruction for another method. Its jumps still point to the old method's.
    static Instruction Copy(Instruction i, MethodDefinition to, bool separateThis, Func<object, object>? import = null)
    {
        var copy = Instruction.Create(OpCodes.Nop);
        var (op, operand) = CodeLines.Plain(i, separateThis);
        copy.OpCode = i.OpCode;
        copy.Operand = i.Operand is MemberReference && import != null ? import(i.Operand) : i.Operand;
        switch (op)
        {
            case "ldarg": case "ldarga": case "starg":
                copy.OpCode = op == "ldarg" ? OpCodes.Ldarg : op == "ldarga" ? OpCodes.Ldarga : OpCodes.Starg;
                copy.Operand = Argument(to, (int)operand!);
                break;
            case "ldloc": case "ldloca": case "stloc":
                copy.OpCode = op == "ldloc" ? OpCodes.Ldloc : op == "ldloca" ? OpCodes.Ldloca : OpCodes.Stloc;
                copy.Operand = to.Body.Variables[(int)operand!];
                break;
        }
        return copy;
    }

    static void Retarget(Instruction i, Func<Instruction, Instruction> to)
    {
        if (i.Operand is Instruction one) i.Operand = to(one);
        else if (i.Operand is Instruction[] many) i.Operand = many.Select(to).ToArray();
    }

    // <method>__plain: the method as it is, precompiled, for edits that change nothing.
    static void Plain(MethodDefinition m)
    {
        var copy = Like(m, "__plain");
        copy.Body.InitLocals = m.Body.InitLocals;
        foreach (var v in m.Body.Variables)
            copy.Body.Variables.Add(new VariableDefinition(v.VariableType));
        var made = m.Body.Instructions.ToDictionary(i => i, i => Copy(i, copy, m.HasThis));
        foreach (var i in m.Body.Instructions)
        {
            Retarget(made[i], t => made[t]);
            copy.Body.Instructions.Add(made[i]);
        }
        Instruction? At(Instruction? i) => i == null ? null : made[i];
        foreach (var h in m.Body.ExceptionHandlers)
            copy.Body.ExceptionHandlers.Add(new ExceptionHandler(h.HandlerType)
            {
                CatchType = h.CatchType, TryStart = At(h.TryStart), TryEnd = At(h.TryEnd), HandlerStart = At(h.HandlerStart),
                HandlerEnd = At(h.HandlerEnd), FilterStart = At(h.FilterStart),
            });
        copy.Body.SimplifyMacros();
        copy.Body.OptimizeMacros();
    }

    // The edits mention tModLoader's own types and methods as another library's; here they are at home.
    static bool IsOwn(ModuleDefinition module, TypeReference t) => t.Scope is AssemblyNameReference r && r.Name == module.Assembly.Name.Name;

    static TypeReference Own(ModuleDefinition module, TypeReference t)
    {
        switch (t)
        {
            case TypeDefinition or GenericParameter: return t;
            case GenericInstanceType g:
                var same = new GenericInstanceType(Own(module, g.ElementType));
                foreach (var a in g.GenericArguments) same.GenericArguments.Add(Own(module, a));
                return same;
            case ByReferenceType r: return new ByReferenceType(Own(module, r.ElementType));
            case PointerType p: return new PointerType(Own(module, p.ElementType));
            case PinnedType p: return new PinnedType(Own(module, p.ElementType));
            case ArrayType a: return a.IsVector ? new ArrayType(Own(module, a.ElementType)) : new ArrayType(Own(module, a.ElementType), a.Rank);
            case TypeSpecification: return t;
            default: return IsOwn(module, t) ? module.GetType(t.FullName) ?? throw new Exception("no type " + t.FullName) : t;
        }
    }

    static MethodReference Own(MethodReference m)
    {
        var module = m.Module;
        if (m is GenericInstanceMethod g)
        {
            var same = new GenericInstanceMethod(Own(g.ElementMethod));
            foreach (var a in g.GenericArguments) same.GenericArguments.Add(Own(module, a));
            return same;
        }
        if (m.DeclaringType is not TypeSpecification && IsOwn(module, m.DeclaringType))
        {
            string[] takes = m.Parameters.Select(p => CodeLines.Full(p.ParameterType)).ToArray();
            return module.GetType(m.DeclaringType.FullName)?.Methods.FirstOrDefault(x => x.Name == m.Name && x.GenericParameters.Count == m.GenericParameters.Count
                && x.Parameters.Select(p => CodeLines.Full(p.ParameterType)).SequenceEqual(takes)) ?? throw new Exception("no method " + m.FullName);
        }
        m.DeclaringType = Own(module, m.DeclaringType);
        m.ReturnType = Own(module, m.ReturnType);
        foreach (var p in m.Parameters)
            p.ParameterType = Own(module, p.ParameterType);
        return m;
    }

    static FieldReference Own(FieldReference f)
    {
        var module = f.Module;
        if (f.DeclaringType is not TypeSpecification && IsOwn(module, f.DeclaringType))
            return module.GetType(f.DeclaringType.FullName)?.Fields.FirstOrDefault(x => x.Name == f.Name) ?? throw new Exception("no field " + f.FullName);
        f.DeclaringType = Own(module, f.DeclaringType);
        f.FieldType = Own(module, f.FieldType);
        return f;
    }

    static int cells, standins;

    static MethodDefinition Standin(ModuleDefinition module, string name, MethodReference like)
    {
        var method = new MethodDefinition(name, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, Own(module, module.ImportReference(like.ReturnType)));
        foreach (var p in like.Parameters)
            method.Parameters.Add(new ParameterDefinition(Own(module, module.ImportReference(p.ParameterType))));
        Holder(module).Methods.Add(method);
        return method;
    }

    // Calls the delegate that comes last with the arguments before it.
    static MethodDefinition PassOn(ModuleDefinition module, MethodReference like)
    {
        var method = Standin(module, like.Name.Split('#')[0] + "#" + standins++, like);
        var last = method.Parameters[^1];
        if (last.ParameterType is TypeSpecification)
            throw new Exception("a delegate of a general kind: " + last.ParameterType.FullName);
        var invoke = new MethodReference("Invoke", method.ReturnType, last.ParameterType) { HasThis = true };
        var il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg, last);
        foreach (var p in method.Parameters.SkipLast(1))
        {
            invoke.Parameters.Add(new ParameterDefinition(p.ParameterType));
            il.Emit(OpCodes.Ldarg, p);
        }
        il.Emit(OpCodes.Callvirt, invoke);
        il.Emit(OpCodes.Ret);
        method.Body.OptimizeMacros();
        return method;
    }

    // Calls a mod's static method through a delegate, which Baked.cs fills in.
    static MethodDefinition OfMod(ModuleDefinition module, MethodReference like)
    {
        int n = standins++;
        var method = Standin(module, CodeLines.Mod + CodeLines.Full(like) + "#" + n, like);
        var type = Delegate(module, "T" + n, method.ReturnType, method.Parameters.Select(p => p.ParameterType));
        var field = new FieldDefinition("M" + n, FieldAttributes.Public | FieldAttributes.Static, type);
        Holder(module).Fields.Add(field);
        var il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Ldsfld, field);
        foreach (var p in method.Parameters)
            il.Emit(OpCodes.Ldarg, p);
        il.Emit(OpCodes.Callvirt, type.Methods.First(m => m.Name == "Invoke"));
        il.Emit(OpCodes.Ret);
        method.Body.OptimizeMacros();
        return method;
    }

    static TypeReference Library(ModuleDefinition module, string space, string name, bool value = false) =>
        module.GetTypeReferences().FirstOrDefault(t => t.Namespace == space && t.Name == name) ?? new TypeReference(space, name, module, module.TypeSystem.CoreLibrary, value);

    static TypeDefinition Delegate(ModuleDefinition module, string name, TypeReference returns, IEnumerable<TypeReference> takes)
    {
        var type = new TypeDefinition("", name, TypeAttributes.NestedPublic | TypeAttributes.Sealed, Library(module, "System", "MulticastDelegate"));
        var make = new MethodDefinition(".ctor", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, module.TypeSystem.Void) { ImplAttributes = MethodImplAttributes.Runtime };
        make.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
        make.Parameters.Add(new ParameterDefinition(module.TypeSystem.IntPtr));
        type.Methods.Add(make);
        var invoke = new MethodDefinition("Invoke", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.Virtual | MethodAttributes.NewSlot, returns) { ImplAttributes = MethodImplAttributes.Runtime };
        foreach (var t in takes)
            invoke.Parameters.Add(new ParameterDefinition(t));
        type.Methods.Add(invoke);
        Holder(module).NestedTypes.Add(type);
        return type;
    }

    // <method>__edited: the method with a mod's changes (Recorder in Baked.cs wrote them down).
    // "" when it worked, otherwise why not.
    static string Edited(MethodDefinition m, JsonElement e, ModuleDefinition parts)
    {
        var module = m.Module;
        string[] known = { "tModLoader", "FNA", "ReLogic", "MonoMod.Utils", "netstandard", "mscorlib" };
        string? foreign = e.GetProperty("uses").EnumerateArray().Select(u => u.GetString()!).FirstOrDefault(u => !known.Contains(u) && !u.StartsWith("System"));
        if (foreign != null)
            return $"uses {foreign}";
        string old = e.GetProperty("old").GetString()!;
        uint[] before = Enumerable.Range(0, old.Length / 8).Select(i => Convert.ToUInt32(old.Substring(i * 8, 8), 16)).ToArray();
        uint[] mine = CodeLines.Hashes(m.Body);
        // The method may have small changes of this port's own compared to the one in the test run.
        int[]? map = CodeLines.Align(before, mine);
        int same = map?.Count(x => x >= 0) ?? 0;
        if (map == null || same < before.Length * 0.9 - 2)
            return $"another version of the method ({same} of {before.Length} lines the same)";
        int variables = e.GetProperty("variables").GetInt32();
        if (m.Body.Variables.Count != variables || m.Body.ExceptionHandlers.Count != e.GetProperty("handlersBefore").GetInt32()
            || e.GetProperty("handlers").GetArrayLength() != m.Body.ExceptionHandlers.Count)
            return "other variables or handlers";
        var part = parts.GetType("Edits").Methods.First(x => x.Name == e.GetProperty("part").GetString());
        int[] lines = e.GetProperty("lines").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        var jumps = e.GetProperty("jumps").EnumerateArray().ToDictionary(x => x[0].GetInt32(), x => x.EnumerateArray().Skip(1).Select(y => y.GetInt32()).ToArray());

        var copy = Like(m, "__edited");
        copy.Body.InitLocals = true;
        foreach (var v in m.Body.Variables)
            copy.Body.Variables.Add(new VariableDefinition(v.VariableType));
        foreach (var v in part.Body.Variables.Skip(variables))
            copy.Body.Variables.Add(new VariableDefinition(Own(module, module.ImportReference(v.VariableType, copy))));
        object Import(object o) => o switch
        {
            MethodReference { DeclaringType.FullName: "Edits" } x => PassOn(module, x),
            MethodReference { HasThis: false, DeclaringType: not TypeSpecification } x when x is not GenericInstanceMethod
                && !known.Contains(x.DeclaringType.Scope.Name) && !x.DeclaringType.Scope.Name.StartsWith("System") => OfMod(module, x),
            MethodReference x => Own(module.ImportReference(x, copy)), FieldReference x => Own(module.ImportReference(x, copy)),
            TypeReference x => Own(module, module.ImportReference(x, copy)), _ => o,
        };
        // Mine that the test run's method doesn't have: before which of its lines do they come?
        var here = new Dictionary<int, int>();
        for (int i = 0; i < map.Length; i++)
            if (map[i] >= 0)
                here[map[i]] = i;
        var extra = new Dictionary<int, List<Instruction>>();
        for (int i = mine.Length - 1, next = before.Length; i >= 0; i--)
            if (here.TryGetValue(i, out int line)) next = line;
            else (extra.TryGetValue(next, out var l) ? l : extra[next] = new()).Insert(0, m.Body.Instructions[i]);

        var to = copy.Body.Instructions;
        var made = new Dictionary<Instruction, Instruction>();          // mine -> its copy
        var at = new Instruction?[lines.Length + 1];                    // line of the edited method -> its copy
        var kept = new HashSet<int>(lines.Where(x => x >= 0));
        var fresh = new List<(Instruction, int)>();
        void Extra(int line)
        {
            if (extra.Remove(line, out var l))
                foreach (var i in l)
                {
                    made[i] = Copy(i, copy, m.HasThis);
                    to.Add(made[i]);
                }
        }
        int upTo = 0;                                                   // old lines whose extras are in
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i] < 0)
            {
                at[i] = Copy(part.Body.Instructions[-1 - lines[i]], copy, false, Import);
                fresh.Add((at[i]!, i));
                to.Add(at[i]!);
                continue;
            }
            for (; upTo <= lines[i]; upTo++)
                Extra(upTo);
            if (map[lines[i]] < 0)
                continue;                                               // changed by this port; its version is in as an extra
            Instruction own = m.Body.Instructions[map[lines[i]]];
            made[own] = at[i] = Copy(own, copy, m.HasThis);
            to.Add(at[i]!);
        }
        for (; upTo <= before.Length; upTo++)
            Extra(upTo);
        for (int i = lines.Length - 1; i >= 0; i--)
            at[i] ??= at[i + 1];
        foreach (var (own, i) in made.ToList())
            if (i.Operand is Instruction or Instruction[] && !CodeLines.Targets(i).All(t => made.ContainsKey(t!))
                && !jumps.ContainsKey(Array.IndexOf(at, i)))
                return "a jump to a line that is gone";
        for (int i = 0; i < lines.Length; i++)
            if (at[i] is { } line && (lines[i] < 0 || map[lines[i]] >= 0))
            {
                if (jumps.TryGetValue(i, out int[]? targets))
                {
                    if (targets.Any(t => t < 0 || at[t] == null))
                        return "a jump out of the method";
                    if (line.Operand is Instruction) line.Operand = at[targets[0]];
                    else if (line.Operand is Instruction[]) line.Operand = targets.Select(t => at[t]!).ToArray();
                }
                else
                    Retarget(line, t => made[t]);
            }
        foreach (var i in made.Values.Except(at.Where(x => x != null)!))
            Retarget(i!, t => made[t]);
        int n = 0;
        foreach (var h in m.Body.ExceptionHandlers)
        {
            int[] place = e.GetProperty("handlers")[n++].EnumerateArray().Select(x => x.GetInt32()).ToArray();
            Instruction? At(int i) => place[i] < 0 ? null : at[place[i]];
            copy.Body.ExceptionHandlers.Add(new ExceptionHandler(h.HandlerType)
            {
                CatchType = h.CatchType, TryStart = At(0), TryEnd = At(1), HandlerStart = At(2), HandlerEnd = At(3), FilterStart = At(4),
            });
        }
        // What the edits call: "the object with number n" becomes a static field.
        foreach (var (i, _) in fresh)
        {
            int k = to.IndexOf(i);
            if (i.Operand is not MethodReference { DeclaringType.FullName: "MonoMod.Utils.DynamicReferenceManager" } get || !get.Name.StartsWith("GetValue"))
                continue;
            if (k < 2 || get is not GenericInstanceMethod generic || CodeLines.Plain(to[k - 1], true).Op != "ldc.i4" || CodeLines.Plain(to[k - 2], true).Op != "ldc.i4")
                return "an object without a type";
            var field = new FieldDefinition("C" + cells++, FieldAttributes.Public | FieldAttributes.Static, generic.GenericArguments[0]);
            Holder(module).Fields.Add(field);
            Instruction first = to[k - 2], hash = to[k - 1];
            foreach (var j in to)
                Retarget(j, t => t == hash || t == i ? first : t);
            first.OpCode = OpCodes.Ldsfld;
            first.Operand = field;
            to.RemoveAt(k);
            to.RemoveAt(k - 1);
        }
        copy.Body.SimplifyMacros();
        copy.Body.OptimizeMacros();
        return "";
    }

    // bake:<list>|<edits.json>: copies of the methods in a hook list that mods edit
    public static int Bake(AssemblyDefinition asm, string list, string? edits)
    {
        JsonDocument? json = null;
        ModuleDefinition? parts = null;
        if (edits != null && File.Exists(edits))
        {
            json = JsonDocument.Parse(File.ReadAllText(edits));
            parts = ModuleDefinition.ReadModule(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(edits))!, "edits.dll"));
        }
        int plain = 0, edited = 0;
        foreach (var (m, wrapped) in Listed(asm.MainModule, list).ToList())
        {
            if (wrapped || !Possible(m))
            {
                if (!wrapped)
                    Console.WriteLine($"  no copy of {m.FullName}");
                continue;
            }
            Plain(m);
            plain++;
            foreach (var e in json?.RootElement.EnumerateObject().Select(x => x.Value) ?? Array.Empty<JsonElement>())
            {
                if (e.GetProperty("type").GetString()!.Replace('+', '/') != m.DeclaringType.FullName || e.GetProperty("name").GetString() != m.Name
                    || e.GetProperty("count").GetInt32() != m.Parameters.Count
                    || !e.GetProperty("parameters").EnumerateArray().Select(p => p.GetString()!).Zip(m.Parameters, (p, q) => p.Contains('`') || p.Split('.', '+')[^1] == q.ParameterType.FullName.Split('.', '/')[^1]).All(x => x))
                    continue;
                string why;
                var holder = Holder(asm.MainModule);
                int methods = holder.Methods.Count, fields = holder.Fields.Count, types = holder.NestedTypes.Count;
                try { why = Edited(m, e, parts!); }
                catch (Exception x) { why = x.GetType().Name + ": " + x.Message + x.StackTrace?.Split('\n')[0]; }
                if (why == "")
                    edited++;
                else
                {
                    if (Sibling(m, "__edited") is { } bad)
                        m.DeclaringType.Methods.Remove(bad);
                    while (holder.Methods.Count > methods) holder.Methods.RemoveAt(methods);
                    while (holder.Fields.Count > fields) holder.Fields.RemoveAt(fields);
                    while (holder.NestedTypes.Count > types) holder.NestedTypes.RemoveAt(types);
                    Console.WriteLine($"  edited copy of {m.DeclaringType.Name}.{m.Name}: {why}");
                }
            }
        }
        Console.WriteLine($"{asm.Name.Name}: {plain} methods that mods edit have a precompiled copy, {edited} of them with the mods' edits, {cells} objects in them");
        return 0;
    }

    // slots:<list>: the fields for FastHooks and the methods that look there first
    public static int Slots(AssemblyDefinition asm, string list)
    {
        var module = asm.MainModule;
        var holder = Holder(module);
        var handle = Library(module, "System", "RuntimeMethodHandle", true);
        var fast = new Dictionary<MethodDefinition, MethodDefinition>();
        var handles = new List<MethodDefinition?>();
        var untouched = new HashSet<MethodDefinition>();                // mods look for the calls in these
        foreach (var (m, wrapped) in Listed(module, list).ToList())
        {
            if (!wrapped)
                untouched.Add(m);
            if (!Possible(m))
                continue;
            int n = handles.Count / 6;
            var type = Delegate(module, "D" + n, m.ReturnType, (m.HasThis ? new TypeReference[] { m.DeclaringType } : Array.Empty<TypeReference>()).Concat(m.Parameters.Select(p => p.ParameterType)));
            var invoke = type.Methods.First(x => x.Name == "Invoke");
            var field = new FieldDefinition("S" + n, FieldAttributes.Public | FieldAttributes.Static, type);
            holder.Fields.Add(field);

            // The end of a chain: an object that isn't used, then "this" and the rest.
            MethodDefinition? Start(MethodDefinition? code, string name)
            {
                if (code == null)
                    return null;
                var start = new MethodDefinition(name + n, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, m.ReturnType);
                start.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
                foreach (var p in invoke.Parameters)
                    start.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes, p.ParameterType));
                holder.Methods.Add(start);
                var il = start.Body.GetILProcessor();
                foreach (var p in start.Parameters.Skip(1))
                    il.Emit(OpCodes.Ldarg, p);
                il.Emit(OpCodes.Call, code);
                il.Emit(OpCodes.Ret);
                start.Body.OptimizeMacros();
                return start;
            }
            var body = Sibling(m, "__body");
            if (body != null)
                body.Attributes = body.Attributes & ~MethodAttributes.MemberAccessMask | MethodAttributes.Assembly;
            var edited = Sibling(m, "__edited");
            var plain = Sibling(m, "__plain");
            handles.AddRange(new[] { m, Start(body, "B"), edited, Start(edited, "E"), plain, Start(plain, "P") });

            var way = Like(m, "__fast");
            way.Body.InitLocals = true;
            way.Body.Variables.Add(new VariableDefinition(type));
            var code = way.Body.GetILProcessor();
            var normal = code.Create(OpCodes.Nop);
            code.Emit(OpCodes.Ldsfld, field);
            code.Emit(OpCodes.Stloc_0);
            code.Emit(OpCodes.Ldloc_0);
            code.Emit(OpCodes.Brfalse, normal);
            code.Emit(OpCodes.Ldloc_0);
            for (int i = 0; i < invoke.Parameters.Count; i++)
                code.Emit(OpCodes.Ldarg, Argument(way, i));
            code.Emit(OpCodes.Callvirt, invoke);
            code.Emit(OpCodes.Ret);
            code.Append(normal);
            for (int i = 0; i < invoke.Parameters.Count; i++)
                code.Emit(OpCodes.Ldarg, Argument(way, i));
            code.Emit(OpCodes.Call, m);
            code.Emit(OpCodes.Ret);
            way.Body.OptimizeMacros();
            fast[m] = way;
        }
        int calls = 0;
        var ways = fast.Values.ToHashSet();
        foreach (var m in module.GetTypes().Where(t => t != holder).SelectMany(t => t.Methods).Where(m => m.HasBody && !ways.Contains(m) && !untouched.Contains(m)))
            foreach (var i in m.Body.Instructions)
                if (i.OpCode.Code is Code.Call or Code.Callvirt && i.Operand is MethodDefinition d && fast.TryGetValue(d, out var way)
                    && i.Previous?.OpCode.OpCodeType != OpCodeType.Prefix)
                {
                    i.Operand = way;
                    calls++;
                }

        var all = new MethodDefinition("Methods", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, new ArrayType(handle));
        holder.Methods.Add(all);
        var list_ = all.Body.GetILProcessor();
        list_.Emit(OpCodes.Ldc_I4, handles.Count);
        list_.Emit(OpCodes.Newarr, handle);
        for (int i = 0; i < handles.Count; i++)
            if (handles[i] != null)
            {
                list_.Emit(OpCodes.Dup);
                list_.Emit(OpCodes.Ldc_I4, i);
                list_.Emit(OpCodes.Ldtoken, handles[i]);
                list_.Emit(OpCodes.Stelem_Any, handle);
            }
        list_.Emit(OpCodes.Ret);
        Console.WriteLine($"{asm.Name.Name}: a short way for the hooks of {fast.Count} methods, used by {calls} calls");
        return fast.Count == 0 ? 1 : 0;
    }

    // public:<type>: everybody may use a type and what is in it, and the type still finds its own
    // methods, which it looks up as private ones.
    public static int Public(AssemblyDefinition asm, string name)
    {
        var type = asm.MainModule.GetType(name);
        if (type == null)
        {
            Console.Error.WriteLine($"not found: {name}");
            return 1;
        }
        type.Attributes = type.Attributes & ~TypeAttributes.VisibilityMask | TypeAttributes.Public;
        foreach (var t in type.NestedTypes)
            t.Attributes = t.Attributes & ~TypeAttributes.VisibilityMask | TypeAttributes.NestedPublic;
        foreach (var m in type.Methods.Where(m => !m.IsConstructor))
            m.Attributes = m.Attributes & ~MethodAttributes.MemberAccessMask | MethodAttributes.Public;
        int looks = 0;
        const int hidden = (int)(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static), any = hidden | (int)System.Reflection.BindingFlags.Public;
        foreach (var i in type.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions))
            if (i.Next?.Operand is MethodReference { Name: "GetMethod" } && CodeLines.Plain(i, false) is ("ldc.i4", hidden))
            {
                i.OpCode = OpCodes.Ldc_I4;
                i.Operand = any;
                looks++;
            }
        Console.WriteLine($"{name}: public, with {type.NestedTypes.Count} types and {type.Methods.Count} methods; {looks} of its own looks changed");
        return looks > 0 ? 0 : 1;
    }

    // nohash:<Type::Method>: DynamicReferenceManager compares an object's hash code each time it is
    // looked up, which Mono works out slowly. It then compares the expected number with itself.
    public static int NoHash(MethodDefinition? m)
    {
        var get = m?.Body.Instructions.FirstOrDefault(i => i.Operand is MethodReference { Name: "GetHashCode" });
        if (get?.Next?.Next is not { Operand: MethodReference { Name: "get_Hash" } } wanted)
        {
            Console.Error.WriteLine($"no hash code compared in {m?.FullName}");
            return 1;
        }
        var il = m!.Body.GetILProcessor();
        Instruction address = get.Next;
        get.OpCode = OpCodes.Pop;
        get.Operand = null;
        il.InsertAfter(get, il.Create(OpCodes.Call, (MethodReference)wanted.Operand));
        var again = Instruction.Create(OpCodes.Nop);
        again.OpCode = address.OpCode;
        again.Operand = address.Operand;
        il.InsertAfter(get, again);
        Console.WriteLine($"{m.FullName} no longer asks for hash codes");
        return 0;
    }
}
