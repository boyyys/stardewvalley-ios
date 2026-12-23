using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace SVMono.SmapiPatcher;

public static class SafeAreaPatcher
{
    /// <summary>
    /// Makes the mine and volcano level number stay clear of the Dynamic Island: wherever MineShaft or
    /// VolcanoDungeon calls the game's GetTitleSafeArea(Viewport), the rectangle it gets back goes through
    /// SafeArea.Adjust(ref x, ref y, ref width, ref height). Only those call sites change; the rest of
    /// the HUD (clock, journal button) keeps the game's own safe area, so where it's drawn and where it
    /// takes taps always match. Returns the number of call sites patched.
    /// </summary>
    public static int PatchEdgeTextCallers(ModuleDefinition game, TypeDefinition safeAreaType)
    {
        MethodDefinition? adjust = safeAreaType.Methods.FirstOrDefault(m => m.Name == "Adjust" && m.Parameters.Count == 4);
        if (adjust == null)
            return 0;
        MethodReference adjustRef = game.ImportReference(adjust);

        int patched = 0;
        foreach (TypeDefinition type in game.GetTypes().Where(t =>
            t.Namespace == "StardewValley.Locations" && (t.Name == "MineShaft" || t.Name == "VolcanoDungeon")))
        {
            foreach (MethodDefinition method in type.Methods.Where(m => m.HasBody))
            {
                List<Instruction> calls = method.Body.Instructions.Where(i =>
                    (i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt) && i.Operand is MethodReference mr &&
                    mr.Name == "GetTitleSafeArea" && mr.Parameters.Count == 1 &&
                    mr.Parameters[0].ParameterType.Name == "Viewport" && mr.ReturnType.Name == "Rectangle").ToList();
                if (calls.Count == 0)
                    continue;

                method.Body.SimplifyMacros();
                TypeReference rect = ((MethodReference)calls[0].Operand).ReturnType;
                FieldReference Field(string name) => new(name, game.TypeSystem.Int32, rect);
                var result = new VariableDefinition(rect);
                method.Body.Variables.Add(result);
                ILProcessor il = method.Body.GetILProcessor();
                foreach (Instruction call in calls)
                {
                    var added = new List<Instruction> { il.Create(OpCodes.Stloc, result) };
                    foreach (string f in new[] { "X", "Y", "Width", "Height" })
                    {
                        added.Add(il.Create(OpCodes.Ldloca, result));
                        added.Add(il.Create(OpCodes.Ldflda, Field(f)));
                    }
                    added.Add(il.Create(OpCodes.Call, adjustRef));
                    added.Add(il.Create(OpCodes.Ldloc, result));
                    Instruction after = call;
                    foreach (Instruction ins in added)
                    {
                        il.InsertAfter(after, ins);
                        after = ins;
                    }
                    patched++;
                }
                method.Body.OptimizeMacros();
            }
        }
        return patched;
    }
}
