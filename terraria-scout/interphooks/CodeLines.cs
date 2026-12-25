// .NET code as plain lines, so that two copies of a method can be compared: one read from the file
// with Cecil, one that MonoMod made at run time. Shared by the hook adapter and tmlpatch.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

public static class CodeLines
{
    public const string Slots = "HookSlots";         // the class tmlpatch adds to tModLoader (slots:)

    public static string Full(TypeReference? t) => t switch
    {
        null => "",
        GenericParameter g => (g.Type == GenericParameterType.Method ? "!!" : "!") + g.Position,
        GenericInstanceType g => Full(g.ElementType) + "<" + string.Join(",", g.GenericArguments.Select(Full)) + ">",
        ByReferenceType r => Full(r.ElementType) + "&",
        PointerType p => Full(p.ElementType) + "*",
        ArrayType a => Full(a.ElementType) + "[" + a.Rank + "]",
        PinnedType p => Full(p.ElementType) + " pinned",
        FunctionPointerType => "function",
        IModifierType m => Full(m.ElementType),
        _ => t.FullName,
    };

    // Two kinds of calls in edited code have a stand-in in HookSlots, because tModLoader can't
    // refer to them: a mod's own static method (the stand-in's name holds the real one's), and the
    // method without a class that MonoMod makes to call a delegate ("pass on" in both).
    public const string Mod = "mod ", PassOn = "pass on ";

    public static string Full(MethodReference m)
    {
        if (m.DeclaringType == null)
            return PassOn + m.Parameters.Count;
        if (m.DeclaringType.FullName is Slots or "Edits" && (m.Name.StartsWith(Mod, StringComparison.Ordinal) || m.Name.StartsWith(PassOn, StringComparison.Ordinal)))
            return m.Name.Split('#')[0][(m.Name.StartsWith(Mod, StringComparison.Ordinal) ? Mod.Length : 0)..];
        string name = m.Name.EndsWith("__fast", StringComparison.Ordinal) ? m.Name[..^6] : m.Name;
        string generic = m is GenericInstanceMethod g ? "<" + string.Join(",", g.GenericArguments.Select(Full)) + ">" : "";
        return $"{Full(m.DeclaringType)}::{name}{generic}({m.Parameters.Count})";
    }

    // The long form of an instruction (ldarg.0 -> ldarg 0); "this" counts as argument 0.
    public static (string Op, object? Operand) Plain(Instruction i, bool separateThis)
    {
        string op = i.OpCode.Name;
        switch (i.OpCode.Code)
        {
            case Code.Ldarg_0: case Code.Ldarg_1: case Code.Ldarg_2: case Code.Ldarg_3: return ("ldarg", i.OpCode.Code - Code.Ldarg_0);
            case Code.Ldloc_0: case Code.Ldloc_1: case Code.Ldloc_2: case Code.Ldloc_3: return ("ldloc", i.OpCode.Code - Code.Ldloc_0);
            case Code.Stloc_0: case Code.Stloc_1: case Code.Stloc_2: case Code.Stloc_3: return ("stloc", i.OpCode.Code - Code.Stloc_0);
            case Code.Ldc_I4_M1: case Code.Ldc_I4_0: case Code.Ldc_I4_1: case Code.Ldc_I4_2: case Code.Ldc_I4_3: case Code.Ldc_I4_4:
            case Code.Ldc_I4_5: case Code.Ldc_I4_6: case Code.Ldc_I4_7: case Code.Ldc_I4_8: return ("ldc.i4", i.OpCode.Code - Code.Ldc_I4_0);
            case Code.Ldc_I4_S: return ("ldc.i4", Convert.ToInt32(i.Operand, CultureInfo.InvariantCulture));
        }
        // Some edits turn an instruction into "nop" and forget what it worked on.
        if (i.OpCode.OperandType == OperandType.InlineNone)
            return (op, null);
        if (op.EndsWith(".s", StringComparison.Ordinal))
            op = op[..^2];
        return (op, i.Operand switch
        {
            ParameterDefinition p => p.Index + (separateThis ? 1 : 0),
            VariableDefinition v => v.Index,
            object o => o,
            null => null,
        });
    }

    // Without the places it jumps to.
    public static string Line(Instruction i, bool separateThis)
    {
        var (op, o) = Plain(i, separateThis);
        return op + " " + o switch
        {
            null => "",
            Instruction => "",
            Instruction[] all => all.Length.ToString(CultureInfo.InvariantCulture),
            string s => s,
            MethodReference m => Full(m),
            FieldReference f => Full(f.DeclaringType) + "::" + f.Name,
            TypeReference t => Full(t),
            CallSite => "function",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => o.ToString(),
        };
    }

    public static Instruction?[] Targets(Instruction i) => i.OpCode.OperandType == OperandType.InlineNone ? Array.Empty<Instruction?>() : i.Operand switch
    {
        Instruction one => new Instruction?[] { one },
        Instruction[] many => many,
        _ => Array.Empty<Instruction?>(),
    };

    public static uint Hash(string text)
    {
        uint h = 2166136261;
        foreach (char c in text)
            h = (h ^ c) * 16777619;
        return h;
    }

    public static uint[] Hashes(MethodBody body) => body.Instructions.Select(i => Hash(Line(i, body.Method.HasThis))).ToArray();

    // For every line of a the line of b that it became, or -1 (Myers' comparison). Null when the two
    // differ too much.
    public static int[]? Align(uint[] a, uint[] b, int most = 3000)
    {
        var map = new int[a.Length];
        Array.Fill(map, -1);
        int start = 0, endA = a.Length, endB = b.Length;
        while (start < endA && start < endB && a[start] == b[start]) { map[start] = start; start++; }
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; map[endA] = endB; }
        int n = endA - start, m = endB - start;
        if (n == 0 || m == 0)
            return map;
        var trace = new List<int[]>();
        int offset = n + m + 1;
        var v = new int[2 * offset + 1];
        for (int d = 0; d <= n + m; d++)
        {
            if (d > most)
                return null;
            trace.Add(v[(offset - d)..(offset + d + 1)]);
            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]) ? v[offset + k + 1] : v[offset + k - 1] + 1;
                while (x < n && x - k < m && a[start + x] == b[start + x - k]) x++;
                v[offset + k] = x;
                if (x < n || x - k < m)
                    continue;
                for (int y = m; d >= 0; d--)            // back from the end to the start
                {
                    int[] w = trace[d];                 // w[i] is diagonal i - d, before step d
                    int At(int diagonal) => diagonal < -d || diagonal > d ? -1 : w[diagonal + d];
                    k = x - y;
                    int before = d == 0 ? 0 : k == -d || (k != d && At(k - 1) < At(k + 1)) ? k + 1 : k - 1;
                    int px = d == 0 ? 0 : At(before), py = d == 0 ? 0 : px - before;
                    while (x > px && y > py) { x--; y--; map[start + x] = start + y; }
                    x = px; y = py;
                }
                return map;
            }
        }
        return map;
    }
}
