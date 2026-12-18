using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace SVMono.SmapiPatcher;

public static class CursorPatcher
{
    /// <summary>
    /// Passes every read of Options.hardwareCursor through MobileTouchController.HideGameCursor, so the
    /// game leaves out its own mouse cursor in mobile style without changing the player's saved settings.
    /// Returns the number of reads patched.
    /// </summary>
    public static int PatchHardwareCursorReads(ModuleDefinition game, TypeDefinition touchCtrlType)
    {
        MethodDefinition? hook = touchCtrlType.Methods.FirstOrDefault(m => m.Name == "HideGameCursor" && m.Parameters.Count == 1);
        if (hook == null)
            return 0;

        MethodReference hookRef = game.ImportReference(hook);
        int patched = 0;
        foreach (TypeDefinition type in game.GetAllTypes())
        {
            // Options saves the setting and OptionsPage shows its checkbox: both need the real value.
            if (type.Name.StartsWith("Options", StringComparison.Ordinal))
                continue;
            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.HasBody)
                    continue;
                List<Instruction> reads = method.Body.Instructions.Where(IsHardwareCursorRead).ToList();
                if (reads.Count == 0)
                    continue;

                method.Body.SimplifyMacros();
                ILProcessor il = method.Body.GetILProcessor();
                foreach (Instruction read in reads)
                    il.InsertAfter(read, il.Create(OpCodes.Call, hookRef));
                method.Body.OptimizeMacros();
                patched += reads.Count;
            }
        }
        return patched;
    }

    private static bool IsHardwareCursorRead(Instruction ins) =>
        (ins.OpCode == OpCodes.Ldfld && ins.Operand is FieldReference { Name: "hardwareCursor" })
        || ((ins.OpCode == OpCodes.Call || ins.OpCode == OpCodes.Callvirt) && ins.Operand is MethodReference { Name: "get_hardwareCursor" });
}
