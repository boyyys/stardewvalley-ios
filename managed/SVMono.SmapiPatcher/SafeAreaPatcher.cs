using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace SVMono.SmapiPatcher;

public static class SafeAreaPatcher
{
    /// <summary>
    /// Makes the game's GetTitleSafeArea(Viewport) extension (StardewValley.Extensions) pass the
    /// rectangle it returns through SafeArea.Adjust(ref x, ref y, ref width, ref height), so the mine
    /// level number and other edge HUD stay clear of the Dynamic Island. Returns the number of methods
    /// patched.
    /// </summary>
    public static int PatchTitleSafeArea(ModuleDefinition game, TypeDefinition safeAreaType)
    {
        MethodDefinition? adjust = safeAreaType.Methods.FirstOrDefault(m => m.Name == "Adjust" && m.Parameters.Count == 4);
        if (adjust == null)
            return 0;
        MethodReference adjustRef = game.ImportReference(adjust);

        int patched = 0;
        foreach (TypeDefinition type in game.GetTypes().Where(t => t.Namespace == "StardewValley.Extensions" || t.Namespace == "StardewValley"))
        {
            foreach (MethodDefinition method in type.Methods.Where(m =>
                m.Name == "GetTitleSafeArea" && m.IsStatic && m.HasBody && m.Parameters.Count == 1 &&
                m.Parameters[0].ParameterType.Name == "Viewport" && m.ReturnType.Name == "Rectangle"))
            {
                TypeReference rect = method.ReturnType;
                FieldReference Field(string name) => new(name, game.TypeSystem.Int32, rect);
                method.Body.SimplifyMacros();
                var result = new VariableDefinition(rect);
                method.Body.Variables.Add(result);
                ILProcessor il = method.Body.GetILProcessor();
                foreach (Instruction ret in method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
                {
                    // Turn the return itself into the first new instruction, so jumps to it still land here.
                    ret.OpCode = OpCodes.Stloc;
                    ret.Operand = result;
                    var added = new List<Instruction>();
                    foreach (string f in new[] { "X", "Y", "Width", "Height" })
                    {
                        added.Add(il.Create(OpCodes.Ldloca, result));
                        added.Add(il.Create(OpCodes.Ldflda, Field(f)));
                    }
                    added.Add(il.Create(OpCodes.Call, adjustRef));
                    added.Add(il.Create(OpCodes.Ldloc, result));
                    added.Add(il.Create(OpCodes.Ret));
                    Instruction after = ret;
                    foreach (Instruction ins in added)
                    {
                        il.InsertAfter(after, ins);
                        after = ins;
                    }
                }
                method.Body.OptimizeMacros();
                patched++;
            }
        }
        return patched;
    }
}
