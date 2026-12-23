// A stand-in for Terraria: small, no real game code. Everything here is precompiled except the
// methods marked Hookable, which stay in the interpreter the way tModLoader's hooked methods do.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace MiniGame;

public static class Flags
{
    // NoOptimization is what our AOT compiler takes as "leave this to the interpreter"
    // (terraria-scout/patch_mono_terraria.py).
    public const MethodImplOptions Hookable = MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization;
}

public struct Vec2
{
    public float X, Y;
    public Vec2(float x, float y) { X = x; Y = y; }
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator *(Vec2 a, float k) => new(a.X * k, a.Y * k);
    public readonly float Length() => MathF.Sqrt(X * X + Y * Y);
}

public struct Box { public int X, Y, Width, Height; }
public struct Big { public long A; public double B; public int C; public float D; public object? E; }
public struct Hit { public int Damage; public bool Crit; public float Knockback; public Vec2 From; }

public struct TileCell { public ushort Type; public short FrameX; public byte Wall, Liquid; }

public class World
{
    public readonly Player Player = new();
    public readonly List<Entity> Entities = new();
    public int Ticks;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Tick()
    {
        Ticks++;
        Player.Update(Ticks);
        for (int i = 0; i < Entities.Count; i++)
            Entities[i].AI(this);
    }

    // The same loop twice, precompiled and interpreted.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long TileLoop(TileCell[] tiles, int width, int height, int passes)
    {
        long sum = 0;
        for (int p = 0; p < passes; p++)
            for (int x = 1; x < width - 1; x++)
                for (int y = 1; y < height - 1; y++)
                {
                    ref TileCell t = ref tiles[x * height + y];
                    if (t.Type > 0 && tiles[(x - 1) * height + y].Type != t.Type)
                        t.FrameX = (short)((t.FrameX + x + y) & 0xFF);
                    sum += t.Type + t.FrameX;
                }
        return sum;
    }

    [MethodImpl(Flags.Hookable)]
    public static long TileLoopInterpreted(TileCell[] tiles, int width, int height, int passes)
    {
        long sum = 0;
        for (int p = 0; p < passes; p++)
            for (int x = 1; x < width - 1; x++)
                for (int y = 1; y < height - 1; y++)
                {
                    ref TileCell t = ref tiles[x * height + y];
                    if (t.Type > 0 && tiles[(x - 1) * height + y].Type != t.Type)
                        t.FrameX = (short)((t.FrameX + x + y) & 0xFF);
                    sum += t.Type + t.FrameX;
                }
        return sum;
    }
}

public class Player
{
    public int Life = 100;
    public int Updates;
    public Vec2 Position;

    [MethodImpl(Flags.Hookable)]
    public virtual void Update(int tick)
    {
        Updates++;
        Position += new Vec2(1, 0.5f);
        Life = Math.Min(100, Life + 1);
    }

    [MethodImpl(Flags.Hookable)]
    public int Hurt(int damage, bool crit) => Life -= crit ? damage * 2 : damage;

    [MethodImpl(Flags.Hookable)]
    public double Mixed(ref int count, out float half, Vec2 at, long big, double scale, Hit hit, string name, float a, float b, float c, short s, byte t)
    {
        count++;
        half = count / 2f;
        return at.X + at.Y * 10 + big + scale + hit.Damage + hit.Knockback + name.Length + a + b + c + s + t;
    }

    [MethodImpl(Flags.Hookable)]
    public Big MakeBig(Big from, int add) { from.A += add; from.B += add; from.C += add; from.D += add; return from; }

    // Precompiled callers of the methods above.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public int CallHurt(int damage, bool crit) => Hurt(damage, crit);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public double CallMixed(ref int count, out float half) =>
        Mixed(ref count, out half, new Vec2(1, 2), 100, 0.5, new Hit { Damage = 7, Knockback = 1.5f, From = new Vec2(3, 4) }, "four", 1, 2, 3, 4, 5);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Big CallMakeBig(int add) => MakeBig(new Big { A = 1, B = 2, C = 3, D = 4, E = this }, add);
}

public abstract class Entity
{
    public Vec2 Position, Velocity;
    public float[] Ai = new float[4];
    public abstract void AI(World world);
}

public class Chaser : Entity
{
    public override void AI(World world)
    {
        Vec2 to = world.Player.Position + Position * -1f;
        float d = Math.Max(1f, to.Length());
        Velocity = Velocity * 0.95f + to * (0.3f / d);
        Position += Velocity;
        if (++Ai[0] > 60) { Ai[0] = 0; Ai[1] += MathF.Sin(Ai[2] += 0.1f); }
    }
}

public class Orbiter : Entity
{
    public override void AI(World world)
    {
        Ai[0] += 0.05f;
        for (int i = 0; i < 24; i++)
            Ai[1 + i % 3] += MathF.Cos(Ai[0] + i) * 0.1f;
        Position = world.Player.Position + new Vec2(MathF.Cos(Ai[0]), MathF.Sin(Ai[0])) * 200f;
    }
}

public interface IShape { double Area(double scale); }
public class Square : IShape { public double Side; public double Area(double scale) => Side * Side * scale; }

public delegate Vec2 Mover(Vec2 at, float by);

// Precompiled methods with many different kinds of arguments, for the interpreter to call.
public static class Shapes
{
    [MethodImpl(MethodImplOptions.NoInlining)] public static int I(int a) => a + 1;
    [MethodImpl(MethodImplOptions.NoInlining)] public static long L(long a, int b) => a + b;
    [MethodImpl(MethodImplOptions.NoInlining)] public static float F(float a, double b) => (float)(a + b);
    [MethodImpl(MethodImplOptions.NoInlining)] public static double D(double a, float b, int c) => a + b + c;
    [MethodImpl(MethodImplOptions.NoInlining)] public static bool B(bool a, byte b, sbyte c) => a && b > 0 && c < 0;
    [MethodImpl(MethodImplOptions.NoInlining)] public static short S(short a, ushort b, char c) => (short)(a + b + c);
    [MethodImpl(MethodImplOptions.NoInlining)] public static Vec2 V(Vec2 a, float k) => a * k;
    [MethodImpl(MethodImplOptions.NoInlining)] public static Box R(Box a, int by) { a.X += by; a.Height += by; return a; }
    [MethodImpl(MethodImplOptions.NoInlining)] public static Big G(Big a, Vec2 b, Box c) { a.A += c.Width; a.D += b.X; return a; }
    [MethodImpl(MethodImplOptions.NoInlining)] public static Hit H(Hit a) { a.Damage *= 2; a.Crit = !a.Crit; return a; }
    [MethodImpl(MethodImplOptions.NoInlining)] public static void Ref(ref int a, ref Vec2 b, out Big c) { a++; b.X++; c = new Big { A = a, E = "x" }; }
    [MethodImpl(MethodImplOptions.NoInlining)] public static T Pick<T>(bool first, T a, T b) => first ? a : b;
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Count<T>(List<T> list, Func<T, bool> test) { int n = 0; foreach (T t in list) if (test(t)) n++; return n; }
    [MethodImpl(MethodImplOptions.NoInlining)] public static Vec2 Move(Mover how, Vec2 at, float by) => how(at, by);
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Sum(ReadOnlySpan<int> of) { int n = 0; foreach (int i in of) n += i; return n; }
    [MethodImpl(MethodImplOptions.NoInlining)] public static int? Maybe(int? a) => a + 1;
    [MethodImpl(MethodImplOptions.NoInlining)] public static (int, string) Pair((int, string) a) => (a.Item1 + 1, a.Item2 + "!");
    [MethodImpl(MethodImplOptions.NoInlining)] public static double Many(int a, float b, long c, double d, Vec2 e, int f, float g, long h, double i, Vec2 j, int k, float l, byte m, bool n) => a + b + c + d + e.X + e.Y + f + g + h + i + j.X + j.Y + k + l + m + (n ? 1 : 0);
    [MethodImpl(MethodImplOptions.NoInlining)] public static void Throw(string what) => throw new InvalidOperationException(what);
    [MethodImpl(MethodImplOptions.NoInlining)] public static string Catch(Action action) { try { action(); return "nothing"; } catch (InvalidOperationException e) { return e.Message; } finally { Finallies++; } }
    public static int Finallies;
}
