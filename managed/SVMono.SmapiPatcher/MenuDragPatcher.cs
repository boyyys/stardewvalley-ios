using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace SVMono.SmapiPatcher;

public static class MenuDragPatcher
{
    /// <summary>
    /// Calls MobileTouchController.OnMenuDrawn(this, spriteBatch) whenever GameMenu.draw or
    /// ItemGrabMenu.draw returns. Returns the number of methods patched.
    /// </summary>
    public static int PatchMenuDraw(ModuleDefinition game, TypeDefinition touchCtrlType)
    {
        MethodDefinition? hook = touchCtrlType.Methods.FirstOrDefault(m => m.Name == "OnMenuDrawn" && m.Parameters.Count == 2);
        if (hook == null)
            return 0;

        MethodReference hookRef = game.ImportReference(hook);
        int patched = 0;
        foreach (string name in new[] { "StardewValley.Menus.GameMenu", "StardewValley.Menus.ItemGrabMenu" })
        {
            MethodDefinition? draw = game.GetType(name)?.Methods.FirstOrDefault(m =>
                m.Name == "draw" && m.HasBody && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "SpriteBatch");
            if (draw == null)
                continue;

            draw.Body.SimplifyMacros();
            ILProcessor il = draw.Body.GetILProcessor();
            foreach (Instruction ret in draw.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
            {
                // Turn the return itself into the first new instruction, so jumps to it still reach the call.
                ret.OpCode = OpCodes.Ldarg;
                ret.Operand = draw.Body.ThisParameter;
                Instruction batch = il.Create(OpCodes.Ldarg, draw.Parameters[0]);
                Instruction call = il.Create(OpCodes.Call, hookRef);
                il.InsertAfter(ret, batch);
                il.InsertAfter(batch, call);
                il.InsertAfter(call, il.Create(OpCodes.Ret));
            }
            draw.Body.OptimizeMacros();
            patched++;
        }
        return patched;
    }
}
