// Turns the listed void methods of an assembly into no-ops (used to skip tModLoader startup
// code that only works on Microsoft's CoreCLR runtime, e.g. hooks on its internal stack-trace
// methods, so the rest can be tested on Mono).
// Usage: tmlpatch <in.dll> <out.dll> <Namespace.Type::Method>...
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
var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(args[0]))!);
using var asm = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate });
int failed = 0;
foreach (string spec in args.Skip(2))
{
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
