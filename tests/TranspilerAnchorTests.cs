using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;
using UnityEngine;

// The spots the two transpilers insert code at, found with the same rules as BundlePatches.UpdateEquipmentStatusEffects
// and BundleParryPatches.BlockAttack: change both together. A game update that moves them fails here, not in game.
internal static partial class Tests
{
    /// <summary>BundlePatches: the first <c>newobj HashSet&lt;StatusEffect&gt;()</c>, stored right away in a local.</summary>
    private static bool SetAnchor(MethodDefinition method)
    {
        var code = method.Body.Instructions;
        for (var i = 0; i < code.Count - 1; i++)
        {
            if (code[i].OpCode != OpCodes.Newobj || !(code[i].Operand is MethodReference ctor) ||
                ctor.DeclaringType.FullName != "System.Collections.Generic.HashSet`1<StatusEffect>" || ctor.Parameters.Count != 0)
                continue;
            var store = code[i + 1].OpCode;
            return store == OpCodes.Stloc_0 || store == OpCodes.Stloc_1 || store == OpCodes.Stloc_2 || store == OpCodes.Stloc_3 ||
                   store == OpCodes.Stloc_S || store == OpCodes.Stloc;
        }
        return false;
    }

    /// <summary>BundleParryPatches: the first <c>ldfld Humanoid.m_perfectBlockEffect</c>, then within 20 instructions
    /// <c>EffectList.Create</c> with its result popped.</summary>
    private static bool ParryAnchor(MethodDefinition method)
    {
        var code = method.Body.Instructions;
        for (var i = 0; i < code.Count; i++)
        {
            if (code[i].OpCode != OpCodes.Ldfld || !(code[i].Operand is FieldReference field) ||
                field.Name != "m_perfectBlockEffect" || field.DeclaringType.FullName != "Humanoid")
                continue;
            for (var j = i + 1; j < code.Count - 1 && j < i + 20; j++)
            {
                if (!(code[j].Operand is MethodReference called) || called.DeclaringType.FullName != "EffectList" || called.Name != "Create")
                    continue;
                return code[j + 1].OpCode == OpCodes.Pop;
            }
            return false;
        }
        return false;
    }

    private static void Test_Anchors_InTheGame()
    {
        True(SetAnchor(HookCheck.GameMethod(ManagedDir, "Humanoid", "UpdateEquipmentStatusEffects")),
            "Humanoid.UpdateEquipmentStatusEffects: no new HashSet<StatusEffect>() stored in a local (game update?): the buff hook won't install");
        True(ParryAnchor(HookCheck.GameMethod(ManagedDir, "Humanoid", "BlockAttack")),
            "Humanoid.BlockAttack: no m_perfectBlockEffect.Create(…) with its result popped (game update?): the parry hook won't install");
    }

    private static void Test_Anchors_MissingOnesAreSeen()
    {
        var tests = typeof(Tests).Assembly.Location;
        True(!SetAnchor(HookCheck.Method(tests, "AnchorFakes.Anchors", "SetNotStored")), "a set that isn't stored");
        True(!ParryAnchor(HookCheck.Method(tests, "AnchorFakes.Anchors", "ParryResultKept")), "a parry effect result that isn't popped");
    }
}

namespace AnchorFakes
{
    // Methods without the transpilers' anchors.
    internal static class Anchors
    {
        private static object s_kept;

        // The set isn't stored in a local.
        private static void SetNotStored() => new HashSet<StatusEffect>().Add(null);

        // The parry effect's result is kept, not popped.
        private static void ParryResultKept(Humanoid h) => s_kept = h.m_perfectBlockEffect.Create(Vector3.zero, Quaternion.identity);
    }
}
