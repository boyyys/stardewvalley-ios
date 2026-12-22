// Small edits to a compiled assembly, so tModLoader and its libraries can run on Mono.
// Usage: tmlpatch <in.dll> <out.dll> <edit>...
//   Namespace.Type::Method                 makes a void method do nothing (e.g. startup code that
//                                          only works on Microsoft's CoreCLR runtime)
//   call:Type::Method=<dll>|Type::Method   calls another assembly's static method first
//   str:Type::Method=old|new               changes a text constant used in a method
using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: tmlpatch <in.dll> <out.dll> <Type::Method>...");
    return 2;
}
var resolver = new LenientResolver();
// tModLoader keeps its dependencies under Libraries/<package>/<version>/lib/..., so search
// every folder next to it that holds assemblies.
string root = Path.GetDirectoryName(Path.GetFullPath(args[0]))!;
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
    if (spec.StartsWith("call:"))
    {
        string[] halves = spec.Substring(5).Split('=');
        string[] where = halves[0].Split("::");
        string[] what = halves[1].Split('|');
        string[] callee = what[1].Split("::");
        var target = asm.MainModule.GetType(where[0])?.Methods.FirstOrDefault(m => m.Name == where[1] && m.HasBody);
        using var other = AssemblyDefinition.ReadAssembly(what[0]);
        var calleeDef = other.MainModule.GetType(callee[0])?.Methods.FirstOrDefault(m => m.Name == callee[1] && m.IsStatic);
        if (target == null || calleeDef == null)
        {
            Console.Error.WriteLine($"not found: {spec}");
            failed++;
            continue;
        }
        var il = target.Body.GetILProcessor();
        il.InsertBefore(target.Body.Instructions[0], il.Create(OpCodes.Call, asm.MainModule.ImportReference(calleeDef)));
        Console.WriteLine($"call {calleeDef.FullName} at the start of {target.FullName}");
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
