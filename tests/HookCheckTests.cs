using System;
using System.Linq;
using System.Reflection;

// The hook check (HookCheck.cs) against the hooks broken on purpose (FakeHooks.cs), then against the real plugin.
// Only HookCheck_PluginHooksMatchTheGame and Anchors_InTheGame (TranspilerAnchorTests.cs) failing means the plugin is
// affected; the fakes hook fake classes, so a game update can't break them.
internal static partial class Tests
{
    private static string Metadata(string key) =>
        typeof(Tests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value
        ?? throw new Exception($"no {key} in the test assembly's metadata (LoadoutBuffs.Tests.csproj)");

    private static string ManagedDir => Metadata("ManagedDir");
    private static string PluginDll => Metadata("PluginDll");

    private static HookCheck.Report FakeReport() =>
        HookCheck.Run(typeof(Tests).Assembly.Location, ManagedDir, t => t.Namespace == "FakeHooks");

    private static void Test_HookCheck_ReportsTheBrokenFakes()
    {
        var expected = new[]
        {
            "Broken.Missing: FakeHooks.FakeGame.NoSuchMethod not found",
            "Broken.Ambiguous: FakeHooks.FakeGame.Damage is overloaded",
            "Broken.WrongArguments: FakeHooks.FakeGame.Damage(System.String) not found",
            "Broken.Tiny: FakeHooks.FakeGame.Tiny is 1 bytes of IL",
            "Broken.FinalTiny: FakeHooks.FakeImpl.Bar is 1 bytes of IL",
            "Broken.Aggressive: FakeHooks.FakeAggressive.Big is marked AggressiveInlining",
            "Broken.BaseCall: FakeHooks.FakeVirtualBase.Qux is 1 bytes of IL",
            "Broken.Unsupported: [HarmonyPatch(System.Type, HarmonyLib.MethodType)] isn't read by the hook check",
            "Broken.Helper: has [HarmonyPatch] but Harmony won't run it",
            "Broken.Two: FakeHooks.FakeGame.NoSuchTarget not found",
            "Broken.Names: AccessTools.Field(typeof(FakeHooks.FakeGame), \"m_noSuchField\") not found",
            "Broken.Names: AccessTools.Method(typeof(FakeHooks.FakeGame), \"NoSuchMethod\") not found",
            "Broken.Names: AccessTools.Method(typeof(FakeHooks.FakeDerived), \"Foo\") is overloaded",
            "Parameters.WrongName: parameter wrongName isn't one of FakeHooks.FakeGame.Use's",
            "Parameters.WrongType: parameter v is System.Int32, FakeHooks.FakeGame.Use's is System.Single",
            "Parameters.ResultOfVoid: __result, but FakeHooks.FakeGame.Use returns nothing",
            "Parameters.ResultWrongType: __result is System.Int32, FakeHooks.FakeGame.Have returns System.Boolean",
            "Parameters.MissingField: ___m_noSuchField: no field m_noSuchField on FakeHooks.FakeGame",
            "Parameters.BadIndex: __1: FakeHooks.FakeGame.Use has 1 parameter(s)",
            "Parameters.UnknownSpecial: __foo isn't a parameter name HarmonyX knows",
            "Parameters.ArgsWrongType: __args must be object[]",
            "Parameters.ExceptionInPostfix: __exception is only set in a finalizer",
            "Parameters.PrefixReturnsInt: a prefix returns void or bool, not System.Int32",
            "Parameters.PassThroughWrong: a postfix returning System.Single must take it as its first parameter",
            "Parameters.Renamed: [HarmonyArgument] isn't read by the hook check",
            "ClassLevel.Prefix: FakeHooks.FakeGame.NoSuchMethodEither not found",
            "ClassLevelTwo.Prefix: FakeHooks.FakeGame.NoSuchA not found",
            "Unannotated.Stray: no target (a type and a method name)",
            "Dynamic: [HarmonyTargetMethod] / TargetMethod(s) isn't read by the hook check",
            "NotStatic.Prefix: hooks must be static",
        };
        var report = FakeReport();
        var all = string.Join("\n  ", report.Problems);
        foreach (var e in expected)
            Eq(1, report.Problems.Count(p => p.StartsWith(e, StringComparison.Ordinal)), $"reported once: {e}\n  got:\n  {all}");
        Eq(expected.Length, report.Problems.Count, $"only the broken ones\n  got:\n  {all}");
    }

    private static void Test_HookCheck_FakesThatAreFine()
    {
        var report = FakeReport();
        foreach (var fine in new[]
                 {
                     "FakeHooks.FakeGame.Block", // Broken.Two's first target, GoodClassLevel / ClassLevelTwo / Unannotated, AccessTools.Method
                     "FakeHooks.FakeGame.Damage(System.Int32, System.Single)", "FakeHooks.FakeGame.Damage", // Broken.Overload, AccessTools.Method
                     "FakeHooks.FakeGame.m_own", "FakeHooks.FakeGame.m_inherited",
                     "FakeHooks.FakeGame.Use", "FakeHooks.FakeGame.Have", "FakeHooks.FakeGame.Power", // Parameters.Fine / FineLoose / PassThrough
                     "FakeHooks.FakeGame.Items", "FakeHooks.FakeGame.Tiny", "FakeHooks.FakeVirtual.Baz", // InterfaceResult, ReverseTiny, Virtual
                 })
            True(report.Checked.Contains(fine), $"checked: {fine} (got {string.Join(", ", report.Checked)})");
        Eq("Broken.Names: AccessTools.Field with a name built at runtime (or arguments the check doesn't read) | " +
           "Broken.Names: AccessTools.Property isn't read by the hook check", string.Join(" | ", report.Skipped), "skipped");
    }

    // The one self-test that uses the game (calls between game DLLs can't be faked): if it fails, the plugin's hooks are
    // fine (HookCheck_PluginHooksMatchTheGame checks them); only this example changed in the game.
    private static void Test_HookCheck_SeesCallsFromOtherGameDlls()
    {
        var report = HookCheck.Run(typeof(Tests).Assembly.Location, ManagedDir, t => t.Namespace == "GameExampleHooks");
        True(report.Problems.Count == 1 && report.Problems[0].StartsWith("GameExample.OtherModule: GuiBar.GetSmoothValue is ", StringComparison.Ordinal),
            "the hook check's own example (not the plugin's hooks): GuiBar.GetSmoothValue should be tiny and called from " +
            "assembly_valheim; if the game changed it, pick another such method. Got: " + string.Join(" | ", report.Problems));
    }

    private static void Test_HookCheck_PluginHooksMatchTheGame()
    {
        var report = HookCheck.Run(PluginDll, ManagedDir);
        Eq(0, report.Problems.Count, "hook problems (game update?):\n  " + string.Join("\n  ", report.Problems));
        // Every lookup read: a new one the check can't read must be taught to it (or the name made fixed).
        Eq(0, report.Skipped.Count, "skipped:\n  " + string.Join("\n  ", report.Skipped));
        // One known target per hook class, plus fixed names: if the check stops recognizing how the plugin names its
        // hooks, it fails here instead of checking nothing.
        foreach (var known in new[]
                 {
                     "Humanoid.UpdateEquipmentStatusEffects", "Humanoid.BlockAttack", "ItemDrop.ItemData.GetBaseBlockPower(System.Int32)",
                     "ItemDrop.ItemData.AddBlockTooltip", "ItemDrop.ItemData.GetDamage(System.Int32, System.Single)", "Player.UseEitr(System.Single)",
                     "Humanoid.StartAttack(Character, System.Boolean)", "Projectile.OnHit", "WearNTear.Damage", "TreeBase.Damage",
                     "InventoryGui.Show", "ObjectDB.Awake", "Humanoid.m_leftItem", "Humanoid.m_perfectBlockEffect", "Projectile.m_originalHitData",
                 })
            True(report.Checked.Contains(known), $"checked: {known} (got {string.Join(", ", report.Checked)})");
        System.Console.WriteLine($"  hook check: {report.Checked.Distinct().Count()} game members checked in {System.IO.Path.GetFullPath(PluginDll)}");
    }

    private static void Test_HookCheck_MissingPluginDllFails()
    {
        var path = PluginDll + ".missing";
        try
        {
            HookCheck.Run(path, ManagedDir);
        }
        catch (Exception e) when (e.Message.Contains(path) && e.Message.Contains("make test"))
        {
            return;
        }
        throw new Exception("a missing plugin DLL must fail the check and name the path");
    }
}
