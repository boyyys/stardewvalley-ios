using System.Reflection;
using Mono.Cecil;
using TypeAttributes = Mono.Cecil.TypeAttributes;
using MethodAttributes = Mono.Cecil.MethodAttributes;
using FieldAttributes = Mono.Cecil.FieldAttributes;
using ParameterAttributes = Mono.Cecil.ParameterAttributes;
using Mono.Cecil.Cil;
using SVMono.GameFixes;
using SVMono.SmapiPatcher;

namespace SVMono.Tests;

/// <summary>Checks that the game's title safe area is narrowed by the iPhone's unsafe side edges.</summary>
internal static class SafeAreaTests
{
    public static void Run(string fixesPath, Action<bool, string> assert)
    {
        try
        {
            TestAdjust(assert);
            TestPatch(fixesPath, assert);
        }
        finally
        {
            SafeArea.EdgeSource = null;
        }
    }

    private static void TestAdjust(Action<bool, string> assert)
    {
        // iPhone 17 Pro Max in landscape: 62 pt of 956 on each side.
        SafeArea.EdgeSource = () => (62f / 956f, 62f / 956f);
        int x = 0, y = 0, w = 1912, h = 880;
        SafeArea.Adjust(ref x, ref y, ref w, ref h);
        assert(x == 124 && w == 1912 - 248 && y == 0 && h == 880, $"Safe area: moves in from both sides, keeps top and bottom (x={x}, w={w}, y={y}, h={h})");

        SafeArea.EdgeSource = () => (0f, 0f);
        x = 10; y = 20; w = 300; h = 200;
        SafeArea.Adjust(ref x, ref y, ref w, ref h);
        assert(x == 10 && y == 20 && w == 300 && h == 200, "Safe area: no unsafe edges (or the switch off) leaves the game's area alone");

        SafeArea.EdgeSource = () => (0.4f, 0.4f);
        x = 0; y = 0; w = 1000; h = 500;
        SafeArea.Adjust(ref x, ref y, ref w, ref h);
        assert(x == 0 && w == 1000, "Safe area: nonsense edge values are ignored");
    }

    private static void TestPatch(string fixesPath, Action<bool, string> assert)
    {
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("SafeAreaTestGame", new Version(1, 0)), "SafeAreaTestGame", ModuleKind.Dll);
        ModuleDefinition mod = asm.MainModule;
        TypeReference valueType = mod.ImportReference(typeof(ValueType));

        var rect = new TypeDefinition("Microsoft.Xna.Framework", "Rectangle",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout, valueType);
        foreach (string f in new[] { "X", "Y", "Width", "Height" })
            rect.Fields.Add(new FieldDefinition(f, FieldAttributes.Public, mod.TypeSystem.Int32));
        mod.Types.Add(rect);
        var viewport = new TypeDefinition("Microsoft.Xna.Framework.Graphics", "Viewport",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout, valueType);
        viewport.Fields.Add(new FieldDefinition("Width", FieldAttributes.Public, mod.TypeSystem.Int32));
        mod.Types.Add(viewport);

        var ext = new TypeDefinition("StardewValley.Extensions", "ViewportExtensions",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class, mod.TypeSystem.Object);
        mod.Types.Add(ext);
        var get = new MethodDefinition("GetTitleSafeArea", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, rect);
        get.Parameters.Add(new ParameterDefinition("vp", ParameterAttributes.None, viewport));
        ext.Methods.Add(get);
        var r = new VariableDefinition(rect);
        get.Body.Variables.Add(r);
        get.Body.InitLocals = true;
        ILProcessor il = get.Body.GetILProcessor();
        il.Emit(OpCodes.Ldloca, r);
        il.Emit(OpCodes.Initobj, rect);
        il.Emit(OpCodes.Ldloca, r);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, viewport.Fields[0]);
        il.Emit(OpCodes.Stfld, rect.Fields[2]);
        il.Emit(OpCodes.Ldloca, r);
        il.Emit(OpCodes.Ldc_I4, 880);
        il.Emit(OpCodes.Stfld, rect.Fields[3]);
        il.Emit(OpCodes.Ldloc, r);
        il.Emit(OpCodes.Ret);

        using var fixesAsm = AssemblyDefinition.ReadAssembly(fixesPath);
        int patched = SafeAreaPatcher.PatchTitleSafeArea(mod, fixesAsm.MainModule.GetType("SVMono.GameFixes.SafeArea"));
        assert(patched == 1, $"SafeAreaPatcher finds GetTitleSafeArea (patched {patched})");

        using var output = new MemoryStream();
        asm.Write(output);
        Assembly loaded = Assembly.Load(output.ToArray());
        Type vpType = loaded.GetType("Microsoft.Xna.Framework.Graphics.Viewport")!;
        object vp = Activator.CreateInstance(vpType)!;
        vpType.GetField("Width")!.SetValue(vp, 1912);
        SafeArea.EdgeSource = () => (62f / 956f, 62f / 956f);
        object result = loaded.GetType("StardewValley.Extensions.ViewportExtensions")!.GetMethod("GetTitleSafeArea")!.Invoke(null, new[] { vp })!;
        int Get(string f) => (int)result.GetType().GetField(f)!.GetValue(result)!;
        assert(Get("X") == 124 && Get("Width") == 1664 && Get("Y") == 0 && Get("Height") == 880,
            $"SafeAreaPatcher: the game's safe area now skips the Dynamic Island side edges (x={Get("X")}, w={Get("Width")})");
    }
}
