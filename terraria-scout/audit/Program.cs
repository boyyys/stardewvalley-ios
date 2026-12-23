// Lists what in tModLoader depends on the operating system, to plan the iPhone port.
// Prints only names of methods and libraries, never code.
// Usage: audit <tModLoader folder>
using Mono.Cecil;
using Mono.Cecil.Cil;

string root = args[0];
var dlls = Directory.GetFiles(root, "*.dll", SearchOption.AllDirectories)
    .Where(f => !f.Contains("/Native/") && !f.Contains("/runtimes/win") && !f.Contains("tModPorter") && !f.Contains(".resources.dll"))
    .OrderBy(f => f).ToList();
var modules = new List<(string file, ModuleDefinition module)>();
foreach (var f in dlls)
    try { modules.Add((Path.GetRelativePath(root, f), ModuleDefinition.ReadModule(f))); } catch (BadImageFormatException) { }

Console.WriteLine("##### assemblies");
foreach (var (file, m) in modules)
    Console.WriteLine($"{new FileInfo(Path.Combine(root, file)).Length / 1024,7} KB  {file}");
Console.WriteLine("##### native libraries shipped");
foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".dylib") || f.Contains(".so") && !f.EndsWith(".sh")).OrderBy(f => f))
    Console.WriteLine($"{new FileInfo(f).Length / 1024,7} KB  {Path.GetRelativePath(root, f)}");

IEnumerable<TypeDefinition> All(IEnumerable<TypeDefinition> types) => types.SelectMany(t => All(t.NestedTypes).Prepend(t));

Console.WriteLine("##### calls into native libraries");
foreach (var (file, m) in modules)
    foreach (var lib in All(m.Types).SelectMany(t => t.Methods).Where(x => x.IsPInvokeImpl && x.PInvokeInfo != null)
                 .GroupBy(x => x.PInvokeInfo.Module.Name).OrderBy(g => g.Key))
    {
        var names = lib.Select(x => x.PInvokeInfo.EntryPoint).Distinct().ToList();
        Console.WriteLine($"{Path.GetFileName(file)} -> {lib.Key}: {names.Count}" + (names.Count <= 12 ? "  " + string.Join(" ", names) : ""));
    }

var watch = new (string group, Func<MethodReference, bool> hit)[]
{
    ("which system am I on", r => r.DeclaringType.FullName is "System.OperatingSystem" or "System.Runtime.InteropServices.RuntimeInformation" || r.Name == "get_OSVersion"),
    ("ReLogic platform", r => r.DeclaringType.FullName == "ReLogic.OS.Platform"),
    ("starts other programs", r => r.DeclaringType.FullName == "System.Diagnostics.Process" && r.Name is "Start"),
    ("registry, windows, pipes", r => r.DeclaringType.Namespace is "Microsoft.Win32" or "System.Windows.Forms" or "System.IO.Pipes" or "System.Management"),
    ("loads native libraries", r => r.DeclaringType.FullName == "System.Runtime.InteropServices.NativeLibrary"),
    ("makes code at run time", r => r.DeclaringType.Namespace == "System.Reflection.Emit" && r.Name == ".ctor" || r.Name is "DefineDynamicAssembly"),
    ("native pointers to delegates", r => r.DeclaringType.FullName == "System.Runtime.InteropServices.Marshal" && r.Name.Contains("DelegateForFunctionPointer")),
    ("ends the program", r => r.DeclaringType.FullName == "System.Environment" && r.Name is "Exit" or "FailFast"),
    ("special folders", r => r.DeclaringType.FullName == "System.Environment" && r.Name is "GetFolderPath" or "GetCommandLineArgs"),
    ("current folder", r => r.DeclaringType.FullName == "System.IO.Directory" && r.Name is "GetCurrentDirectory" or "SetCurrentDirectory"),
};
var mine = new HashSet<string> { "tModLoader.dll", "ReLogic.dll", "FNA.dll", "Steamworks.NET.dll", "TerrariaHooks.dll" };
foreach (var (group, hit) in watch)
{
    Console.WriteLine($"##### {group}");
    foreach (var (file, m) in modules.Where(x => mine.Contains(Path.GetFileName(x.file)) || group == "makes code at run time"))
        foreach (var method in All(m.Types).SelectMany(t => t.Methods).Where(x => x.HasBody))
        {
            var found = method.Body.Instructions.Where(i => i.Operand is MethodReference r && hit(r))
                .Select(i => ((MethodReference)i.Operand).Name.Replace("get_", "")).Distinct().ToList();
            if (found.Count > 0)
                Console.WriteLine($"{Path.GetFileNameWithoutExtension(file)}: {method.DeclaringType.FullName}::{method.Name}  [{string.Join(", ", found)}]");
        }
}
