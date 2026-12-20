using Mono.Cecil;
using Mono.Cecil.Cil;
using SVMono.GameFixes;
using SVMono.SmapiPatcher;
using System.Reflection;

namespace SVMono.Tests;

internal static class MobileStyleTests
{
    public static void Run(string fixesPath, Action<bool, string> assert)
    {
        TestUiContext(assert);
        TestFacingTile(assert);
        TestTouchMenuTracker(assert);
        var tap = MobileTouchController.DecideWorldTap;
        assert(tap(true, false, 0, 0, 50, 50) == MobileTouchController.WorldTap.ClickHud, "World tap: the toolbar and clock still work");
        assert(tap(false, false, 10, 10, 10, 11) == MobileTouchController.WorldTap.Ignore, "World tap: a missed button next to the farmer does nothing");
        assert(tap(false, true, 12, 9, 10, 11) == MobileTouchController.WorldTap.Place, "World tap: a held TV goes where you tap, two tiles away");
        assert(tap(false, true, 13, 11, 10, 11) == MobileTouchController.WorldTap.Ignore, "World tap: too far away to place does nothing");
        assert(MobileTouchController.ShouldOpenKeyboard("TextBox", 0, true, false, false), "Keyboard opens for the name boxes when creating a farm");
        assert(MobileTouchController.ShouldOpenKeyboard("TextBox", 3, true, true, false), "Keyboard opens for a naming menu during an event");
        assert(MobileTouchController.ShouldOpenKeyboard("ChatTextBox", 3, false, false, false), "Keyboard opens when the player opens chat");
        assert(!MobileTouchController.ShouldOpenKeyboard("ChatTextBox", 3, false, true, false), "Keyboard stays closed for the hidden chat box in a cutscene");
        assert(!MobileTouchController.ShouldOpenKeyboard("ChatTextBox", 0, true, false, false), "Keyboard stays closed for the hidden chat box while a farm loads");
        assert(!MobileTouchController.ShouldOpenKeyboard("TextBox", 3, false, false, true), "Keyboard stays closed during the opening sequence");
        TestCursorPatch(fixesPath, assert);
    }

    private static void TestTouchMenuTracker(Action<bool, string> assert)
    {
        var tracker = new MobileTouchController.TouchMenuTracker();
        tracker.Tick(0, menuOpen: true);
        tracker.Tick(1, menuOpen: true);  // finger down outside the journal
        tracker.Tick(1, menuOpen: false); // the journal closed; finger still down
        assert(tracker.StartedInMenu, "Tap that closes a menu doesn't count as tap-to-walk");
        tracker.Tick(1, menuOpen: false); // finger lifted
        assert(tracker.StartedInMenu, "Closing tap is still ignored on lift");
        tracker.Tick(2, menuOpen: false); // a new tap on the world
        assert(!tracker.StartedInMenu, "The next tap walks as usual");
        tracker.Tick(2, menuOpen: true);  // tapping a person opened a menu
        assert(!tracker.StartedInMenu, "A tap that opens a menu started in the world");
    }

    private static void TestUiContext(Action<bool, string> assert)
    {
        assert(Context(0, new TitleMenu()) == MobileTouchController.UiNotPlaying, "Mobile style: title screen is not gameplay");
        assert(Context(3, null) == MobileTouchController.UiPlaying, "Mobile style: no menu shows the controls");
        assert(Context(3, new GameMenu()) == MobileTouchController.UiGameMenu, "Mobile style: inventory is the game menu");
        assert(Context(3, new ShopMenu()) == MobileTouchController.UiOtherMenu, "Mobile style: shop is another menu");
        assert(Context(3, new BobberBar()) == MobileTouchController.UiPlaying, "Mobile style: fishing keeps the controls");
        assert(Context(3, new ShopMenu(), minigame: new object()) == MobileTouchController.UiPlaying, "Mobile style: arcade games keep the controls");
        assert(Context(3, null, new Event()) == MobileTouchController.UiCutscene, "Mobile style: cutscene hides the controls");
        assert(Context(3, null, new Event { isFestival = true }) == MobileTouchController.UiPlaying, "Mobile style: festival keeps the controls");
        assert(Context(3, null, new Event { playerControlSequence = true }) == MobileTouchController.UiPlaying, "Mobile style: playable event keeps the controls");
        assert(Context(3, null, new object()) == MobileTouchController.UiPlaying, "Mobile style: unknown event type keeps the controls");
    }

    private static int Context(int mode, object? menu, object? currentEvent = null, object? minigame = null) =>
        MobileTouchController.GetUiContext(mode, menu, currentEvent, minigame);

    private static void TestFacingTile(Action<bool, string> assert)
    {
        // Standing exactly on tile (10, 5).
        assert(MobileTouchController.GetFacingTileCenter(640, 320, 0) == (672f, 288f), "Mobile style: facing up aims at the tile above");
        assert(MobileTouchController.GetFacingTileCenter(640, 320, 1) == (736f, 352f), "Mobile style: facing right aims at the tile to the right");
        assert(MobileTouchController.GetFacingTileCenter(640, 320, 2) == (672f, 416f), "Mobile style: facing down aims at the tile below");
        assert(MobileTouchController.GetFacingTileCenter(640, 320, 3) == (608f, 352f), "Mobile style: facing left aims at the tile to the left");
        assert(MobileTouchController.GetFacingTileCenter(670, 340, 1) == (736f, 352f), "Mobile style: standing slightly off-centre keeps the same tile");
    }

    private static void TestCursorPatch(string fixesPath, Action<bool, string> assert)
    {
        // A stand-in for the game: a field read, a property read and the settings page.
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("CursorTestGame", new Version(1, 0)), "CursorTestGame", ModuleKind.Dll);
        ModuleDefinition mod = asm.MainModule;
        const Mono.Cecil.MethodAttributes pub = Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static | Mono.Cecil.MethodAttributes.HideBySig;
        TypeDefinition NewType(string name)
        {
            var type = new TypeDefinition("StardewValley", name, Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, mod.TypeSystem.Object);
            mod.Types.Add(type);
            return type;
        }

        TypeDefinition options = NewType("Options");
        var field = new FieldDefinition("hardwareCursor", Mono.Cecil.FieldAttributes.Public, mod.TypeSystem.Boolean);
        options.Fields.Add(field);
        var ctor = new MethodDefinition(".ctor", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig | Mono.Cecil.MethodAttributes.SpecialName | Mono.Cecil.MethodAttributes.RTSpecialName, mod.TypeSystem.Void);
        ILProcessor il = ctor.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, new MethodReference(".ctor", mod.TypeSystem.Void, mod.TypeSystem.Object) { HasThis = true });
        il.Emit(OpCodes.Ret);
        options.Methods.Add(ctor);
        var getter = new MethodDefinition("get_hardwareCursor", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig, mod.TypeSystem.Boolean);
        il = getter.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        options.Methods.Add(getter);

        // static bool X(Options o) => !o.hardwareCursor;   // "should the game draw its cursor?"
        MethodDefinition AddReader(TypeDefinition type, string name, OpCode op, MemberReference member)
        {
            var method = new MethodDefinition(name, pub, mod.TypeSystem.Boolean);
            method.Parameters.Add(new ParameterDefinition("o", Mono.Cecil.ParameterAttributes.None, options));
            ILProcessor body = method.Body.GetILProcessor();
            Instruction hidden = body.Create(OpCodes.Ldc_I4_0);
            body.Emit(OpCodes.Ldarg_0);
            if (member is FieldReference f) body.Emit(op, f); else body.Emit(op, (MethodReference)member);
            body.Emit(OpCodes.Brtrue_S, hidden);
            body.Emit(OpCodes.Ldc_I4_1);
            body.Emit(OpCodes.Ret);
            body.Append(hidden);
            body.Emit(OpCodes.Ret);
            type.Methods.Add(method);
            return method;
        }
        TypeDefinition game1 = NewType("Game1");
        AddReader(game1, "DrawsCursorField", OpCodes.Ldfld, field);
        AddReader(game1, "DrawsCursorProperty", OpCodes.Callvirt, getter);
        TypeDefinition optionsPage = NewType("OptionsPage");
        AddReader(optionsPage, "CheckboxIsOff", OpCodes.Ldfld, field);

        using var fixesAsm = AssemblyDefinition.ReadAssembly(fixesPath, new ReaderParameters { InMemory = true });
        int patched = CursorPatcher.PatchHardwareCursorReads(mod, fixesAsm.MainModule.GetType("SVMono.GameFixes.MobileTouchController")!);
        assert(patched == 2, $"CursorPatcher rewrote both game reads and left Options alone (patched {patched})");

        using var stream = new MemoryStream();
        asm.Write(stream);
        Assembly loaded = Assembly.Load(stream.ToArray());
        object opts = Activator.CreateInstance(loaded.GetType("StardewValley.Options")!)!;
        bool Call(string type, string method) => (bool)loaded.GetType(type)!.GetMethod(method)!.Invoke(null, new[] { opts })!;

        FieldInfo hide = typeof(MobileTouchController).GetField("hideGameCursor", BindingFlags.NonPublic | BindingFlags.Static)!;
        try
        {
            hide.SetValue(null, false);
            assert(Call("StardewValley.Game1", "DrawsCursorField") && Call("StardewValley.Game1", "DrawsCursorProperty"), "Cursor is drawn when mobile style is off");
            hide.SetValue(null, true);
            assert(!Call("StardewValley.Game1", "DrawsCursorField") && !Call("StardewValley.Game1", "DrawsCursorProperty"), "Cursor is hidden in mobile style");
            assert(Call("StardewValley.OptionsPage", "CheckboxIsOff"), "The settings page still shows the saved value");
        }
        finally
        {
            hide.SetValue(null, false);
        }
    }

    private sealed class TitleMenu { }
    private sealed class GameMenu { }
    private sealed class ShopMenu { }
    private sealed class BobberBar { }
    private sealed class Event
    {
        public bool isFestival;
        public bool playerControlSequence;
    }
}
