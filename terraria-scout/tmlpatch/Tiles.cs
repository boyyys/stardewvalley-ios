// The parts of tmlpatch that make tModLoader's own code faster when it is precompiled by Mono.
// Microsoft's .NET compiles while the game runs, when it knows that a class has started, and builds
// tiny methods into their callers. Code compiled beforehand can't know that, so every one of the
// millions of questions "what is at this place in the world?" went through several calls.
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

static class Tiles
{
    const string Holder = "TilePointers";

    // tiles: the methods of Tile read where the world's blocks, walls and liquids are from plain
    // fields, which are set whenever the world gets its memory (TileData.SetLength), instead of
    // asking the generic class TileData<T>, which first has to check that it has started.
    public static int Direct(AssemblyDefinition asm)
    {
        ModuleDefinition m = asm.MainModule;
        TypeDefinition? tile = m.GetType("Terraria.Tile"), generic = m.GetType("Terraria.TileData`1"), plain = m.GetType("Terraria.TileData");
        FieldDefinition? id = tile?.Fields.FirstOrDefault(f => f.Name == "TileId");
        MethodDefinition? where = generic?.Methods.FirstOrDefault(x => x.Name == "get_ptr"), length = plain?.Methods.FirstOrDefault(x => x.Name == "SetLength");
        if (tile == null || generic == null || id == null || where == null || length == null || m.GetType(Holder) != null)
        {
            Console.Error.WriteLine("not found or done before: the storage of the world's blocks");
            return 1;
        }
        var holder = new TypeDefinition("", Holder, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, m.TypeSystem.Object);
        m.Types.Add(holder);
        var fields = new Dictionary<string, FieldDefinition>();
        int reads = 0;
        foreach (MethodDefinition method in tile.Methods.Where(x => x.HasBody))
            foreach (Instruction i in method.Body.Instructions.ToList())
            {
                if (i.OpCode != OpCodes.Call || i.Operand is not GenericInstanceMethod { Name: "Get" } get || get.DeclaringType.FullName != tile.FullName || get.GenericArguments[0] is GenericParameter)
                    continue;
                TypeReference data = get.GenericArguments[0];
                if (!fields.TryGetValue(data.FullName, out FieldDefinition? field))
                    holder.Fields.Add(field = fields[data.FullName] = new FieldDefinition(data.Name, FieldAttributes.Public | FieldAttributes.Static, new PointerType(data)));
                // ptr[TileId], with the address of the Tile already there
                ILProcessor il = method.Body.GetILProcessor();
                Instruction at = i;
                (i.OpCode, i.Operand) = (OpCodes.Ldfld, id);
                foreach (Instruction next in new[] { il.Create(OpCodes.Conv_U), il.Create(OpCodes.Sizeof, data), il.Create(OpCodes.Mul), il.Create(OpCodes.Ldsfld, field), il.Create(OpCodes.Add) })
                {
                    il.InsertAfter(at, next);
                    at = next;
                }
                reads++;
            }
        // The generic class starts when its field is first used, not by a check before each method.
        generic.Attributes |= TypeAttributes.BeforeFieldInit;
        foreach (Instruction ret in length.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
        {
            ILProcessor il = length.Body.GetILProcessor();
            Instruction? first = null, at = ret;
            foreach (FieldDefinition field in fields.Values)
            {
                var type = new GenericInstanceType(generic) { GenericArguments = { ((PointerType)field.FieldType).ElementType } };
                var ask = new MethodReference(where.Name, where.ReturnType, type);
                // The old "ret" stays the target of jumps, so it becomes the first of the new lines.
                foreach (Instruction next in new[] { il.Create(OpCodes.Call, ask), il.Create(OpCodes.Stsfld, field) })
                    if (first == null) { first = at; (at.OpCode, at.Operand) = (next.OpCode, next.Operand); }
                    else { il.InsertAfter(at, next); at = next; }
            }
            if (first != null)
                il.InsertAfter(at, il.Create(OpCodes.Ret));
        }
        int marked = 0;
        foreach (string name in fields.Keys.Concat(new[] { "Terraria.Tile", "Terraria.Tilemap", "Terraria.TileDataPacking", "Terraria.BitsByte" }))
            if (m.GetType(name) is { } type)
                foreach (MethodDefinition method in type.Methods.Where(x => x.HasBody && !x.IsConstructor && !x.HasGenericParameters && !x.IsVirtual && x.Body.CodeSize is > 0 and < 60))
                    if (Mark(method)) marked++;
        Console.WriteLine($"{asm.Name.Name}: {reads} reads of the world's {fields.Count} lists go straight to them, {marked} small methods built into their callers");
        return fields.Count == 5 ? 0 : 1;
    }

    // unpainted:  the game makes a painted copy of the picture of every kind of block and wall it
    // draws, also of those without paint, and looks for the copy each time it draws one. Without
    // paint the copy is the same as the picture itself, so give that.
    public static int Unpainted(AssemblyDefinition asm)
    {
        ModuleDefinition m = asm.MainModule;
        TypeDefinition? system = m.GetType("Terraria.GameContent.TilePaintSystemV2"), pictures = m.GetType("Terraria.GameContent.TextureAssets");
        int done = 0;
        foreach (var (name, list, what) in new[] { ("TryGetTileAndRequestIfNotReady", "Tile", "tileType"), ("TryGetWallAndRequestIfNotReady", "Wall", "wallType") })
        {
            MethodDefinition? method = system?.Methods.FirstOrDefault(x => x.Name == name && x.HasBody);
            FieldDefinition? field = pictures?.Fields.FirstOrDefault(f => f.Name == list && f.IsStatic && f.FieldType is ArrayType);
            ParameterDefinition? type = method?.Parameters.FirstOrDefault(p => p.Name == what), paint = method?.Parameters.FirstOrDefault(p => p.Name == "paintColor");
            // A tree's or cactus's kind has its own picture. (Tiles have a third number for that.)
            ParameterDefinition? style = method?.Parameters.FirstOrDefault(p => p.Name == "tileStyle");
            if (method == null || field == null || type == null || paint == null || (list == "Tile") != (style != null) || method.Parameters.Any(p => p.ParameterType.MetadataType != MetadataType.Int32))
            {
                Console.Error.WriteLine($"not found or different: {name}({string.Join(", ", method?.Parameters.Select(p => p.ParameterType.Name + " " + p.Name) ?? Array.Empty<string>())}), {field?.FullName}");
                continue;
            }
            var asset = (GenericInstanceType)((ArrayType)field.FieldType).ElementType;
            var value = m.ImportReference(new MethodReference("get_Value", asset.ElementType.GenericParameters.Count > 0 ? asset.ElementType.GenericParameters[0] : asset.Resolve().GenericParameters[0], asset) { HasThis = true });
            ILProcessor il = method.Body.GetILProcessor();
            Instruction old = method.Body.Instructions[0];
            var lines = new List<Instruction> { il.Create(OpCodes.Ldarg, paint) };
            if (style != null)
                lines.AddRange(new[] { il.Create(OpCodes.Ldarg, style), il.Create(OpCodes.Or) });
            lines.AddRange(new[] { il.Create(OpCodes.Brtrue, old), il.Create(OpCodes.Ldsfld, field), il.Create(OpCodes.Ldarg, type), il.Create(OpCodes.Ldelem_Ref), il.Create(OpCodes.Callvirt, value), il.Create(OpCodes.Ret) });
            foreach (Instruction line in lines)
                il.InsertBefore(old, line);
            done++;
        }
        Console.WriteLine($"{asm.Name.Name}: {done} kinds of pictures drawn without a copy when there is no paint");
        return 2 - done;
    }

    // inline:<size>  the small methods of classes with a start method of their own ("static X()").
    // Mono leaves them alone when it compiles beforehand, unless they are marked.
    public static int Small(AssemblyDefinition asm, int size)
    {
        int classes = 0, marked = 0;
        var most = new List<(int, string)>();
        foreach (TypeDefinition type in asm.MainModule.GetAllTypes())
        {
            if (type.IsBeforeFieldInit || type.HasGenericParameters || !type.Methods.Any(x => x.IsConstructor && x.IsStatic))
                continue;
            int before = marked;
            foreach (MethodDefinition method in type.Methods.Where(x => x.HasBody && !x.IsConstructor && !x.HasGenericParameters && !x.IsVirtual && x.Body.CodeSize > 0 && x.Body.CodeSize < size))
                if (Mark(method)) marked++;
            if (marked > before) { classes++; most.Add((marked - before, type.Name)); }
        }
        Console.WriteLine($"{asm.Name.Name}: {marked} small methods of {classes} classes with a start method built into their callers: "
            + string.Join(", ", most.OrderByDescending(x => x.Item1).Take(12).Select(x => $"{x.Item2} {x.Item1}")));
        return 0;
    }

    // Not what stays in the interpreter for mods' hooks (interp:), nor what must be a call.
    static bool Mark(MethodDefinition method)
    {
        if (method.NoInlining || method.IsSynchronized || method.Body.HasExceptionHandlers || method.IsPInvokeImpl || method.AggressiveInlining)
            return false;
        method.AggressiveInlining = true;
        return true;
    }
}
