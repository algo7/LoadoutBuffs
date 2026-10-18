using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

/// <summary>
/// Checks a mod DLL's game hooks against the game DLLs offline: both are read as files with Mono.Cecil (nothing is
/// loaded or run, no Unity). It follows HarmonyX 2.9 (what BepInExPack 5.4.23 ships; the plugin compiles against 2.7.0,
/// which finds targets and binds parameters the same way but for <c>__args</c>), so a hook that wouldn't install in game
/// is reported here, all at once:
/// <list type="bullet">
/// <item>every <c>[HarmonyPatch]</c> (class and method level merged as AttributePatch.Create does) must find exactly
/// one method declared on that type with that name and, when given, those parameter types (PatchTools.GetOriginalMethod
/// → AccessTools.DeclaredMethod). Forms it doesn't read (MethodType, ArgumentType[], TargetMethod, HarmonyArgument)
/// are reported, never skipped;</item>
/// <item>hook parameters must bind to the target as HarmonyManipulator binds them: by the target's parameter names,
/// <c>__N</c>, <c>__instance</c>, <c>__result</c>, <c>___field</c>, …; hooks must be static, a prefix returns void or
/// bool, a postfix returning a value takes it first. A parameter of the wrong type is reported too: Harmony installs
/// it, but it would mix up types at runtime;</item>
/// <item>a target the game calls directly that Mono can inline there (20 bytes of IL or less, or AggressiveInlining;
/// called with <c>call</c>, or not virtual / final / in a sealed class) is reported: inlined calls skip the patch.
/// Calls in every <c>assembly_*.dll</c> count (Mono inlines across assemblies);</item>
/// <item><c>AccessTools.Field / DeclaredField / Method / DeclaredMethod(typeof(T), "name")</c> must find that member.
/// Names built at runtime and other AccessTools calls are listed in <see cref="Report.Skipped"/>.</item>
/// </list>
/// Not covered: a game method that keeps its shape but changes what it does; which classes the mod passes to PatchAll.
/// </summary>
internal static class HookCheck
{
    internal sealed class Report
    {
        public readonly List<string> Problems = new List<string>();
        /// <summary>The game members found, e.g. <c>Humanoid.BlockAttack</c>, <c>ItemDrop.ItemData.GetDamage(System.Int32, System.Single)</c>, <c>Humanoid.m_leftItem</c>.</summary>
        public readonly List<string> Checked = new List<string>();
        public readonly List<string> Skipped = new List<string>();
    }

    private const int InlineLimit = 20; // Mono inlines methods under 20 bytes of IL; 20 itself counts too, to be safe
    private static readonly string[] PatchKinds = { "Prefix", "Postfix", "Transpiler", "Finalizer", "ReversePatch", "ILManipulator" };
    private static readonly string[] Lookups = { "Field", "DeclaredField", "Method", "DeclaredMethod" };
    private static readonly string[] Dynamic = { "HarmonyLib.HarmonyTargetMethod", "HarmonyLib.HarmonyTargetMethods" };

    /// <summary>Methods called directly (call / callvirt) anywhere in the game's own DLLs and the checked one.</summary>
    private sealed class Calls
    {
        public readonly HashSet<string> Any = new HashSet<string>();
        public readonly HashSet<string> NonVirtual = new HashSet<string>(); // with `call`: base.M(), static and struct calls
    }

    /// <param name="include">Which top-level types to check (all when null).</param>
    public static Report Run(string assemblyPath, string managedDir, Func<TypeDefinition, bool> include = null)
    {
        if (!File.Exists(assemblyPath))
            throw new FileNotFoundException($"{assemblyPath} not found: run `make test` (it builds the plugin first)", assemblyPath);
        var report = new Report();
        var module = Read(assemblyPath, managedDir);
        var calls = new Lazy<Calls>(() => DirectCalls(Directory.GetFiles(managedDir, "assembly_*.dll")
            .Select(dll => Read(dll, managedDir)).Append(module)));
        foreach (var type in module.GetTypes().Where(t => include == null || include(Outermost(t))))
        {
            CheckPatches(type, report, calls);
            foreach (var method in type.Methods.Where(m => m.HasBody))
                CheckNames(method, report);
        }
        return report;
    }

    public static MethodDefinition GameMethod(string managedDir, string type, string name, params string[] parameterTypes) =>
        Method(Path.Combine(managedDir, "assembly_valheim.dll"), type, name, parameterTypes);

    /// <param name="type">Cecil's full name: nested types with a slash, <c>ItemDrop/ItemData</c>.</param>
    public static MethodDefinition Method(string assemblyPath, string type, string name, params string[] parameterTypes)
    {
        var found = Read(assemblyPath, Path.GetDirectoryName(assemblyPath)).GetType(type)?.Methods
            .Where(m => m.Name == name && (parameterTypes.Length == 0 || ParameterTypes(m).SequenceEqual(parameterTypes))).ToList();
        if (found == null || found.Count != 1)
            throw new Exception($"{type}.{name}: {(found == null ? "no such type" : found.Count + " matches")} in {assemblyPath}");
        return found[0];
    }

    private static ModuleDefinition Read(string path, string managedDir)
    {
        var resolver = new DefaultAssemblyResolver();
        foreach (var dir in resolver.GetSearchDirectories()) resolver.RemoveSearchDirectory(dir);
        resolver.AddSearchDirectory(managedDir); // the game's DLLs first: the test folder has copies of some
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        return ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver });
    }

    // ---- [HarmonyPatch] targets

    /// <summary>What one or more <c>[HarmonyPatch]</c> attributes say.</summary>
    private sealed class Target
    {
        public TypeReference Type;
        public string Name;
        public string[] Args; // null: not given
        public string Unsupported; // the attribute form, when the check doesn't read it
    }

    /// <summary>HarmonyMethod.Merge: later attributes override what the earlier ones set.</summary>
    private static Target Merge(params Target[] lowToHigh) => lowToHigh.Where(t => t != null).Aggregate(new Target(), (under, t) => new Target
    {
        Type = t.Type ?? under.Type, Name = t.Name ?? under.Name, Args = t.Args ?? under.Args, Unsupported = t.Unsupported ?? under.Unsupported,
    });

    /// <summary>AttributePatch.Create's Same: one target, the same type, name and parameter types.</summary>
    private static bool Same(Target a, Target b) =>
        a.Type?.FullName == b.Type?.FullName && a.Name == b.Name && (a.Args ?? new string[0]).SequenceEqual(b.Args ?? new string[0]);

    private static bool IsHarmonyPatch(CustomAttribute a) => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch";

    private static Target ReadTarget(CustomAttribute attr)
    {
        var kinds = attr.Constructor.Parameters.Select(p => p.ParameterType.FullName).ToList();
        if (kinds.Distinct().Count() != kinds.Count || kinds.Any(k => k != "System.Type" && k != "System.String" && k != "System.Type[]"))
            return new Target { Unsupported = $"[HarmonyPatch({string.Join(", ", kinds)})]" };
        var target = new Target();
        for (var i = 0; i < kinds.Count; i++)
        {
            var value = attr.ConstructorArguments[i].Value;
            if (kinds[i] == "System.Type") target.Type = (TypeReference)value;
            else if (kinds[i] == "System.String") target.Name = (string)value;
            else target.Args = ((CustomAttributeArgument[])value)?.Select(a => ((TypeReference)a.Value).FullName).ToArray() ?? new string[0];
        }
        return target;
    }

    /// <summary>AttributePatch.GetPatchType: named Prefix, Postfix, … or marked [HarmonyPrefix], [HarmonyPostfix], …; null if neither.</summary>
    private static string PatchKind(MethodDefinition m) =>
        PatchKinds.FirstOrDefault(k => m.Name == k || m.CustomAttributes.Any(a => a.AttributeType.FullName == "HarmonyLib.Harmony" + k));

    private static bool Has(ICustomAttributeProvider p, string attribute) => p.CustomAttributes.Any(a => a.AttributeType.FullName == attribute);

    private static void CheckPatches(TypeDefinition type, Report report, Lazy<Calls> calls)
    {
        // A class without [HarmonyPatch] is still patched by harmony.PatchAll(typeof(X)) (allowUnannotatedType), so a
        // class counts as soon as one of its methods names a target.
        var classAttributes = type.CustomAttributes.Where(IsHarmonyPatch).Select(ReadTarget).ToList();
        // TargetMethod(s) by name counts only in a [HarmonyPatch] class; [HarmonyTargetMethod(s)] anywhere.
        var dynamic = type.Methods.Any(m => Dynamic.Any(d => Has(m, d)) ||
                                            (classAttributes.Count > 0 && (m.Name == "TargetMethod" || m.Name == "TargetMethods")));
        if (classAttributes.Count == 0 && !dynamic && !type.Methods.Any(m => m.CustomAttributes.Any(IsHarmonyPatch))) return;
        var container = Merge(classAttributes.ToArray());
        if (container.Unsupported != null || dynamic || Has(type, "HarmonyLib.HarmonyPatchAll") || Has(type, "HarmonyLib.HarmonyArgument"))
        {
            report.Problems.Add($"{type.Name}: " + (container.Unsupported ?? (dynamic ? "[HarmonyTargetMethod] / TargetMethod(s)" :
                Has(type, "HarmonyLib.HarmonyPatchAll") ? "[HarmonyPatchAll]" : "[HarmonyArgument]")) + " isn't read by the hook check");
            return;
        }

        foreach (var method in type.Methods)
        {
            var attributes = method.CustomAttributes.Where(IsHarmonyPatch).Select(ReadTarget).ToList();
            var who = $"{type.Name}.{method.Name}";
            var kind = PatchKind(method);
            if (kind == null)
            {
                if (attributes.Count > 0)
                    report.Problems.Add($"{who}: has [HarmonyPatch] but Harmony won't run it (no [HarmonyPrefix], [HarmonyPostfix], …, " +
                                        "and not named Prefix, Postfix, …)");
                continue;
            }
            if (!method.IsStatic && kind != "ReversePatch")
            {
                report.Problems.Add($"{who}: hooks must be static");
                continue;
            }
            var unsupported = attributes.FirstOrDefault(a => a.Unsupported != null)?.Unsupported ??
                              (Has(method, "HarmonyLib.HarmonyArgument") ? "[HarmonyArgument]" : null);
            if (unsupported != null)
            {
                report.Problems.Add($"{who}: {unsupported} isn't read by the hook check");
                continue;
            }
            // AttributePatch.Create (collectIncomplete = the class names a type): attributes that complete a target are
            // separate patches when there are several; the rest fill in for each. PatchClassProcessor then merges the class's.
            var classHasType = container.Type != null;
            bool Complete(Target a) => (classHasType || a.Type != null) && a.Name != null;
            var filler = Merge(attributes.Where(a => !Complete(a)).ToArray());
            var complete = attributes.Where(Complete).Where(a => !Same(a, filler)).ToList();
            var targets = complete.Count > 1
                ? complete.Select(c => Merge(container, filler, c))
                : new[] { Merge(new[] { container }.Concat(attributes).ToArray()) };
            foreach (var target in targets)
                CheckTarget(who, method, kind, target, report, calls);
        }
    }

    private static void CheckTarget(string who, MethodDefinition patch, string kind, Target target, Report report, Lazy<Calls> calls)
    {
        if (target.Type == null || target.Name == null)
        {
            report.Problems.Add($"{who}: no target (a type and a method name)");
            return;
        }
        var type = Resolve(target.Type);
        if (type == null)
        {
            report.Problems.Add($"{who}: type {Show(target.Type)} not found in the game");
            return;
        }
        var shown = $"{Show(type)}.{target.Name}" + (target.Args == null ? "" : $"({string.Join(", ", target.Args)})");
        var found = type.Methods.Where(m => m.Name == target.Name && (target.Args == null || ParameterTypes(m).SequenceEqual(target.Args))).ToList();
        if (found.Count == 0)
        {
            report.Problems.Add($"{who}: {shown} not found in the game");
            return;
        }
        if (found.Count > 1)
        {
            report.Problems.Add($"{who}: {shown} is overloaded: give the parameter types");
            return;
        }
        report.Checked.Add(shown);
        var method = found[0];
        if (kind == "Prefix" || kind == "Postfix" || kind == "Finalizer") // the others take their parameters by type
            CheckParameters(who, kind, patch, method, report);
        if (kind != "ReversePatch") // a reverse patch is a copy of the original: inlining at the game's calls doesn't matter
            CheckInlining(who, shown, method, report, calls);
    }

    /// <summary>HarmonyManipulator (WritePrefixes / WritePostfixes / EmitCallParameter): the hook's return type, and how
    /// each of its parameters is filled in from the target.</summary>
    private static void CheckParameters(string who, string kind, MethodDefinition patch, MethodDefinition target, Report report)
    {
        var targetName = $"{Show(target.DeclaringType)}.{target.Name}";
        var returns = patch.ReturnType.FullName;
        var parameters = patch.Parameters.ToList();
        if (kind == "Prefix" && returns != "System.Void" && returns != "System.Boolean")
            report.Problems.Add($"{who}: a prefix returns void or bool, not {returns}");
        if (kind == "Postfix" && returns != "System.Void")
        {
            // A pass-through postfix: its first parameter is the result (exactly its return type), not the target's.
            if (parameters.Count == 0 || parameters[0].ParameterType.FullName != returns)
                report.Problems.Add($"{who}: a postfix returning {returns} must take it as its first parameter");
            else
                parameters.RemoveAt(0);
        }
        foreach (var parameter in parameters)
        {
            var name = parameter.Name;
            var type = ElementType(parameter.ParameterType);
            if (Has(parameter, "HarmonyLib.HarmonyArgument"))
            {
                report.Problems.Add($"{who}: [HarmonyArgument] isn't read by the hook check (on {name})");
                continue;
            }
            if (name == "__originalMethod" || name == "__state") continue;
            if (name == "__runOriginal")
            {
                if (kind == "Finalizer") report.Problems.Add($"{who}: __runOriginal is only set for a prefix or postfix");
                continue;
            }
            if (name == "__exception")
            {
                if (kind != "Finalizer") report.Problems.Add($"{who}: __exception is only set in a finalizer");
                continue;
            }
            if (name == "__args")
            {
                if (parameter.ParameterType.FullName != "System.Object[]") report.Problems.Add($"{who}: __args must be object[]");
                continue;
            }
            if (name == "__instance")
            {
                if (!target.IsStatic && !IsSameOrBase(type, target.DeclaringType))
                    report.Problems.Add($"{who}: __instance is {type.FullName}, {targetName} is on {target.DeclaringType.FullName}");
                continue;
            }
            if (name.StartsWith("___", StringComparison.Ordinal))
            {
                var field = name.Substring(3);
                if (field.All(char.IsDigit))
                    report.Problems.Add($"{who}: {name}: fields by index aren't read by the hook check");
                else if (!HasField(target.DeclaringType, field, declaredOnly: false))
                    report.Problems.Add($"{who}: {name}: no field {field} on {Show(target.DeclaringType)}");
                continue;
            }
            if (name == "__result")
            {
                if (target.ReturnType.FullName == "System.Void")
                    report.Problems.Add($"{who}: __result, but {targetName} returns nothing");
                else if (!IsSameOrBase(type, ElementType(target.ReturnType)))
                    report.Problems.Add($"{who}: __result is {type.FullName}, {targetName} returns {target.ReturnType.FullName}");
                continue;
            }
            int index;
            if (name.StartsWith("__", StringComparison.Ordinal))
            {
                if (!int.TryParse(name.Substring(2), out index))
                {
                    report.Problems.Add($"{who}: {name} isn't a parameter name HarmonyX knows");
                    continue;
                }
                if (index < 0 || index >= target.Parameters.Count)
                {
                    report.Problems.Add($"{who}: {name}: {targetName} has {target.Parameters.Count} parameter(s)");
                    continue;
                }
            }
            else
            {
                index = target.Parameters.Select(p => p.Name).ToList().IndexOf(name);
                if (index < 0)
                {
                    report.Problems.Add($"{who}: parameter {name} isn't one of {targetName}'s " +
                                        $"({string.Join(", ", target.Parameters.Select(p => p.Name))}): renamed in the game?");
                    continue;
                }
            }
            var targetType = ElementType(target.Parameters[index].ParameterType);
            if (!IsSameOrBase(type, targetType))
                report.Problems.Add($"{who}: parameter {name} is {type.FullName}, {targetName}'s is {targetType.FullName}");
        }
    }

    private static void CheckInlining(string who, string shown, MethodDefinition method, Report report, Lazy<Calls> calls)
    {
        if (!method.HasBody || method.NoInlining || (!method.AggressiveInlining && method.Body.CodeSize > InlineLimit)) return;
        // A callvirt reaches a virtual method only through the vtable, unless Mono devirtualizes it (final, sealed class);
        // `call` (base.M()) is direct either way.
        var devirtualized = !method.IsVirtual || method.IsFinal || method.DeclaringType.IsSealed;
        if (!calls.Value.NonVirtual.Contains(method.FullName) && !(devirtualized && calls.Value.Any.Contains(method.FullName))) return;
        report.Problems.Add(method.AggressiveInlining
            ? $"{who}: {shown} is marked AggressiveInlining and called directly in the game: Mono can inline it there, and those calls skip the patch"
            : $"{who}: {shown} is {method.Body.CodeSize} bytes of IL and called directly in the game: Mono can inline it there, and those calls skip the patch");
    }

    /// <summary>Every method called with call / callvirt in these modules (engine messages like Awake and RPC handlers
    /// aren't). Calls through a generic instance (<c>List&lt;T&gt;</c> methods) don't match the definition's name.</summary>
    private static Calls DirectCalls(IEnumerable<ModuleDefinition> modules)
    {
        var calls = new Calls();
        foreach (var i in modules.SelectMany(m => m.GetTypes()).SelectMany(t => t.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions))
        {
            if (!(i.Operand is MethodReference called) || (i.OpCode != OpCodes.Call && i.OpCode != OpCodes.Callvirt)) continue;
            calls.Any.Add(called.FullName);
            if (i.OpCode == OpCodes.Call) calls.NonVirtual.Add(called.FullName);
        }
        return calls;
    }

    // ---- AccessTools lookups with fixed names

    private static void CheckNames(MethodDefinition method, Report report)
    {
        foreach (var call in method.Body.Instructions)
        {
            if ((call.OpCode != OpCodes.Call && call.OpCode != OpCodes.Callvirt) || !(call.Operand is MethodReference called) ||
                called.DeclaringType.FullName != "HarmonyLib.AccessTools")
                continue;
            var who = $"{method.DeclaringType.Name}.{method.Name}";
            if (!Lookups.Contains(called.Name) || called.Parameters.Count < 2 ||
                called.Parameters[0].ParameterType.FullName != "System.Type" || called.Parameters[1].ParameterType.FullName != "System.String")
            {
                report.Skipped.Add($"{who}: AccessTools.{called.Name} isn't read by the hook check");
                continue;
            }
            // ldtoken T; call Type.GetTypeFromHandle; ldstr "name"; ldnull for each optional argument left out; call AccessTools.X
            var arg = call.Previous;
            var optional = called.Parameters.Count - 2;
            while (optional > 0 && arg?.OpCode == OpCodes.Ldnull)
            {
                optional--;
                arg = arg.Previous;
            }
            var getType = arg?.Previous;
            if (optional == 0 && arg?.OpCode == OpCodes.Ldstr && getType?.OpCode == OpCodes.Call &&
                getType.Operand is MethodReference g && g.DeclaringType.FullName == "System.Type" && g.Name == "GetTypeFromHandle" &&
                getType.Previous?.OpCode == OpCodes.Ldtoken && getType.Previous.Operand is TypeReference typeRef)
                CheckName(who, called.Name, typeRef, (string)arg.Operand, report);
            else
                report.Skipped.Add($"{who}: AccessTools.{called.Name} with a name built at runtime (or arguments the check doesn't read)");
        }
    }

    private static void CheckName(string who, string lookup, TypeReference typeRef, string name, Report report)
    {
        var shown = $"AccessTools.{lookup}(typeof({Show(typeRef)}), \"{name}\")";
        var type = Resolve(typeRef);
        if (type == null)
        {
            report.Problems.Add($"{who}: {shown}: type not found in the game");
            return;
        }
        var declaredOnly = lookup.StartsWith("Declared", StringComparison.Ordinal);
        string problem = null;
        bool found;
        if (lookup.EndsWith("Field", StringComparison.Ordinal))
            found = HasField(type, name, declaredOnly);
        else if (declaredOnly)
        {
            // AccessTools.DeclaredMethod: type.GetMethod(name, allDeclared), which throws on overloads.
            var declared = type.Methods.Count(m => m.Name == name);
            found = declared == 1;
            if (declared > 1) problem = $"{who}: {shown} is overloaded: give the parameter types";
        }
        else
        {
            // AccessTools.Method: FindIncludingBaseTypes(t => t.GetMethod(name, all)); on overloads it takes the one
            // without parameters, else throws.
            found = false;
            for (var t = type; t != null; t = Resolve(t.BaseType))
            {
                var visible = Visible(t, name);
                if (visible.Count == 0) continue;
                found = visible.Count == 1 || visible.Any(m => m.Parameters.Count == 0);
                if (!found) problem = $"{who}: {shown} is overloaded: give the parameter types";
                break;
            }
        }
        if (found) report.Checked.Add($"{Show(typeRef)}.{name}");
        else report.Problems.Add(problem ?? $"{who}: {shown} not found in the game");
    }

    /// <summary>What <c>t.GetMethod(name, all)</c> sees: the type's own methods and the non-private instance ones it inherits.</summary>
    private static List<MethodDefinition> Visible(TypeDefinition type, string name)
    {
        var seen = type.Methods.Where(m => m.Name == name).ToList();
        for (var b = Resolve(type.BaseType); b != null; b = Resolve(b.BaseType))
            foreach (var m in b.Methods.Where(m => m.Name == name && !m.IsPrivate && !m.IsStatic))
                if (!seen.Any(s => ParameterTypes(s).SequenceEqual(ParameterTypes(m))))
                    seen.Add(m); // an override or a hiding method counts once
        return seen;
    }

    /// <summary>AccessTools.Field searches the base types too (FindIncludingBaseTypes); DeclaredField doesn't.</summary>
    private static bool HasField(TypeDefinition type, string name, bool declaredOnly)
    {
        for (var t = type; t != null; t = declaredOnly ? null : Resolve(t.BaseType))
            if (t.Fields.Any(f => f.Name == name))
                return true;
        return false;
    }

    // ---- helpers

    private static TypeDefinition Resolve(TypeReference type)
    {
        if (type == null) return null;
        try
        {
            return type.Resolve();
        }
        catch (AssemblyResolutionException)
        {
            return null;
        }
    }

    /// <summary>Whether a value of <paramref name="actual"/> fits a hook parameter of <paramref name="wanted"/> (Harmony's
    /// IsAssignableFrom): the same type, a base type, an interface it implements, or object (Harmony boxes).</summary>
    private static bool IsSameOrBase(TypeReference wanted, TypeReference actual)
    {
        if (wanted.FullName == "System.Object") return true;
        for (var t = actual; t != null;)
        {
            if (Matches(wanted, t)) return true;
            var definition = Resolve(t);
            if (definition == null) return false;
            if (Implements(definition, wanted)) return true;
            t = definition.BaseType;
        }
        return false;
    }

    /// <summary>Generic types are compared without their arguments: <c>List&lt;T&gt;</c>'s <c>IEnumerable&lt;T&gt;</c>
    /// isn't substituted, so <c>IEnumerable&lt;ItemData&gt;</c> matches it (loose, never a false alarm).</summary>
    private static bool Matches(TypeReference wanted, TypeReference t) =>
        t.FullName == wanted.FullName ||
        (wanted is GenericInstanceType w && (t is GenericInstanceType || t.HasGenericParameters) && t.GetElementType().FullName == w.ElementType.FullName);

    private static bool Implements(TypeDefinition type, TypeReference wanted) =>
        type.Interfaces.Any(i => Matches(wanted, i.InterfaceType) || (Resolve(i.InterfaceType) is TypeDefinition d && Implements(d, wanted)));

    private static TypeReference ElementType(TypeReference type) => type is ByReferenceType byRef ? byRef.ElementType : type;

    private static TypeDefinition Outermost(TypeDefinition type)
    {
        while (type.DeclaringType != null) type = type.DeclaringType;
        return type;
    }

    /// <summary>Compared as names, never resolved: a parameter type may live in a DLL the check doesn't need.</summary>
    private static IEnumerable<string> ParameterTypes(MethodDefinition m) => m.Parameters.Select(p => p.ParameterType.FullName);

    private static string Show(TypeReference type) => type.FullName.Replace('/', '.');
}
