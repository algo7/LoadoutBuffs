using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

// Hooks broken on purpose, for HookCheckTests and TranspilerAnchorTests. Never patched or run: the hook check reads
// this assembly as a file and must report exactly the broken ones (each says why in a comment). They hook the fake
// classes below, not the game, so a game update can't make these tests fail (the one game example is in
// GameExampleHooks at the end).
namespace FakeHooks
{
    [HarmonyPatch]
    internal static class Broken
    {
        // Broken: no such method.
        [HarmonyPatch(typeof(FakeGame), "NoSuchMethod")]
        [HarmonyPostfix]
        private static void Missing() { }

        // Broken: Damage() and Damage(int, float), and no parameter types given.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Damage))]
        [HarmonyPostfix]
        private static void Ambiguous() { }

        // Broken: no Damage(string).
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Damage), typeof(string))]
        [HarmonyPostfix]
        private static void WrongArguments() { }

        // Broken: 1 byte of IL, not virtual, called directly: Mono inlines it there, and those calls skip the postfix.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Tiny))]
        [HarmonyPostfix]
        private static void Tiny() { }

        // Broken: an interface method is virtual but final: called on the class directly, Mono can inline it too.
        [HarmonyPatch(typeof(FakeImpl), nameof(FakeImpl.Bar))]
        [HarmonyPostfix]
        private static void FinalTiny() { }

        // Broken: AggressiveInlining lifts Mono's size limit.
        [HarmonyPatch(typeof(FakeAggressive), nameof(FakeAggressive.Big))]
        [HarmonyPostfix]
        private static void Aggressive() { }

        // Fine: small, but really virtual: not inlined.
        [HarmonyPatch(typeof(FakeVirtual), nameof(FakeVirtual.Baz))]
        [HarmonyPostfix]
        private static void Virtual() { }

        // Broken: virtual, but also called with `call` (base.Qux()): that call can be inlined.
        [HarmonyPatch(typeof(FakeVirtualBase), nameof(FakeVirtualBase.Qux))]
        [HarmonyPostfix]
        private static void BaseCall() { }

        // Fine: a reverse patch copies the original; inlining at the callers doesn't matter.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Tiny))]
        [HarmonyReversePatch]
        private static void ReverseTiny(FakeGame instance) { }

        // Broken: a form the check doesn't read.
        [HarmonyPatch(typeof(FakeGame), MethodType.Constructor)]
        [HarmonyPostfix]
        private static void Unsupported() { }

        // Broken: no [HarmonyPrefix] / [HarmonyPostfix] and not named Prefix / Postfix: Harmony never runs it.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Block))]
        private static void Helper() { }

        // One method, two targets: the first is fine, the second broken.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Block))]
        [HarmonyPatch(typeof(FakeGame), "NoSuchTarget")]
        [HarmonyPrefix]
        private static void Two() { }

        // Fine: overloaded, but the parameter types are given.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Damage), typeof(int), typeof(float))]
        [HarmonyPostfix]
        private static void Overload() { }

        private static void Names(string suffix)
        {
            AccessTools.Field(typeof(FakeGame), "m_noSuchField"); // broken
            AccessTools.Method(typeof(FakeGame), "NoSuchMethod"); // broken
            AccessTools.Method(typeof(FakeDerived), "Foo"); // broken: Foo(int) here, Foo(string) inherited, none without parameters
            AccessTools.Field(typeof(FakeGame), "m_own"); // fine
            AccessTools.Field(typeof(FakeGame), "m_inherited"); // fine: declared on the base type
            AccessTools.Method(typeof(FakeGame), nameof(FakeGame.Block)); // fine
            AccessTools.Method(typeof(FakeGame), nameof(FakeGame.Damage)); // fine: AccessTools takes Damage()
            AccessTools.Field(typeof(FakeGame), "m_" + suffix); // skipped: the name is built at runtime
            AccessTools.Property(typeof(FakeGame), "Anything"); // skipped: a lookup the check doesn't read
        }

        // Direct calls, as the game would make them (Mono inlines at direct calls).
        private static void Calls()
        {
            new FakeGame().Tiny();
            new FakeImpl().Bar();
            FakeAggressive.Big();
            new FakeVirtual().Baz();
        }
    }

    // Harmony binds hook parameters by name (or a special name): a game rename breaks the hook.
    [HarmonyPatch]
    internal static class Parameters
    {
        // Broken: Use(float v) has no "wrongName".
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPrefix]
        private static void WrongName(ref float wrongName) { }

        // Broken: v is a float.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPrefix]
        private static void WrongType(int v) { }

        // Broken: the method returns nothing.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPostfix]
        private static void ResultOfVoid(object __result) { }

        // Broken: Have returns a bool.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Have))]
        [HarmonyPostfix]
        private static void ResultWrongType(int __result) { }

        // Broken: no such field.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPrefix]
        private static void MissingField(object ___m_noSuchField) { }

        // Broken: Use has one parameter (__0).
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPrefix]
        private static void BadIndex(float __1) { }

        // Broken: not a name HarmonyX knows.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPrefix]
        private static void UnknownSpecial(object __foo) { }

        // Broken: __args must be object[].
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPrefix]
        private static void ArgsWrongType(object __args) { }

        // Broken: __exception exists only for finalizers.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPostfix]
        private static void ExceptionInPostfix(System.Exception __exception) { }

        // Broken: a prefix returns void or bool.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPrefix]
        private static int PrefixReturnsInt(float v) => 0;

        // Broken: a postfix that returns a value must take it first (pass-through).
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Power))]
        [HarmonyPostfix]
        private static float PassThroughWrong(int quality) => 0;

        // Broken: renamed parameters aren't read.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPrefix]
        private static void Renamed([HarmonyArgument("v")] float cost) { }

        // Fine: every kind of parameter, right.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyPrefix]
        private static void Fine(FakeGame __instance, ref float v, object ___m_inherited, float __0, object __originalMethod,
            ref bool __runOriginal, object[] __args, out int __state) => __state = 0;

        // Fine: a base type for __instance, object for a bool __result, a parameter by name.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Have))]
        [HarmonyPostfix]
        private static void FineLoose(FakeGameBase __instance, object __result, float amount) { }

        // Fine: a pass-through postfix (its first parameter is the result, not one of the target's).
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Power))]
        [HarmonyPostfix]
        private static float PassThrough(float value, int quality) => value;

        // Fine: an interface the result implements (FakeSeq<string> is an IFakeSeq<string>).
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Items))]
        [HarmonyPostfix]
        private static void InterfaceResult(IFakeSeq<string> __result) { }

        // Fine: __exception in a finalizer.
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Use))]
        [HarmonyFinalizer]
        private static void Finalizer(System.Exception __exception) { }
    }

    // The type on the class, the name on the method.
    [HarmonyPatch(typeof(FakeGame))]
    internal static class ClassLevel
    {
        [HarmonyPatch("NoSuchMethodEither")] // broken
        [HarmonyPrefix]
        private static void Prefix() { }
    }

    [HarmonyPatch(typeof(FakeGame))]
    internal static class GoodClassLevel
    {
        [HarmonyPatch(nameof(FakeGame.Block))] // fine
        private static void Prefix() { }
    }

    // With the type on the class, every attribute naming a method is a target of its own: NoSuchA is broken.
    [HarmonyPatch(typeof(FakeGame))]
    internal static class ClassLevelTwo
    {
        [HarmonyPatch("NoSuchA")]
        [HarmonyPatch(nameof(FakeGame.Block))]
        private static void Prefix() { }
    }

    // No [HarmonyPatch] on the class, but harmony.PatchAll(typeof(X)) (how the plugin patches) still patches it.
    internal static class Unannotated
    {
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Block))] // fine
        [HarmonyPrefix]
        private static void Block() { }

        [HarmonyPostfix] // broken: no target, so Harmony rejects the class
        private static void Stray() { }
    }

    // Broken: the target is picked at runtime.
    [HarmonyPatch]
    internal static class Dynamic
    {
        [HarmonyTargetMethod]
        private static MethodBase Pick() => null;

        [HarmonyPostfix]
        private static void After() { }
    }

    // Broken: Harmony requires static hooks.
    [HarmonyPatch]
    internal class NotStatic
    {
        [HarmonyPatch(typeof(FakeGame), nameof(FakeGame.Block))]
        [HarmonyPrefix]
        private void Prefix() { }
    }

    // ---- What the fakes hook, standing in for game classes. Only the methods Broken.Calls calls are called directly.

    internal class FakeGameBase
    {
        protected int m_inherited;
    }

    internal class FakeGame : FakeGameBase
    {
        private int m_own;

        public void Damage() { }

        public void Damage(int quality, float worldLevel) { }

        public void Tiny() { }

        public void Block() { }

        public void Use(float v) { }

        public bool Have(float amount) => amount > m_own;

        public float Power(int quality) => quality;

        public FakeSeq<string> Items() => null;
    }

    internal interface IFakeSeq<T> { }

    internal class FakeSeq<T> : IFakeSeq<T> { }

    internal interface IFake
    {
        void Bar();
    }

    internal class FakeImpl : IFake
    {
        public void Bar() { }
    }

    internal static class FakeAggressive
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Big()
        {
            System.Console.WriteLine("a");
            System.Console.WriteLine("b");
            System.Console.WriteLine("c");
            System.Console.WriteLine("d");
        }
    }

    internal class FakeVirtual
    {
        public virtual void Baz() { }
    }

    internal class FakeVirtualBase
    {
        public virtual void Qux() { }
    }

    internal class FakeVirtualChild : FakeVirtualBase
    {
        public override void Qux() => base.Qux();
    }

    internal class FakeBase
    {
        public void Foo(string s) { }
    }

    internal class FakeDerived : FakeBase
    {
        public void Foo(int i) { }
    }

    // Methods without the transpilers' anchors (TranspilerAnchorTests).
    internal static class Anchors
    {
        private static object s_kept;

        // The set isn't stored in a local.
        private static void SetNotStored() => new HashSet<StatusEffect>().Add(null);

        // The parry effect's result is kept, not popped.
        private static void ParryResultKept(Humanoid h) => s_kept = h.m_perfectBlockEffect.Create(Vector3.zero, Quaternion.identity);
    }
}

// The one fake that needs the game: a tiny method in one game DLL called from another (Mono inlines across
// assemblies), for HookCheck_SeesCallsFromOtherGameDlls.
namespace GameExampleHooks
{
    [HarmonyPatch]
    internal static class GameExample
    {
        // GuiBar.GetSmoothValue: 7 bytes of IL in assembly_guiutils, called from assembly_valheim.
        [HarmonyPatch(typeof(GuiBar), "GetSmoothValue")]
        [HarmonyPostfix]
        private static void OtherModule() { }
    }
}
