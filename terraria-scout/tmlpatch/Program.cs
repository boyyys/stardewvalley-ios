// Small edits to a compiled assembly, so tModLoader and its libraries can run on Mono.
// Usage: tmlpatch <in.dll> <out.dll> <edit>...
//   Namespace.Type::Method                 makes a void method do nothing (e.g. startup code that
//                                          only works on Microsoft's CoreCLR runtime)
//   call:Type::Method=<dll>|Type::Method   calls another assembly's static method first
//   after:Type::Method=<dll>|Type::Method  the same, but last, wherever the method returns
//   unless:Type::Method=<dll>|Type::Method the method returns at once (with a blank value) when
//                                          another assembly's static method says true
//   adjust:Type::Method>Type::field=<dll>|Type::Method
//                                          before the method returns, a static field gets the value
//                                          that another assembly's static method makes of it
//   swap:Type::Method[@Type::Method]=<dll>|Type::Method
//                                          calls to a (library) method go to another assembly's
//                                          static method with the same parameters (for a method of
//                                          an object, the object comes first); with @, only
//                                          the calls inside that one method
//   str:Type::Method=old|new               changes a text constant used in a method
//   forward:Type::Method=Type::Other       a static method only passes its first arguments on to
//                                          another static method of the assembly
//   first:Type::Method                     a method only returns its first argument
//   empty:Type::Method                     a method only returns a blank object of its return type
//   done:Type::Method                      a method that returns a Task does nothing
//   true:Type::Method                      a method that returns a bool only returns true
//   nothrow:Type::Method                   a method carries on where it would throw (for its checks
//                                          of picture sizes, in the test with stand-in pictures)
//   nohook:Type::Method                    leaves out the MonoMod hooks created in a method
//   interp:<list>                          keeps the methods in the list (lines of assembly, type,
//                                          method, parameter types, separated by tabs; interphooks'
//                                          log) in the interpreter: marks them NoInlining and
//                                          NoOptimization, see patch_mono_terraria.py. With "wrap" as
//                                          a fifth part, for methods that mods only wrap and don't edit,
//                                          the method's own code moves to <method>__body, which can
//                                          still be precompiled; the method itself only calls that.
//   bake:<list>|<edits.json>               precompiled copies of the methods in that list that mods
//                                          edit, with the mods' edits (interphooks/Baked.cs)
//   slots:<list>                           a short way through the hooks of those methods, which
//                                          the assembly's own calls then use (interphooks/FastHooks.cs)
//   copies:Type::Method=<dll>|Type::Method calls of DynamicMethodDefinition.Generate() in a method go
//                                          to another assembly's static method, with "this" as well
//   public:<type>                          makes a type and everything in it public
//   tiles:                                 reads of the world's blocks go straight to where they are
//   unpainted:                             no painted copies of the pictures of blocks without paint
//   inline:<size>                          small methods of classes with a start method of their own
//                                          are built into their callers (all in Tiles.cs)
//   nohash:Type::Method                    drops the comparison of an object's hash code
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: tmlpatch <in.dll> <out.dll> <Type::Method>...");
    return 2;
}
var resolver = new LenientResolver();
// tModLoader keeps its dependencies under Libraries/<package>/<version>/lib/..., so search
// every folder next to it that holds assemblies.
string root = Path.GetDirectoryName(Path.GetFullPath(args[0]))!;
// ... also when the assembly itself is one of those dependencies.
int libraries = root.IndexOf(Path.DirectorySeparatorChar + "Libraries" + Path.DirectorySeparatorChar, StringComparison.Ordinal);
if (libraries > 0)
    root = root[..libraries];
resolver.AddSearchDirectory(root);
foreach (string dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
    if (Directory.EnumerateFiles(dir, "*.dll").Any())
        resolver.AddSearchDirectory(dir);
using var asm = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Deferred });
int failed = 0;
foreach (string spec in args.Skip(2))
{
    // call:<Type::Method>=<assembly path>|<Type::Method>  inserts a call to a public static
    // parameterless method of another assembly at the start of the first method.
    // call?: the same, if the first method exists.
    if (spec.StartsWith("call:") || spec.StartsWith("call?:"))
    {
        string[] halves = spec.Substring(spec.IndexOf(':') + 1).Split('=');
        string[] where = halves[0].Split("::");
        string[] what = halves[1].Split('|');
        string[] callee = what[1].Split("::");
        var target = asm.MainModule.GetType(where[0])?.Methods.FirstOrDefault(m => m.Name == where[1] && m.HasBody);
        using var other = AssemblyDefinition.ReadAssembly(what[0]);
        var calleeDef = other.MainModule.GetType(callee[0])?.Methods.FirstOrDefault(m => m.Name == callee[1] && m.IsStatic);
        if (target == null || calleeDef == null)
        {
            Console.Error.WriteLine($"not found: {spec}");
            if (!spec.StartsWith("call?:") || calleeDef == null) failed++;
            continue;
        }
        var il = target.Body.GetILProcessor();
        il.InsertBefore(target.Body.Instructions[0], il.Create(OpCodes.Call, asm.MainModule.ImportReference(calleeDef)));
        Console.WriteLine($"call {calleeDef.FullName} at the start of {target.FullName}");
        continue;
    }
    if (spec.StartsWith("after:") || spec.StartsWith("adjust:"))
    {
        string[] halves = spec.Substring(spec.IndexOf(':') + 1).Split('=');
        string[] left = halves[0].Split('>');
        string[] what = halves[1].Split('|');
        string[] callee = what[1].Split("::");
        MethodDefinition? method = FindMethod(left[0]);
        FieldDefinition? field = null;
        if (left.Length > 1)
        {
            string[] f = left[1].Split("::");
            field = asm.MainModule.GetType(f[0])?.Fields.FirstOrDefault(x => x.Name == f[1] && x.IsStatic);
        }
        using var other = AssemblyDefinition.ReadAssembly(what[0]);
        var target = other.MainModule.GetType(callee[0])?.Methods.FirstOrDefault(m => m.Name == callee[1] && m.IsStatic
            && (field == null ? m.Parameters.Count == 0 && m.ReturnType.FullName == "System.Void"
                : m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == field.FieldType.FullName && m.ReturnType.FullName == field.FieldType.FullName));
        if (method == null || target == null || (left.Length > 1 && field == null) || method.ReturnType.MetadataType != MetadataType.Void)
        {
            Console.Error.WriteLine($"not found or types differ: {spec}");
            failed++;
            continue;
        }
        var reference = asm.MainModule.ImportReference(target);
        method.Body.SimplifyMacros();
        var il = method.Body.GetILProcessor();
        var returns = method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList();
        foreach (Instruction ret in returns)
        {
            // The old "return" becomes the first of the new instructions, so jumps to it still land.
            Instruction last = il.Create(OpCodes.Ret);
            il.InsertAfter(ret, last);
            if (field != null)
            {
                il.InsertBefore(last, il.Create(OpCodes.Call, reference));
                il.InsertBefore(last, il.Create(OpCodes.Stsfld, field));
                (ret.OpCode, ret.Operand) = (OpCodes.Ldsfld, field);
            }
            else
                (ret.OpCode, ret.Operand) = (OpCodes.Call, reference);
        }
        method.Body.OptimizeMacros();
        Console.WriteLine($"{what[1]}{(field != null ? " adjusts " + field.FullName : "")} at the end of {method.FullName} ({returns.Count}x)");
        continue;
    }
    if (spec.StartsWith("forward:"))
    {
        string[] halves = spec.Substring(8).Split('=');
        MethodDefinition? from = FindMethod(halves[0]);
        MethodDefinition? to = FindMethod(halves[1]);
        if (from == null || to == null || !from.IsStatic || !to.IsStatic || to.Parameters.Count > from.Parameters.Count)
        {
            Console.Error.WriteLine($"not found or not static: {spec}");
            failed++;
            continue;
        }
        from.Body.Instructions.Clear();
        from.Body.ExceptionHandlers.Clear();
        from.Body.Variables.Clear();
        var il = from.Body.GetILProcessor();
        for (int i = 0; i < to.Parameters.Count; i++)
            il.Emit(OpCodes.Ldarg, from.Parameters[i]);
        il.Emit(OpCodes.Call, to);
        il.Emit(OpCodes.Ret);
        Console.WriteLine($"{from.FullName} -> {to.FullName}");
        continue;
    }
    if (spec.StartsWith("first:") || spec.StartsWith("empty:"))
    {
        MethodDefinition? method = FindMethod(spec.Substring(6));
        bool first = spec.StartsWith("first:");
        if (method == null || (first && (method.Parameters.Count == 0 || method.Parameters[0].ParameterType.FullName != method.ReturnType.FullName)))
        {
            Console.Error.WriteLine($"not found or types differ: {spec}");
            failed++;
            continue;
        }
        method.Body.Instructions.Clear();
        method.Body.ExceptionHandlers.Clear();
        method.Body.Variables.Clear();
        var il = method.Body.GetILProcessor();
        if (first)
            il.Emit(OpCodes.Ldarg, method.Parameters[0]);
        else
        {
            var module = asm.MainModule;
            var core = module.TypeSystem.CoreLibrary;
            var typeRef = new TypeReference("System", "Type", module, core);
            var handle = new TypeReference("System", "RuntimeTypeHandle", module, core) { IsValueType = true };
            var fromHandle = new MethodReference("GetTypeFromHandle", typeRef, typeRef);
            fromHandle.Parameters.Add(new ParameterDefinition(handle));
            var blank = new MethodReference("GetUninitializedObject", module.TypeSystem.Object,
                new TypeReference("System.Runtime.CompilerServices", "RuntimeHelpers", module, core));
            blank.Parameters.Add(new ParameterDefinition(typeRef));
            il.Emit(OpCodes.Ldtoken, method.ReturnType);
            il.Emit(OpCodes.Call, fromHandle);
            il.Emit(OpCodes.Call, blank);
            il.Emit(OpCodes.Castclass, method.ReturnType);
        }
        il.Emit(OpCodes.Ret);
        Console.WriteLine($"{(first ? "returns its argument" : "returns a blank object")}: {method.FullName}");
        continue;
    }
    if (spec.StartsWith("swap:"))
    {
        string[] halves = spec.Substring(5).Split('=');
        string[] from = halves[0].Split('@');
        string[] old = from[0].Split("::");
        string[] what = halves[1].Split('|');
        string[] callee = what[1].Split("::");
        using var other = AssemblyDefinition.ReadAssembly(what[0]);
        var target = other.MainModule.GetType(callee[0])?.Methods.FirstOrDefault(m => m.Name == callee[1] && m.IsStatic);
        MethodDefinition? only = from.Length > 1 ? FindMethod(from[1]) : null;
        int swapped = 0;
        if (target != null && (from.Length == 1 || only != null))
        {
            var reference = asm.MainModule.ImportReference(target);
            foreach (var m in only != null ? new[] { only } : asm.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody))
                foreach (Instruction i in m.Body.Instructions)
                    if (i.Operand is MethodReference r && r.Name == old[1] && r.DeclaringType.FullName == old[0]
                        && (r.HasThis && r.Name != ".ctor" ? new[] { old[0] } : Array.Empty<string>())
                            .Concat(r.Parameters.Select(x => x.ParameterType.FullName)).SequenceEqual(target.Parameters.Select(x => x.ParameterType.FullName)))
                    {
                        i.OpCode = OpCodes.Call;
                        i.Operand = reference;
                        swapped++;
                    }
        }
        Console.WriteLine($"{swapped} calls to {from[0]} now go to {what[1]}{(only != null ? " in " + only.FullName : "")}");
        if (swapped == 0)
            failed++;
        continue;
    }
    if (spec.StartsWith("unless:"))
    {
        string[] halves = spec.Substring(7).Split('='), what = halves[1].Split('|'), callee = what[1].Split("::");
        MethodDefinition? m = FindMethod(halves[0]);
        using var other = AssemblyDefinition.ReadAssembly(what[0]);
        var ask = other.MainModule.GetType(callee[0])?.Methods.FirstOrDefault(x => x.Name == callee[1] && x.IsStatic && x.ReturnType.MetadataType == MetadataType.Boolean);
        if (m == null || ask == null)
        {
            Console.Error.WriteLine($"not found: {spec}");
            failed++;
            continue;
        }
        var il = m.Body.GetILProcessor();
        var first = m.Body.Instructions[0];
        var start = new List<Instruction> { il.Create(OpCodes.Call, asm.MainModule.ImportReference(ask)), il.Create(OpCodes.Brfalse, first) };
        if (m.ReturnType.MetadataType != MetadataType.Void)
        {
            var blank = new VariableDefinition(m.ReturnType);
            m.Body.Variables.Add(blank);
            m.Body.InitLocals = true;
            start.Add(il.Create(OpCodes.Ldloca, blank));
            start.Add(il.Create(OpCodes.Initobj, m.ReturnType));
            start.Add(il.Create(OpCodes.Ldloc, blank));
        }
        start.Add(il.Create(OpCodes.Ret));
        foreach (var i in start)
            il.InsertBefore(first, i);
        Console.WriteLine($"asks first: {m.FullName}");
        continue;
    }
    if (spec.StartsWith("true:"))
    {
        MethodDefinition? m = FindMethod(spec.Substring(5));
        if (m == null || m.ReturnType.MetadataType != MetadataType.Boolean)
        {
            Console.Error.WriteLine($"not found: {spec}");
            failed++;
            continue;
        }
        m.Body = new MethodBody(m);
        m.Body.GetILProcessor().Emit(OpCodes.Ldc_I4_1);
        m.Body.GetILProcessor().Emit(OpCodes.Ret);
        Console.WriteLine($"returns true: {m.FullName}");
        continue;
    }
    if (spec.StartsWith("nothrow:"))
    {
        MethodDefinition? m = FindMethod(spec.Substring(8));
        var throws = m?.Body.Instructions.Where(i => i.OpCode == OpCodes.Throw).ToList();
        if (throws == null || throws.Count == 0)
        {
            Console.Error.WriteLine($"not found: {spec}");
            failed++;
            continue;
        }
        foreach (Instruction i in throws)
            i.OpCode = OpCodes.Pop;
        Console.WriteLine($"no longer throws ({throws.Count} places): {m!.FullName}");
        continue;
    }
    if (spec.StartsWith("done:"))
    {
        MethodDefinition? method = FindMethod(spec.Substring(5));
        if (method == null || method.ReturnType.FullName != "System.Threading.Tasks.Task")
        {
            Console.Error.WriteLine($"not found or no Task: {spec}");
            failed++;
            continue;
        }
        method.Body.Instructions.Clear();
        method.Body.ExceptionHandlers.Clear();
        method.Body.Variables.Clear();
        var completed = new MethodReference("get_CompletedTask", method.ReturnType, method.ReturnType) { HasThis = false };
        var il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Call, completed);
        il.Emit(OpCodes.Ret);
        Console.WriteLine($"does nothing: {method.FullName}");
        continue;
    }
    if (spec.StartsWith("nohook:"))
    {
        var method = FindMethod(spec.Substring(7));
        var creations = method?.Body.Instructions.Where(i => i.OpCode == OpCodes.Newobj && i.Operand is MethodReference r
            && r.DeclaringType.FullName is "MonoMod.RuntimeDetour.Hook" or "MonoMod.RuntimeDetour.ILHook").ToList();
        if (creations == null || creations.Count == 0)
        {
            Console.Error.WriteLine($"not found: {spec}");
            failed++;
            continue;
        }
        var il = method!.Body.GetILProcessor();
        foreach (var creation in creations)
        {
            int count = ((MethodReference)creation.Operand).Parameters.Count;
            creation.OpCode = OpCodes.Pop; // changed in place, so branches here still land
            creation.Operand = null;
            il.InsertAfter(creation, il.Create(OpCodes.Ldnull));
            for (int i = 1; i < count; i++)
                il.InsertAfter(creation, il.Create(OpCodes.Pop));
        }
        Console.WriteLine($"no hook: {method.FullName} ({creations.Count}x)");
        continue;
    }
    if (spec.StartsWith("bake:"))
    {
        string[] f = spec.Substring(5).Split('|');
        failed += Copies.Bake(asm, f[0], f.Length > 1 ? f[1] : null);
        continue;
    }
    if (spec.StartsWith("slots:"))
    {
        failed += Copies.Slots(asm, spec.Substring(6));
        continue;
    }
    if (spec.StartsWith("public:"))
    {
        failed += Copies.Public(asm, spec.Substring(7));
        continue;
    }
    if (spec == "tiles:")
    {
        failed += Tiles.Direct(asm);
        continue;
    }
    if (spec == "unpainted:")
    {
        failed += Tiles.Unpainted(asm);
        continue;
    }
    if (spec.StartsWith("inline:"))
    {
        failed += Tiles.Small(asm, int.Parse(spec.Substring(7)));
        continue;
    }
    if (spec.StartsWith("nohash:"))
    {
        failed += Copies.NoHash(FindMethod(spec.Substring(7)));
        continue;
    }
    if (spec.StartsWith("copies:"))
    {
        string[] halves = spec.Substring(7).Split('=');
        string[] what = halves[1].Split('|');
        string[] callee = what[1].Split("::");
        using var other = AssemblyDefinition.ReadAssembly(what[0]);
        var target = other.MainModule.GetType(callee[0])?.Methods.FirstOrDefault(m => m.Name == callee[1] && m.IsStatic);
        MethodDefinition? method = FindMethod(halves[0]);
        var makes = method?.Body.Instructions.Where(i => i.Operand is MethodReference { Name: "Generate", Parameters.Count: 0 }).ToList();
        if (target == null || makes is not { Count: > 0 })
        {
            Console.Error.WriteLine($"not found: {spec}");
            failed++;
            continue;
        }
        foreach (Instruction i in makes)
        {
            method!.Body.GetILProcessor().InsertBefore(i, Instruction.Create(OpCodes.Ldarg_0));
            i.OpCode = OpCodes.Call;
            i.Operand = asm.MainModule.ImportReference(target);
        }
        Console.WriteLine($"{method!.FullName} makes its methods with {what[1]}");
        continue;
    }
    if (spec.StartsWith("interp:"))
    {
        int marked = 0, missing = 0, wrapped = 0;
        foreach (string line in File.ReadAllLines(spec.Substring(7)).Distinct())
        {
            string[] f = line.Split('\t');
            if (f.Length < 4 || f[0] != asm.Name.Name)
                continue;
            // Parameter types are only compared by number and simple name; marking one overload
            // too many just leaves it in the interpreter too.
            string typeName = f[1].Split('[')[0].Replace('+', '/');
            string[] parameters = f[3].Length == 0 ? Array.Empty<string>() : SplitTypes(f[3]);
            var found = asm.MainModule.GetType(typeName)?.Methods
                .Where(m => m.Name == f[2] && m.HasBody && m.Parameters.Count == parameters.Length).ToList();
            if (found == null || found.Count == 0)
            {
                Console.Error.WriteLine($"  not found: {line}");
                missing++;
                continue;
            }
            foreach (var m in found)
            {
                if (f.Length > 4 && f[4] == "wrap" && MoveBody(m))
                    wrapped++;
                m.ImplAttributes |= MethodImplAttributes.NoInlining | MethodImplAttributes.NoOptimization;
                m.ImplAttributes &= ~MethodImplAttributes.AggressiveInlining;
                marked++;
            }
        }
        Console.WriteLine($"{asm.Name.Name}: {marked} methods kept in the interpreter, the code of {wrapped} of them precompiled, {missing} not found");
        continue;
    }
    if (spec.StartsWith("str:"))
    {
        string[] halves = spec.Substring(4).Split('=');
        string[] where = halves[0].Split("::");
        string[] change = halves[1].Split('|');
        var users = (asm.MainModule.GetType(where[0])?.Methods.Where(m => m.Name == where[1] && m.HasBody) ?? Enumerable.Empty<MethodDefinition>())
            .SelectMany(m => m.Body.Instructions)
            .Where(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == change[0]).ToList();
        if (users.Count == 0)
        {
            Console.Error.WriteLine($"not found: {spec}");
            failed++;
            continue;
        }
        foreach (var i in users)
            i.Operand = change[1];
        Console.WriteLine($"{halves[0]}: \"{change[0]}\" -> \"{change[1]}\" ({users.Count}x)");
        continue;
    }
    string[] parts = spec.Split("::");
    var type = asm.MainModule.GetType(parts[0]);
    var methods = type?.Methods.Where(m => m.Name == parts[1] && m.HasBody).ToList();
    if (methods == null || methods.Count == 0)
    {
        Console.Error.WriteLine($"not found: {spec}");
        failed++;
        continue;
    }
    foreach (var m in methods)
    {
        if (m.ReturnType.MetadataType != MetadataType.Void)
        {
            Console.Error.WriteLine($"not void, skipped: {spec}");
            failed++;
            continue;
        }
        m.Body.Instructions.Clear();
        m.Body.ExceptionHandlers.Clear();
        m.Body.Variables.Clear();
        m.Body.GetILProcessor().Emit(OpCodes.Ret);
        Console.WriteLine($"no-op: {m.FullName}");
    }
}
asm.Write(args[1]);
return failed == 0 ? 0 : 1;

MethodDefinition? FindMethod(string name)
{
    string[] where = name.Split("::");
    return asm.MainModule.GetType(where[0])?.Methods.FirstOrDefault(m => m.Name == where[1] && m.HasBody);
}

// Splits "A,B`1[[X, asm, ...]],C" at the commas outside brackets.
// Moves a method's code to a new method next to it and leaves a call to that.
static bool MoveBody(MethodDefinition m)
{
    if (m.HasGenericParameters || m.DeclaringType.HasGenericParameters || m.IsConstructor || m.IsAbstract || m.IsPInvokeImpl ||
        m.DeclaringType.Methods.Any(o => o.Name == m.Name + "__body" && o.Parameters.Count == m.Parameters.Count))
        return false;
    var body = new MethodDefinition(m.Name + "__body",
        MethodAttributes.Private | MethodAttributes.HideBySig | (m.IsStatic ? MethodAttributes.Static : 0), m.ReturnType)
        { ImplAttributes = m.ImplAttributes, HasThis = m.HasThis };
    foreach (var p in m.Parameters)
        body.Parameters.Add(new ParameterDefinition(p.Name, p.Attributes & (ParameterAttributes.In | ParameterAttributes.Out), p.ParameterType));
    m.DeclaringType.Methods.Add(body);
    var code = m.Body;
    var to = body.Body;
    to.InitLocals = code.InitLocals;
    to.MaxStackSize = code.MaxStackSize;
    foreach (var v in code.Variables)
        to.Variables.Add(new VariableDefinition(v.VariableType));
    foreach (var i in code.Instructions.ToList())
    {
        if (i.Operand is ParameterDefinition p)
            i.Operand = p.Index < 0 ? to.ThisParameter : body.Parameters[p.Index];
        else if (i.Operand is VariableDefinition v)
            i.Operand = to.Variables[v.Index];
        to.Instructions.Add(i);
    }
    foreach (var h in code.ExceptionHandlers)
        to.ExceptionHandlers.Add(h);
    m.Body = new MethodBody(m);
    var il = m.Body.GetILProcessor();
    if (m.HasThis)
        il.Emit(OpCodes.Ldarg_0);
    foreach (var p in m.Parameters)
        il.Emit(OpCodes.Ldarg, p);
    il.Emit(OpCodes.Call, body);
    il.Emit(OpCodes.Ret);
    m.Body.OptimizeMacros();
    return true;
}

// tModLoader references assemblies it doesn't ship (e.g. JetBrains.Annotations); nothing here
// needs them, so a reference that can't be found is left unresolved.
sealed class LenientResolver : DefaultAssemblyResolver
{
    public override AssemblyDefinition? Resolve(AssemblyNameReference name)
    {
        try { return base.Resolve(name); }
        catch (AssemblyResolutionException) { return null; }
    }
}

partial class Program
{
    internal static string[] SplitTypes(string list)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < list.Length; i++)
        {
            if (list[i] == '[') depth++;
            else if (list[i] == ']') depth--;
            else if (list[i] == ',' && depth == 0)
            {
                parts.Add(list[start..i]);
                start = i + 1;
            }
        }
        parts.Add(list[start..]);
        return parts.ToArray();
    }
}
