using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

internal static class VerifyPatches
{
    public static int Main(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine("Usage: VerifyPatches <modDll> <interopDir> <coreDir> <dotnetDir>");
            return 2;
        }

        string modDll = args[0];
        string interopDir = args[1];
        string coreDir = args[2];
        string dotnetDir = args[3];
        string workspaceDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(modDll), ".."));
        string cacheDir = Path.Combine(workspaceDir, "tools", "er2_cache");
        bool isSecondary = false;
        for (int i = 4; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--secondary", StringComparison.OrdinalIgnoreCase))
                isSecondary = true;
            else if (!string.IsNullOrWhiteSpace(args[i]))
                cacheDir = Path.GetFullPath(args[i]);
        }
        string interopLabel = new DirectoryInfo(interopDir).Name;
        if (string.Equals(interopLabel, "interop", StringComparison.OrdinalIgnoreCase) && Directory.GetParent(interopDir) != null)
            interopLabel = Directory.GetParent(interopDir).Name + "\\" + interopLabel;

        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string dir in new[] { interopDir, coreDir, dotnetDir })
            {
                string p = Path.Combine(dir, name);
                if (File.Exists(p))
                    return Assembly.LoadFrom(p);
            }
            return null;
        };

        Assembly modAsm = Assembly.LoadFrom(modDll);
        int checkedCount = 0;
        int mismatchCount = 0;
        var coroutineTargets = new SortedSet<string>(StringComparer.Ordinal);
        var verifiedPatches = new List<(string TargetType, string TargetMethod, string PatchClass, string Hooks)>();

        HashSet<Type> registeredInLoad = new HashSet<Type>();
        Type pluginType = modAsm.GetType("EasyRed2HumanAI.Plugin");
        foreach (string regMethodName in new[] { "Load", "FinalizePostChainloaderSetup" })
        {
            MethodInfo regMethod = pluginType?.GetMethod(regMethodName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            byte[] loadIl = regMethod?.GetMethodBody()?.GetILAsByteArray();
            if (loadIl == null)
                continue;
            for (int i = 0; i <= loadIl.Length - 5; i++)
            {
                // CIL opcode 0xD0 = ldtoken <int32 metadataToken> (TypeDef=0x02, TypeRef=0x01, TypeSpec=0x1B)
                // CIL opcode 0x28/0x6F = call/callvirt <int32 methodToken> (MethodDef=0x06, MemberRef=0x0A, MethodSpec=0x2B)
                byte op = loadIl[i];
                if (op == 0xD0)
                {
                    int token = BitConverter.ToInt32(loadIl, i + 1);
                    int table = (token >> 24) & 0xFF;
                    if (table == 0x02 || table == 0x01 || table == 0x1B)
                    {
                        try
                        {
                            Type resolved = modAsm.ManifestModule.ResolveType(token);
                            if (resolved != null)
                                registeredInLoad.Add(resolved);
                        }
                        catch { }
                    }
                }
                else if (op == 0x28 || op == 0x6F)
                {
                    int token = BitConverter.ToInt32(loadIl, i + 1);
                    int table = (token >> 24) & 0xFF;
                    if (table == 0x06 || table == 0x0A || table == 0x2B)
                    {
                        try
                        {
                            MethodBase resolvedM = modAsm.ManifestModule.ResolveMethod(token);
                            if (resolvedM?.DeclaringType != null)
                                registeredInLoad.Add(resolvedM.DeclaringType);
                        }
                        catch { }
                    }
                }
            }
        }

        foreach (Type t in modAsm.GetTypes())
        {
            var attrs = t.GetCustomAttributesData().Where(a => a.AttributeType.Name == "HarmonyPatch").ToList();
            if (attrs.Count == 0)
                continue;

            if (registeredInLoad.Count > 0 && !registeredInLoad.Contains(t))
            {
                Console.Error.WriteLine($"  [HARMONY ERROR] Unregistered patch class (missing SafePatch in Plugin.Load): {t.FullName}");
                mismatchCount++;
            }

            Type targetType = null;
            string methodName = null;
            Type[] argTypes = null;
            int methodType = 0; // HarmonyLib.MethodType: 0=Normal, 1=Getter, 2=Setter

            foreach (CustomAttributeData a in attrs)
            {
                foreach (CustomAttributeTypedArgument arg in a.ConstructorArguments)
                {
                    if (arg.ArgumentType == typeof(Type))
                        targetType = (Type)arg.Value;
                    else if (arg.ArgumentType == typeof(string))
                        methodName = (string)arg.Value;
                    else if (arg.ArgumentType == typeof(Type[]))
                        argTypes = ((IReadOnlyCollection<CustomAttributeTypedArgument>)arg.Value).Select(x => (Type)x.Value).ToArray();
                    else if (arg.ArgumentType.Name == "MethodType")
                        methodType = Convert.ToInt32(arg.Value);
                }
            }

            MethodInfo targetMethod = null;
            string lookupMethodName = null;
            if (targetType == null || methodName == null)
            {
                MethodInfo targetMethodFinder = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                    .FirstOrDefault(m => m.GetCustomAttributesData().Any(a => a.AttributeType.Name == "HarmonyTargetMethod"));
                if (targetMethodFinder == null)
                    continue;

                try
                {
                    targetMethod = targetMethodFinder.Invoke(null, null) as MethodInfo;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"  [HARMONY ERROR] {t.FullName}.TargetMethod() threw: {ex.InnerException?.Message ?? ex.Message}");
                    mismatchCount++;
                    continue;
                }

                if (targetMethod == null)
                {
                    Console.Error.WriteLine($"  [HARMONY ERROR] {t.FullName}.TargetMethod() returned null.");
                    mismatchCount++;
                    continue;
                }

                targetType = targetMethod.DeclaringType;
                methodName = targetMethod.Name;
                lookupMethodName = targetMethod.Name;
            }
            else
            {
                lookupMethodName = methodType == 1 ? "get_" + methodName
                                 : methodType == 2 ? "set_" + methodName
                                 : methodName;

                var methods = targetType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Where(m => m.Name == lookupMethodName)
                    .ToList();
                if (argTypes != null)
                    methods = methods.Where(m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual(argTypes)).ToList();

                if (methods.Count == 0)
                {
                    Console.Error.WriteLine($"  [HARMONY ERROR] Missing target: {t.FullName} -> {targetType.FullName}.{lookupMethodName}");
                    mismatchCount++;
                    continue;
                }

                targetMethod = methods[0];
                if (methodType == 1 || methodType == 2)
                {
                    bool hasCallerCount = targetMethod.GetCustomAttributesData().Any(ca => ca.AttributeType.Name == "CallerCountAttribute");
                    if (!hasCallerCount)
                    {
                        Console.Error.WriteLine($"  [HARMONY ERROR] Non-native IL2CPP field accessor cannot be Harmony-patched: {t.FullName} -> {targetType.FullName}.{lookupMethodName}");
                        mismatchCount++;
                        continue;
                    }
                }
            }
            ParameterInfo[] targetParams = targetMethod.GetParameters();
            checkedCount++;
            int dIdx = (targetType.Name ?? "").IndexOf("_d__", StringComparison.Ordinal);
            if (dIdx >= 0 && dIdx + 4 < targetType.Name.Length && char.IsDigit(targetType.Name[dIdx + 4]))
            {
                string ownerName = targetType.DeclaringType != null ? $"{targetType.DeclaringType.Name}.{targetType.Name}" : targetType.Name;
                coroutineTargets.Add($"{ownerName}.{lookupMethodName}");
            }

            bool hasPrefix = false;
            bool hasPostfix = false;
            bool hasFinalizer = false;
            Type prefixStateType = null;
            Type postfixStateType = null;
            Type finalizerStateType = null;
            foreach (MethodInfo patchMethod in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (patchMethod.Name == "Prefix")
                    hasPrefix = true;
                else if (patchMethod.Name == "Postfix")
                    hasPostfix = true;
                else if (patchMethod.Name == "Finalizer")
                    hasFinalizer = true;
                else
                    continue;

                foreach (ParameterInfo pp in patchMethod.GetParameters())
                {
                    Type pType = pp.ParameterType.IsByRef ? pp.ParameterType.GetElementType() : pp.ParameterType;
                    if (pp.Name == "__instance")
                    {
                        if (targetMethod.IsStatic || !pType.IsAssignableFrom(targetType))
                        {
                            Console.Error.WriteLine($"  [HARMONY ERROR] {t.Name}.{patchMethod.Name} __instance: expected {targetType.Name}, got {pType.Name}");
                            mismatchCount++;
                        }
                    }
                    else if (pp.Name == "__result")
                    {
                        if (!pType.IsAssignableFrom(targetMethod.ReturnType))
                        {
                            Console.Error.WriteLine($"  [HARMONY ERROR] {t.Name}.{patchMethod.Name} __result: expected {targetMethod.ReturnType.Name}, got {pType.Name}");
                            mismatchCount++;
                        }
                    }
                    else if (pp.Name == "__state")
                    {
                        if (patchMethod.Name == "Prefix")
                            prefixStateType = pType;
                        else if (patchMethod.Name == "Postfix")
                            postfixStateType = pType;
                        else if (patchMethod.Name == "Finalizer")
                            finalizerStateType = pType;
                        continue;
                    }
                    else if (pp.Name == "__exception")
                    {
                        if (patchMethod.Name != "Finalizer" || !pType.IsAssignableFrom(typeof(Exception)))
                        {
                            Console.Error.WriteLine($"  [HARMONY ERROR] {t.Name}.{patchMethod.Name} __exception: invalid usage or type {pType.Name}");
                            mismatchCount++;
                        }
                    }
                    else if (pp.Name.StartsWith("__", StringComparison.Ordinal) && int.TryParse(pp.Name.Substring(2), out int idx))
                    {
                        Type targetParamType = idx < targetParams.Length
                            ? (targetParams[idx].ParameterType.IsByRef ? targetParams[idx].ParameterType.GetElementType() : targetParams[idx].ParameterType)
                            : null;
                        if (idx >= targetParams.Length || !pType.IsAssignableFrom(targetParamType))
                        {
                            string actualSig = string.Join(", ", targetParams.Select(x => $"{x.ParameterType.Name} {x.Name}"));
                            string exp = idx < targetParams.Length ? targetParamType.Name : "OUT_OF_RANGE";
                            Console.Error.WriteLine($"  [HARMONY ERROR] {t.Name}.{patchMethod.Name} on {targetType.Name}.{methodName}({actualSig}): {pp.Name} is {pType.Name}, expected {exp}");
                            mismatchCount++;
                        }
                    }
                    else if (!pp.Name.StartsWith("__", StringComparison.Ordinal))
                    {
                        ParameterInfo match = targetParams.FirstOrDefault(x => x.Name == pp.Name);
                        Type matchType = match != null && match.ParameterType.IsByRef ? match.ParameterType.GetElementType() : match?.ParameterType;
                        if (match == null || !pType.IsAssignableFrom(matchType))
                        {
                            string actualSig = string.Join(", ", targetParams.Select(x => $"{x.ParameterType.Name} {x.Name}"));
                            Console.Error.WriteLine($"  [HARMONY ERROR] {t.Name}.{patchMethod.Name} on {targetType.Name}.{methodName}({actualSig}): named param '{pp.Name}' ({pType.Name}) does not match");
                            mismatchCount++;
                        }
                    }
                }
            }

            if ((postfixStateType != null || finalizerStateType != null) && prefixStateType == null)
            {
                string consumer = postfixStateType != null ? "Postfix" : "Finalizer";
                Type cType = postfixStateType ?? finalizerStateType;
                Console.Error.WriteLine($"  [HARMONY ERROR] {t.Name}.{consumer} declares __state ({cType.Name}) without Prefix __state.");
                mismatchCount++;
            }
            else if (prefixStateType != null && postfixStateType != null && prefixStateType != postfixStateType)
            {
                Console.Error.WriteLine($"  [HARMONY ERROR] {t.Name} __state type mismatch: Prefix uses {prefixStateType.Name}, Postfix uses {postfixStateType.Name}.");
                mismatchCount++;
            }
            if (prefixStateType != null && finalizerStateType != null && prefixStateType != finalizerStateType)
            {
                Console.Error.WriteLine($"  [HARMONY ERROR] {t.Name} __state type mismatch: Prefix uses {prefixStateType.Name}, Finalizer uses {finalizerStateType.Name}.");
                mismatchCount++;
            }
            if (postfixStateType != null && finalizerStateType != null && postfixStateType != finalizerStateType)
            {
                Console.Error.WriteLine($"  [HARMONY ERROR] {t.Name} __state type mismatch: Postfix uses {postfixStateType.Name}, Finalizer uses {finalizerStateType.Name}.");
                mismatchCount++;
            }

            var hookParts = new List<string>(3);
            if (hasPrefix) hookParts.Add("Prefix");
            if (hasPostfix) hookParts.Add("Postfix");
            if (hasFinalizer) hookParts.Add("Finalizer");
            string hookKind = hookParts.Count > 0 ? string.Join("+", hookParts) : "Other";
            verifiedPatches.Add((targetType.FullName ?? targetType.Name, lookupMethodName, t.Name, hookKind));
        }

        int detourCheckedCount = 0;
        foreach (Type t in modAsm.GetTypes())
        {
            var dAttrs = t.GetCustomAttributesData().Where(a => a.AttributeType.Name == "NativeDetourTargetAttribute").ToList();
            if (dAttrs.Count == 0)
                continue;

            if (registeredInLoad.Count > 0 && !registeredInLoad.Contains(t))
            {
                Console.Error.WriteLine($"  [DETOUR ERROR] Unregistered NativeDetourTarget class (missing in Plugin.Load): {t.FullName}");
                mismatchCount++;
            }

            foreach (CustomAttributeData a in dAttrs)
            {
                Type targetType = null;
                string methodName = null;
                Type[] argTypes = null;
                foreach (CustomAttributeTypedArgument arg in a.ConstructorArguments)
                {
                    if (arg.ArgumentType == typeof(Type))
                        targetType = (Type)arg.Value;
                    else if (arg.ArgumentType == typeof(string))
                        methodName = (string)arg.Value;
                    else if (arg.ArgumentType == typeof(Type[]))
                        argTypes = ((IReadOnlyCollection<CustomAttributeTypedArgument>)arg.Value).Select(x => (Type)x.Value).ToArray();
                }

                if (targetType == null || methodName == null)
                {
                    MethodInfo targetMethodFinder = t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                        .FirstOrDefault(m => m.GetCustomAttributesData().Any(x => x.AttributeType.Name == "HarmonyTargetMethod"));
                    if (targetMethodFinder == null)
                    {
                        Console.Error.WriteLine($"  [DETOUR ERROR] Dynamic NativeDetourTarget missing [HarmonyTargetMethod]: {t.FullName}");
                        mismatchCount++;
                        continue;
                    }

                    MethodInfo dynTarget;
                    try
                    {
                        dynTarget = targetMethodFinder.Invoke(null, null) as MethodInfo;
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"  [DETOUR ERROR] {t.FullName}.TargetMethod() threw: {ex.InnerException?.Message ?? ex.Message}");
                        mismatchCount++;
                        continue;
                    }

                    if (dynTarget == null)
                    {
                        Console.Error.WriteLine($"  [DETOUR ERROR] {t.FullName}.TargetMethod() returned null.");
                        mismatchCount++;
                        continue;
                    }

                    targetType = dynTarget.DeclaringType;
                    methodName = dynTarget.Name;
                    argTypes = dynTarget.GetParameters().Select(p => p.ParameterType).ToArray();
                }

                var methods = targetType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Where(m => m.Name == methodName)
                    .ToList();
                if (argTypes != null)
                    methods = methods.Where(m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual(argTypes)).ToList();

                if (methods.Count == 0)
                {
                    Console.Error.WriteLine($"  [DETOUR ERROR] Missing target: {t.FullName} -> {targetType.FullName}.{methodName}");
                    mismatchCount++;
                    continue;
                }

                detourCheckedCount++;
                string fullDisasmBase = (targetType.FullName ?? targetType.Name).Replace('+', '.');
                string disasmPath = Path.Combine(cacheDir, "disasm", fullDisasmBase + ".asm");
                string hdrTypePrefix = fullDisasmBase;
                if (!File.Exists(disasmPath))
                {
                    disasmPath = Path.Combine(cacheDir, "disasm", targetType.Name + ".asm");
                    hdrTypePrefix = targetType.Name;
                }
                if (File.Exists(disasmPath))
                {
                    string hdrPrefix = $"=== {hdrTypePrefix}.{methodName} @ ";
                    string altHdrPrefix = hdrTypePrefix != targetType.Name ? $"=== {targetType.Name}.{methodName} @ " : null;
                    string pendingHeaderLine = null;
                    bool matchedOverloadHeader = false;
                    foreach (string dLine in File.ReadLines(disasmPath))
                    {
                        if (pendingHeaderLine != null)
                        {
                            string hdrToCheck = pendingHeaderLine;
                            pendingHeaderLine = null;
                            if (dLine.StartsWith("; Signature:", StringComparison.Ordinal))
                            {
                                if (argTypes != null && !DisasmSignatureMatchesArgTypes(dLine, argTypes))
                                    continue;
                                matchedOverloadHeader = true;
                                CheckHeaderSharedCount(t, targetType, methodName, hdrToCheck, ref mismatchCount);
                                continue;
                            }
                            else
                            {
                                matchedOverloadHeader = true;
                                CheckHeaderSharedCount(t, targetType, methodName, hdrToCheck, ref mismatchCount);
                            }
                        }

                        if (dLine.StartsWith(hdrPrefix, StringComparison.Ordinal) ||
                            (altHdrPrefix != null && dLine.StartsWith(altHdrPrefix, StringComparison.Ordinal)))
                        {
                            if (argTypes != null)
                            {
                                pendingHeaderLine = dLine;
                            }
                            else
                            {
                                matchedOverloadHeader = true;
                                CheckHeaderSharedCount(t, targetType, methodName, dLine, ref mismatchCount);
                            }
                        }
                    }

                    if (pendingHeaderLine != null)
                    {
                        matchedOverloadHeader = true;
                        CheckHeaderSharedCount(t, targetType, methodName, pendingHeaderLine, ref mismatchCount);
                    }
                    if (!matchedOverloadHeader && argTypes != null)
                    {
                        // Fallback if no '; Signature:' matched formatted generic/byref names: still ensure method isn't missing check silently unless verified above
                    }
                }
            }
        }

        if (mismatchCount > 0)
            return 1;

        Console.WriteLine($"  -> [{interopLabel}] Verified {checkedCount} HarmonyPatch signatures against IL2CPP interop (0 mismatches)");
        if (detourCheckedCount > 0)
            Console.WriteLine($"  -> [{interopLabel}] Verified {detourCheckedCount} NativeDetourTarget(s) against IL2CPP interop & disasm (0 mismatches)");
        if (coroutineTargets.Count > 0)
            Console.WriteLine($"  -> [{interopLabel}] Coroutine patch watch-list ({coroutineTargets.Count}): {string.Join(", ", coroutineTargets)}");

        if (VerifyMetadataReferences(modDll, interopDir, coreDir, dotnetDir, interopLabel) > 0)
            return 1;

        if (!isSecondary)
        {
            if (VerifyAnimatorStrings(workspaceDir, cacheDir) > 0)
                return 1;
            if (VerifyStaticCodeSafety(workspaceDir) > 0)
                return 1;
            if (VerifyArchitecturalContracts(modAsm, workspaceDir, modDll) > 0)
                return 1;

            try
            {
                GenerateModIndex(workspaceDir, verifiedPatches);
                GenerateModStateAndConfigIndex(modAsm, workspaceDir, verifiedPatches);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  [WARN] Failed to update mod indexes: {ex.Message}");
            }
        }

        return 0;
    }

    private static void CheckHeaderSharedCount(Type t, Type targetType, string methodName, string dLine, ref int mismatchCount)
    {
        int shIdx = dLine.IndexOf("(shared=", StringComparison.Ordinal);
        if (shIdx < 0)
            return;
        int numStart = shIdx + "(shared=".Length;
        int numEnd = dLine.IndexOf(')', numStart);
        if (numEnd > numStart &&
            int.TryParse(dLine.Substring(numStart, numEnd - numStart), out int sharedCount) &&
            sharedCount > 1)
        {
            Console.Error.WriteLine($"  [DETOUR ERROR] {t.FullName}: native target {targetType.Name}.{methodName} has shared={sharedCount} (> 1; unsafe ICF fold!)");
            mismatchCount++;
        }
    }

    private static bool DisasmSignatureMatchesArgTypes(string sigLine, Type[] argTypes)
    {
        int open = sigLine.IndexOf('(');
        int close = sigLine.LastIndexOf(')');
        if (open < 0 || close < open)
            return false;
        string paramList = sigLine.Substring(open + 1, close - open - 1).Trim();
        var rawParams = new List<string>();
        if (!string.IsNullOrEmpty(paramList))
        {
            int depth = 0;
            int start = 0;
            for (int i = 0; i < paramList.Length; i++)
            {
                char c = paramList[i];
                if (c == '<' || c == '[') depth++;
                else if (c == '>' || c == ']') depth--;
                else if (c == ',' && depth == 0)
                {
                    rawParams.Add(paramList.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }
            rawParams.Add(paramList.Substring(start).Trim());
        }
        if (rawParams.Count != argTypes.Length)
            return false;

        for (int i = 0; i < argTypes.Length; i++)
        {
            string disType = rawParams[i];
            int eqIdx = disType.IndexOf(" = ", StringComparison.Ordinal);
            if (eqIdx >= 0)
                disType = disType.Substring(0, eqIdx).Trim();
            int spIdx = disType.LastIndexOf(' ');
            if (spIdx > 0)
                disType = disType.Substring(0, spIdx).Trim();
            if (disType.StartsWith("out ", StringComparison.Ordinal)) disType = disType.Substring(4).Trim();
            else if (disType.StartsWith("ref ", StringComparison.Ordinal)) disType = disType.Substring(4).Trim();

            string exp = FormatTypeForDisasmMatch(argTypes[i]);
            if (!string.Equals(disType, exp, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static string FormatTypeForDisasmMatch(Type t)
    {
        if (t == null)
            return "";
        if (t.IsByRef)
            t = t.GetElementType();
        if (t.IsGenericType)
        {
            Type def = t.GetGenericTypeDefinition();
            string baseName = (def.FullName ?? def.Name).Replace('+', '.');
            if (baseName.StartsWith("Il2CppSystem.", StringComparison.Ordinal))
                baseName = "System." + baseName.Substring("Il2CppSystem.".Length);
            Type[] ga = t.GetGenericArguments();
            return $"{baseName}<{string.Join(", ", ga.Select(FormatTypeForDisasmMatch))}>";
        }
        string name = (t.FullName ?? t.Name).Replace('+', '.');
        if (name.StartsWith("Il2CppSystem.", StringComparison.Ordinal))
            name = "System." + name.Substring("Il2CppSystem.".Length);
        return name;
    }

    private struct ModOutlineEntry
    {
        public string Kind;
        public string Tag;
        public string Name;
        public int StartLine;
        public int EndLine;
        public int OpenDepth;
    }

    private static string CollapseSpaces(string s)
    {
        if (string.IsNullOrEmpty(s))
            return string.Empty;
        var sb = new System.Text.StringBuilder(s.Length);
        bool prevSpace = true;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }
        int len = sb.Length;
        if (len > 0 && sb[len - 1] == ' ')
            sb.Length = len - 1;
        return sb.ToString();
    }

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static string ExtractWordAfter(string sig, string keyword)
    {
        int idx = sig.IndexOf(" " + keyword + " ", StringComparison.Ordinal);
        if (idx < 0 && sig.StartsWith(keyword + " ", StringComparison.Ordinal))
            idx = -1;
        else if (idx < 0)
            return null;

        int start = idx + keyword.Length + 2;
        while (start < sig.Length && sig[start] == ' ') start++;
        int end = start;
        while (end < sig.Length && IsIdentChar(sig[end])) end++;
        return end > start ? sig.Substring(start, end - start) : null;
    }

    private static string TryExtractMethodName(string sig)
    {
        int paren = sig.IndexOf('(');
        if (paren <= 0)
            return null;

        string beforeParen = sig.Substring(0, paren).TrimEnd();
        if (beforeParen.IndexOf('=') >= 0)
            return null;

        if (!(beforeParen.StartsWith("public ", StringComparison.Ordinal) ||
              beforeParen.StartsWith("private ", StringComparison.Ordinal) ||
              beforeParen.StartsWith("internal ", StringComparison.Ordinal) ||
              beforeParen.StartsWith("protected ", StringComparison.Ordinal) ||
              beforeParen.StartsWith("static ", StringComparison.Ordinal)))
        {
            return null;
        }

        int i = beforeParen.Length - 1;
        if (i >= 0 && beforeParen[i] == '>')
        {
            int gDepth = 1;
            i--;
            while (i >= 0 && gDepth > 0)
            {
                if (beforeParen[i] == '>') gDepth++;
                else if (beforeParen[i] == '<') gDepth--;
                i--;
            }
            while (i >= 0 && beforeParen[i] == ' ') i--;
        }

        int end = i + 1;
        while (i >= 0 && IsIdentChar(beforeParen[i])) i--;
        int start = i + 1;
        return end > start ? beforeParen.Substring(start, end - start) : null;
    }

    private static string TryFormatHarmonyPatchTag(string trimmedLine)
    {
        int start = trimmedLine.IndexOf('(');
        int end = trimmedLine.LastIndexOf(')');
        if (start < 0 || end <= start)
            return null;

        string raw = trimmedLine.Substring(start + 1, end - start - 1)
            .Replace("typeof(", "")
            .Replace("nameof(", "")
            .Replace(")", "")
            .Replace("\"", "")
            .Replace("MethodType.", "");
        return $"[Patch {CollapseSpaces(raw)}]";
    }

    private static List<ModOutlineEntry> ScanCSharpOutline(string[] lines)
    {
        var completed = new List<ModOutlineEntry>(32);
        var active = new Stack<ModOutlineEntry>(16);

        int depth = 0;
        bool inBlockComment = false;
        var hdr = new System.Text.StringBuilder(256);
        int hdrStartLine = 0;
        string pendingPatchTag = null;

        for (int li = 0; li < lines.Length; li++)
        {
            int lineNum = li + 1;
            string line = lines[li];
            string trimmed = line.Trim();

            if (!inBlockComment && trimmed.StartsWith("[HarmonyPatch", StringComparison.Ordinal))
            {
                string tag = TryFormatHarmonyPatchTag(trimmed);
                if (!string.IsNullOrEmpty(tag))
                    pendingPatchTag = tag;
            }

            if (!inBlockComment && trimmed.StartsWith("[", StringComparison.Ordinal) && hdr.Length == 0)
                continue;

            int n = line.Length;
            bool inStr = false;
            bool inChar = false;
            bool escape = false;
            for (int c = 0; c < n; c++)
            {
                char ch = line[c];
                char next = c + 1 < n ? line[c + 1] : '\0';

                if (inBlockComment)
                {
                    if (ch == '*' && next == '/')
                    {
                        inBlockComment = false;
                        c++;
                    }
                    continue;
                }
                if (inStr)
                {
                    if (escape) escape = false;
                    else if (ch == '\\') escape = true;
                    else if (ch == '"') inStr = false;
                    continue;
                }
                if (inChar)
                {
                    if (escape) escape = false;
                    else if (ch == '\\') escape = true;
                    else if (ch == '\'') inChar = false;
                    continue;
                }

                if (ch == '/' && next == '/') break;
                if (ch == '/' && next == '*') { inBlockComment = true; c++; continue; }
                if (ch == '"') { inStr = true; continue; }
                if (ch == '\'') { inChar = true; continue; }

                if (ch == '{')
                {
                    string sig = CollapseSpaces(hdr.ToString());
                    hdr.Clear();
                    int openLine = hdrStartLine > 0 ? hdrStartLine : lineNum;
                    hdrStartLine = 0;

                    ModOutlineEntry entry = default;
                    bool track = false;

                    if ((depth == 1 || depth == 2) && (sig.Contains(" class ") || sig.Contains(" struct ") || sig.Contains(" enum ")))
                    {
                        string tName = ExtractWordAfter(sig, "class") ?? ExtractWordAfter(sig, "struct") ?? ExtractWordAfter(sig, "enum");
                        if (!string.IsNullOrEmpty(tName))
                        {
                            if (!string.IsNullOrEmpty(pendingPatchTag))
                            {
                                entry = new ModOutlineEntry { Kind = "patch", Tag = pendingPatchTag, Name = tName, StartLine = openLine, OpenDepth = depth };
                                track = true;
                            }
                            else if ((depth == 1 && (sig.Contains(" struct ") || sig.Contains(" enum "))) ||
                                     (depth == 2 && (sig.Contains(" struct ") || sig.Contains(" enum ") || sig.Contains(" class "))))
                            {
                                string kw = sig.Contains(" struct ") ? "struct" : sig.Contains(" enum ") ? "enum" : "class";
                                entry = new ModOutlineEntry { Kind = "type", Tag = kw, Name = tName, StartLine = openLine, OpenDepth = depth };
                                track = true;
                            }
                        }
                    }
                    else if (depth >= 2 && depth <= 3 && !sig.Contains("=>"))
                    {
                        string mName = TryExtractMethodName(sig);
                        if (!string.IsNullOrEmpty(mName))
                        {
                            string prefix = active.Count > 0 && (active.Peek().Kind == "patch" || active.Peek().Kind == "type")
                                ? active.Peek().Name + "."
                                : "";
                            entry = new ModOutlineEntry { Kind = "method", Name = prefix + mName, StartLine = openLine, OpenDepth = depth };
                            track = true;
                        }
                    }

                    pendingPatchTag = null;
                    if (track)
                        active.Push(entry);
                    depth++;
                }
                else if (ch == '}')
                {
                    hdr.Clear();
                    hdrStartLine = 0;
                    pendingPatchTag = null;
                    if (depth > 0) depth--;

                    while (active.Count > 0 && active.Peek().OpenDepth >= depth)
                    {
                        var done = active.Pop();
                        done.EndLine = lineNum;
                        int span = done.EndLine - done.StartLine + 1;
                        if (done.Kind == "patch" || done.Kind == "type" || span >= 4)
                            completed.Add(done);
                    }
                }
                else if (ch == ';')
                {
                    hdr.Clear();
                    hdrStartLine = 0;
                    pendingPatchTag = null;
                }
                else
                {
                    if (!char.IsWhiteSpace(ch) && hdrStartLine == 0)
                        hdrStartLine = lineNum;
                    if (hdrStartLine > 0 && hdr.Length < 400)
                        hdr.Append(ch);
                }
            }

            if (hdr.Length > 0 && hdr.Length < 400)
                hdr.Append(' ');
        }

        completed.Sort((a, b) => a.StartLine.CompareTo(b.StartLine));
        return completed;
    }

    private static void GenerateModIndex(
        string workspaceDir,
        List<(string TargetType, string TargetMethod, string PatchClass, string Hooks)> verifiedPatches)
    {
        string srcRoot = Path.Combine(workspaceDir, @"src\EasyRed2AI");
        string cacheDir = Path.Combine(workspaceDir, @"tools\er2_cache");
        if (!Directory.Exists(srcRoot))
            return;

        Directory.CreateDirectory(cacheDir);
        string indexPath = Path.Combine(cacheDir, "mod_index.md");
        string summaryPath = Path.Combine(cacheDir, "mod_summary.md");
        string[] files = Directory.GetFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var loadedFiles = new List<(string RelPath, string[] Lines, List<ModOutlineEntry> Entries, int PatchCount)>(files.Length);
        int totalLines = 0;
        var allLongMethods = new List<(string RelPath, string Name, int StartLine, int EndLine, int Span)>(256);

        foreach (string filePath in files)
        {
            string relPath = Path.GetRelativePath(workspaceDir, filePath).Replace('\\', '/');
            string[] lines = File.ReadAllLines(filePath);
            totalLines += lines.Length;
            var entries = ScanCSharpOutline(lines);
            int patchCount = 0;
            foreach (var e in entries)
            {
                if (e.Kind == "patch")
                    patchCount++;
                else if (e.Kind != "type")
                {
                    int span = e.EndLine - e.StartLine + 1;
                    allLongMethods.Add((relPath, e.Name, e.StartLine, e.EndLine, span));
                }
            }
            loadedFiles.Add((relPath, lines, entries, patchCount));
        }

        var sb = new System.Text.StringBuilder(32768);
        sb.AppendLine("# EasyRed2AI — Mod File, HarmonyPatch & Method Index");
        sb.AppendLine();
        sb.AppendLine($"- **Indexed Files**: `{files.Length}` (auto-updated on `build.ps1`)");
        sb.AppendLine("- Check exact `LStart-LEnd` ranges here before calling `read_file`.");
        sb.AppendLine();

        sb.AppendLine("## File Map");
        foreach (var lf in loadedFiles)
            sb.AppendLine($"- `{lf.RelPath}` ({lf.Lines.Length} lines)");
        sb.AppendLine();

        foreach (var lf in loadedFiles)
        {
            sb.AppendLine($"## `{lf.RelPath}` ({lf.Lines.Length} lines)");
            foreach (var e in lf.Entries)
            {
                if (e.Kind == "patch")
                    sb.AppendLine($"- `{e.Tag}` `{e.Name}` (L{e.StartLine}-{e.EndLine})");
                else if (e.Kind == "type")
                    sb.AppendLine($"- `[{e.Tag}]` `{e.Name}` (L{e.StartLine}-{e.EndLine})");
                else
                    sb.AppendLine($"- `{e.Name}` (L{e.StartLine}-{e.EndLine})");
            }
            sb.AppendLine();
        }

        File.WriteAllText(indexPath, sb.ToString(), System.Text.Encoding.UTF8);

        int uniqueTargets = verifiedPatches.Select(x => x.TargetType).Distinct(StringComparer.Ordinal).Count();
        var sum = new System.Text.StringBuilder(8192);
        sum.AppendLine("# EasyRed2AI — Compact Codebase Summary");
        sum.AppendLine();
        sum.AppendLine($"- **Files**: `{files.Length}` | **Total Lines**: `{totalLines:N0}` | **Verified Patches**: `{verifiedPatches.Count}` | **Vanilla Target Types**: `{uniqueTargets}`");
        sum.AppendLine("- Prefer `InspectInterop.dll --mod <query> [--body]` and `--review-map` over reading full index files.");
        sum.AppendLine();

        sum.AppendLine("## File Map (Sorted by Size)");
        sum.AppendLine("| File | Lines | Patches |");
        sum.AppendLine("|---|---:|---:|");
        foreach (var lf in loadedFiles.OrderByDescending(x => x.Lines.Length))
            sum.AppendLine($"| `{lf.RelPath}` | {lf.Lines.Length} | {lf.PatchCount} |");
        sum.AppendLine();

        sum.AppendLine("## Multi-Patch Hotspots");
        var sharedMethods = verifiedPatches
            .GroupBy(x => (x.TargetType, x.TargetMethod))
            .Where(g => g.Count() >= 2)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key.TargetType, StringComparer.Ordinal)
            .ToList();
        foreach (var g in sharedMethods)
        {
            string classes = string.Join(", ", g.Select(x => $"{x.PatchClass}[{x.Hooks}]"));
            sum.AppendLine($"- **Shared Method** `{g.Key.TargetType}.{g.Key.TargetMethod}` ({g.Count()}x): {classes}");
        }

        var busyTypes = verifiedPatches
            .GroupBy(x => x.TargetType, StringComparer.Ordinal)
            .Where(g => g.Count() >= 4)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        foreach (var g in busyTypes)
        {
            string methods = string.Join(", ", g.Select(x => x.TargetMethod).Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.Ordinal));
            sum.AppendLine($"- **Hot Class** `{g.Key}` ({g.Count()} patches): {methods}");
        }
        sum.AppendLine();

        sum.AppendLine("## Top 15 Largest Methods");
        foreach (var m in allLongMethods.OrderByDescending(x => x.Span).Take(15))
            sum.AppendLine($"- `{m.RelPath}:L{m.StartLine}-{m.EndLine}` ({m.Span} lines) `{m.Name}`");

        File.WriteAllText(summaryPath, sum.ToString(), System.Text.Encoding.UTF8);
    }

    private static string FormatShortTypeName(Type t)
    {
        if (t == null) return "object";
        if (t.IsArray) return FormatShortTypeName(t.GetElementType()) + "[]";
        if (t == typeof(float)) return "float";
        if (t == typeof(int)) return "int";
        if (t == typeof(uint)) return "uint";
        if (t == typeof(long)) return "long";
        if (t == typeof(ulong)) return "ulong";
        if (t == typeof(bool)) return "bool";
        if (t == typeof(string)) return "string";
        if (t == typeof(double)) return "double";
        if (t == typeof(byte)) return "byte";
        if (t == typeof(short)) return "short";
        if (t == typeof(void)) return "void";
        if (t == typeof(object)) return "object";
        if (t.IsGenericType)
        {
            string baseName = t.Name;
            int tick = baseName.IndexOf('`');
            if (tick >= 0) baseName = baseName.Substring(0, tick);
            string args = string.Join(", ", t.GetGenericArguments().Select(FormatShortTypeName));
            return $"{baseName}<{args}>";
        }
        return t.Name;
    }

    private static bool IsIndexedRuntimeStateType(Type t)
    {
        string ns = t.Namespace ?? "";
        string fullName = t.FullName ?? "";
        if (!ns.StartsWith("EasyRed2", StringComparison.Ordinal) && !fullName.StartsWith("EasyRed2", StringComparison.Ordinal))
            return false;
        if (t.Name.Contains("<") || t.IsEnum)
            return false;

        string name = t.Name;
        return name.EndsWith("Handles", StringComparison.Ordinal) ||
               name.EndsWith("State", StringComparison.Ordinal) ||
               name.EndsWith("Blackboard", StringComparison.Ordinal) ||
               name.EndsWith("Traits", StringComparison.Ordinal) ||
               name.EndsWith("Snapshot", StringComparison.Ordinal) ||
               name.EndsWith("Profile", StringComparison.Ordinal) ||
               name.EndsWith("Info", StringComparison.Ordinal) ||
               name == "ThreatContact" ||
               name == "GoapPlan" ||
               name == "BotMoveOverrideState" ||
               name == "FactionCommandProfile" ||
               name == "VeteranPersonality";
    }

    private static void GenerateModStateAndConfigIndex(
        Assembly modAsm,
        string workspaceDir,
        List<(string TargetType, string TargetMethod, string PatchClass, string Hooks)> verifiedPatches)
    {
        string cacheDir = Path.Combine(workspaceDir, @"tools\er2_cache");
        Directory.CreateDirectory(cacheDir);
        string outPath = Path.Combine(cacheDir, "mod_state_and_config.md");

        var sb = new System.Text.StringBuilder(32768);
        sb.AppendLine("# EasyRed2AI — Reverse HarmonyPatch Map, State Structs & VisionConfig");
        sb.AppendLine();
        sb.AppendLine("- Auto-generated from `EasyRed2HumanAI.dll` reflection on every `build.ps1`.");
        sb.AppendLine();

        sb.AppendLine("## 1. Reverse HarmonyPatch Map (By Vanilla Target Type)");
        sb.AppendLine();
        foreach (var grp in verifiedPatches
            .GroupBy(x => x.TargetType, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            sb.AppendLine($"### `{grp.Key}`");
            foreach (var item in grp.OrderBy(x => x.TargetMethod, StringComparer.Ordinal).ThenBy(x => x.PatchClass, StringComparer.Ordinal))
                sb.AppendLine($"- `{item.TargetMethod}` -> `{item.PatchClass}` [`{item.Hooks}`]");
            sb.AppendLine();
        }

        sb.AppendLine("## 2. Core Runtime State Structs & Handle Classes");
        sb.AppendLine();
        foreach (Type t in modAsm.GetTypes().Where(IsIndexedRuntimeStateType).OrderBy(x => x.FullName, StringComparer.Ordinal))
        {
            FieldInfo[] fields;
            try
            {
                fields = t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Where(f => !f.Name.Contains("<"))
                    .OrderBy(f => f.MetadataToken)
                    .ToArray();
            }
            catch
            {
                continue;
            }
            if (fields.Length == 0)
                continue;

            string display = (t.FullName ?? t.Name);
            if (display.StartsWith("EasyRed2HumanAI.", StringComparison.Ordinal))
                display = display.Substring("EasyRed2HumanAI.".Length);
            display = display.Replace('+', '.');
            string kind = t.IsValueType ? "struct" : "class";
            sb.AppendLine($"### `{display}` ({kind})");
            foreach (FieldInfo f in fields)
                sb.AppendLine($"- `{FormatShortTypeName(f.FieldType)}` `{f.Name}`");
            sb.AppendLine();
        }

        Type vcType = modAsm.GetType("EasyRed2HumanAI.VisionConfig");
        if (vcType != null)
        {
            sb.AppendLine("## 3. VisionConfig Entries");
            sb.AppendLine();
            try
            {
                foreach (FieldInfo f in vcType.GetFields(BindingFlags.Public | BindingFlags.Static).OrderBy(x => x.MetadataToken))
                {
                    if (!f.FieldType.Name.StartsWith("ConfigEntry", StringComparison.Ordinal))
                        continue;
                    Type[] genArgs = f.FieldType.IsGenericType ? f.FieldType.GetGenericArguments() : Array.Empty<Type>();
                    string innerType = genArgs.Length > 0 ? FormatShortTypeName(genArgs[0]) : FormatShortTypeName(f.FieldType);
                    sb.AppendLine($"- `{f.Name}` (`{innerType}`)");
                }
            }
            catch { }
            sb.AppendLine();
        }

        File.WriteAllText(outPath, sb.ToString(), System.Text.Encoding.UTF8);
    }

    private static readonly string[] AnimatorCallMarkers =
    {
        ".SetBool(\"",
        ".GetBool(\"",
        ".SetTrigger(\"",
        ".ResetTrigger(\"",
        ".SetFloat(\"",
        ".SetInteger(\"",
        ".ForceAnimatorState(\""
    };

    private static string StripCSharpCommentsPreservingStrings(string line, ref bool inBlockComment)
    {
        var sb = new System.Text.StringBuilder(line.Length);
        bool inStr = false;
        bool inChar = false;
        bool escape = false;
        int n = line.Length;

        for (int i = 0; i < n; i++)
        {
            char c = line[i];
            char next = i + 1 < n ? line[i + 1] : '\0';

            if (inBlockComment)
            {
                if (c == '*' && next == '/')
                {
                    inBlockComment = false;
                    i++;
                }
                continue;
            }

            if (inStr)
            {
                sb.Append(c);
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inStr = false;
                continue;
            }

            if (inChar)
            {
                sb.Append(c);
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '\'') inChar = false;
                continue;
            }

            if (c == '/' && next == '/')
                break;

            if (c == '/' && next == '*')
            {
                inBlockComment = true;
                i++;
                continue;
            }

            if (c == '"') inStr = true;
            else if (c == '\'') inChar = true;
            sb.Append(c);
        }

        return sb.ToString();
    }

    private static int VerifyAnimatorStrings(string workspaceDir, string cacheDir)
    {
        string disasmDir = Path.Combine(cacheDir, "disasm");
        string soldierAsm = Path.Combine(disasmDir, "Soldier.asm");
        if (!File.Exists(soldierAsm))
        {
            Console.WriteLine("  [WARN] Native Soldier.asm cache not found; skipping Animator string audit.");
            return 0;
        }

        var nativeStrings = new HashSet<string>(StringComparer.Ordinal);
        foreach (string asmFile in new[] { soldierAsm, Path.Combine(disasmDir, "AnimatorHashes.asm") })
        {
            if (!File.Exists(asmFile))
                continue;

            foreach (string line in File.ReadLines(asmFile))
            {
                int pos = 0;
                while (true)
                {
                    int idx = line.IndexOf("; str=\"", pos, StringComparison.Ordinal);
                    if (idx < 0)
                        break;
                    int valStart = idx + 7;
                    int valEnd = line.IndexOf('"', valStart);
                    if (valEnd > valStart)
                    {
                        nativeStrings.Add(line.Substring(valStart, valEnd - valStart));
                        pos = valEnd + 1;
                    }
                    else
                    {
                        break;
                    }
                }
            }
        }

        string srcRoot = Path.Combine(workspaceDir, @"src\EasyRed2AI");
        if (!Directory.Exists(srcRoot))
            return 0;

        string[] files = Directory.GetFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        int checkedStrings = 0;
        int errors = 0;
        foreach (string filePath in files)
        {
            string relPath = Path.GetRelativePath(workspaceDir, filePath).Replace('\\', '/');
            string[] lines = File.ReadAllLines(filePath);
            bool inBlockComment = false;

            for (int li = 0; li < lines.Length; li++)
            {
                string code = StripCSharpCommentsPreservingStrings(lines[li], ref inBlockComment);
                if (string.IsNullOrWhiteSpace(code))
                    continue;

                foreach (string marker in AnimatorCallMarkers)
                {
                    int searchFrom = 0;
                    while (true)
                    {
                        int hit = code.IndexOf(marker, searchFrom, StringComparison.Ordinal);
                        if (hit < 0)
                            break;

                        int valStart = hit + marker.Length;
                        int valEnd = code.IndexOf('"', valStart);
                        if (valEnd <= valStart)
                            break;

                        string paramName = code.Substring(valStart, valEnd - valStart);
                        checkedStrings++;
                        if (!nativeStrings.Contains(paramName))
                        {
                            Console.Error.WriteLine($"  [ANIMATOR ERROR] {relPath}:{li + 1} uses Animator string \"{paramName}\" which does not exist in native Soldier.asm!");
                            errors++;
                        }
                        searchFrom = valEnd + 1;
                    }
                }
            }
        }

        if (errors > 0)
            return errors;

        Console.WriteLine($"  -> Verified {checkedStrings} Animator parameter/state string literals against native Soldier.asm (0 mismatches)");
        return 0;
    }

    private static bool ContainsWholeWordBefore(string s, int limit, string word)
    {
        int start = 0;
        while (start < limit)
        {
            int idx = s.IndexOf(word, start, limit - start, StringComparison.Ordinal);
            if (idx < 0)
                return false;
            bool leftOk = idx == 0 || !IsIdentChar(s[idx - 1]);
            int after = idx + word.Length;
            bool rightOk = after >= s.Length || !IsIdentChar(s[after]);
            if (leftOk && rightOk)
                return true;
            start = idx + 1;
        }
        return false;
    }

    private static bool ContainsIdentPrefix(string haystack, string needle)
    {
        int start = 0;
        while (start < haystack.Length)
        {
            int idx = haystack.IndexOf(needle, start, StringComparison.Ordinal);
            if (idx < 0)
                return false;
            if (idx == 0 || !IsIdentChar(haystack[idx - 1]))
                return true;
            start = idx + 1;
        }
        return false;
    }

    private static bool ContainsPruneCall(string haystack, string fnPrefix, string dictName)
    {
        int start = 0;
        while (start < haystack.Length)
        {
            int idx = haystack.IndexOf(fnPrefix, start, StringComparison.Ordinal);
            if (idx < 0)
                return false;
            int p = idx + fnPrefix.Length;
            while (p < haystack.Length && char.IsWhiteSpace(haystack[p]))
                p++;
            if (p + dictName.Length <= haystack.Length &&
                string.CompareOrdinal(haystack, p, dictName, 0, dictName.Length) == 0 &&
                (p + dictName.Length >= haystack.Length || !IsIdentChar(haystack[p + dictName.Length])))
            {
                return true;
            }
            start = idx + 1;
        }
        return false;
    }

    private static bool ContainsAliasClearCall(string haystack, string fieldName)
    {
        string needle = "= " + fieldName + ";";
        int start = 0;
        while (start < haystack.Length)
        {
            int idx = haystack.IndexOf(needle, start, StringComparison.Ordinal);
            if (idx < 0)
                return false;
            int end = idx - 1;
            while (end >= 0 && char.IsWhiteSpace(haystack[end]))
                end--;
            int idStart = end;
            while (idStart >= 0 && IsIdentChar(haystack[idStart]))
                idStart--;
            idStart++;
            if (end >= idStart)
            {
                string alias = haystack.Substring(idStart, end - idStart + 1);
                if (ContainsIdentPrefix(haystack, alias + ".Clear(") || ContainsIdentPrefix(haystack, alias + ".Remove("))
                    return true;
            }
            start = idx + 1;
        }
        return false;
    }

    private static int VerifyStaticCodeSafety(string workspaceDir)
    {
        string srcRoot = Path.Combine(workspaceDir, @"src\EasyRed2AI");
        if (!Directory.Exists(srcRoot))
            return 0;

        string[] files = Directory.GetFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        int errors = 0;
        int checkedBotRpcCalls = 0;
        var intPtrDicts = new List<(string RelPath, int LineNo, string Name, bool IsSet)>();
        var strippedSources = new List<string>(files.Length);

        string[] forbiddenIl2CppMarkers =
        {
            "TryCast<TerrainCollider>(",
            "GetComponent<TerrainCollider>(",
            "GetComponent<ImpactSpecifier>(",
            "GetComponent<Spottable>(",
            ".ForceControllerEnabled("
        };

        string[] botRpcCallMarkers =
        {
            ".Vault(",
            ".Throw(",
            ".Melee(",
            ".ToggleInventoryKnife(",
            ".InstallAttachment("
        };

        string[] ownerGuardMarkers =
        {
            "IsLocallyOwnedBot",
            "IsLocallyOwnedVehicle",
            "IsMasterClient",
            "OwnSyncher",
            "IsMine("
        };
        var botRpcFilesPending = new List<(string RelPath, string FamilyKey)>();
        var familiesWithOwnerGuard = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string filePath in files)
        {
            string relPath = Path.GetRelativePath(workspaceDir, filePath).Replace('\\', '/');
            string rawText = File.ReadAllText(filePath);
            string[] lines = File.ReadAllLines(filePath);
            string[] strippedLines = new string[lines.Length];
            bool inBlockComment = false;
            var fileStripped = new System.Text.StringBuilder(rawText.Length);
            bool hasDllImport = false;
            bool checkBotRpc = relPath.StartsWith("src/EasyRed2AI/Modules/", StringComparison.OrdinalIgnoreCase) &&
                               !relPath.EndsWith("/PlayerVisualsAndReloadQoL.cs", StringComparison.OrdinalIgnoreCase);

            for (int li = 0; li < lines.Length; li++)
            {
                string code = StripCSharpCommentsPreservingStrings(lines[li], ref inBlockComment);
                strippedLines[li] = code;
                fileStripped.AppendLine(code);
                if (string.IsNullOrWhiteSpace(code))
                    continue;

                foreach (string bad in forbiddenIl2CppMarkers)
                {
                    if (code.Contains(bad, StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine($"  [STATIC LINT ERROR] {relPath}:{li + 1} uses unsafe IL2CPP pattern '{bad}'");
                        errors++;
                    }
                }

                if (checkBotRpc && !lines[li].Contains("coop-rpc-exempt", StringComparison.Ordinal))
                {
                    foreach (string marker in botRpcCallMarkers)
                    {
                        if (!code.Contains(marker, StringComparison.Ordinal))
                            continue;

                        checkedBotRpcCalls++;
                        bool hasBudgetGuard = false;
                        int lookStart = Math.Max(0, li - 55);
                        for (int b = li; b >= lookStart; b--)
                        {
                            string prev = strippedLines[b];
                            if (string.IsNullOrEmpty(prev))
                                continue;
                            if (prev.Contains("TryConsumeBotRpcBudget(", StringComparison.Ordinal) ||
                                prev.Contains("bypassRpcBudget", StringComparison.Ordinal))
                            {
                                hasBudgetGuard = true;
                                break;
                            }
                        }

                        if (!hasBudgetGuard)
                        {
                            Console.Error.WriteLine($"  [COOP RPC ERROR] {relPath}:{li + 1} calls '{marker}' without TryConsumeBotRpcBudget guard within 55 preceding lines.");
                            errors++;
                        }
                    }
                }

                if (code.Contains("il2cpp_string_intern(", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine($"  [STATIC LINT ERROR] {relPath}:{li + 1} calls IL2CPP.il2cpp_string_intern(string), which marshals C# string as ANSI char* into Il2CppString*; use ManagedStringToIl2Cpp + il2cpp_gchandle_new instead.");
                    errors++;
                }

                if (code.Contains("[DllImport(", StringComparison.Ordinal))
                    hasDllImport = true;

                int eqIdx = code.IndexOf('=');
                int openParenIdx = code.IndexOf('(');
                int dictIdx = code.IndexOf("Dictionary<IntPtr,", StringComparison.Ordinal);
                if (dictIdx >= 0 && (openParenIdx < 0 || dictIdx < openParenIdx) && (eqIdx < 0 || dictIdx < eqIdx) && ContainsWholeWordBefore(code, dictIdx, "static"))
                {
                    int depth = 1;
                    int pos = dictIdx + "Dictionary<".Length;
                    while (pos < code.Length && depth > 0)
                    {
                        if (code[pos] == '<') depth++;
                        else if (code[pos] == '>') depth--;
                        pos++;
                    }
                    while (pos < code.Length && char.IsWhiteSpace(code[pos]))
                        pos++;
                    int idStart = pos;
                    while (pos < code.Length && IsIdentChar(code[pos]))
                        pos++;
                    if (pos > idStart && !char.IsDigit(code[idStart]))
                        intPtrDicts.Add((relPath, li + 1, code.Substring(idStart, pos - idStart), false));
                }

                int setIdx = code.IndexOf("HashSet<IntPtr>", StringComparison.Ordinal);
                if (setIdx >= 0 && (openParenIdx < 0 || setIdx < openParenIdx) && (eqIdx < 0 || setIdx < eqIdx) && ContainsWholeWordBefore(code, setIdx, "static"))
                {
                    int pos = setIdx + "HashSet<IntPtr>".Length;
                    while (pos < code.Length && char.IsWhiteSpace(code[pos]))
                        pos++;
                    int idStart = pos;
                    while (pos < code.Length && IsIdentChar(code[pos]))
                        pos++;
                    if (pos > idStart && !char.IsDigit(code[idStart]))
                        intPtrDicts.Add((relPath, li + 1, code.Substring(idStart, pos - idStart), true));
                }
            }

            string noComments = fileStripped.ToString();
            strippedSources.Add(noComments);

            if (relPath.Equals("src/EasyRed2AI/Modules/Vision/VisionRangeAndCamo.cs", StringComparison.OrdinalIgnoreCase))
            {
                int cStart = noComments.IndexOf("class Creature_CanSee_Patch", StringComparison.Ordinal);
                int tStart = noComments.IndexOf("class TurretAI_CanSee_Patch", StringComparison.Ordinal);
                int pStart = noComments.IndexOf("class AIPlane_GetBestAircraftVisibleEnemy_Patch", StringComparison.Ordinal);
                if (cStart >= 0 && tStart > cStart)
                {
                    string cSpan = noComments.Substring(cStart, tStart - cStart);
                    if (cSpan.Contains(".TryCast<", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine($"  [STATIC LINT ERROR] {relPath}: Creature_CanSee_Patch must not call .TryCast< (Spottable pool eviction risk).");
                        errors++;
                    }
                }
                if (tStart >= 0)
                {
                    int tEnd = pStart > tStart ? pStart : noComments.Length;
                    string tSpan = noComments.Substring(tStart, tEnd - tStart);
                    if (tSpan.Contains(".TryCast<", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine($"  [STATIC LINT ERROR] {relPath}: TurretAI_CanSee_Patch must not call .TryCast< (Spottable pool eviction risk).");
                        errors++;
                    }
                }
            }

            if (relPath.Equals("src/EasyRed2AI/Plugin.cs", StringComparison.OrdinalIgnoreCase))
            {
                var safePatchTypes = new HashSet<string>(StringComparer.Ordinal);
                const string safeMarker = "SafePatch(typeof(";
                int spPos = 0;
                while (spPos < noComments.Length)
                {
                    int idx = noComments.IndexOf(safeMarker, spPos, StringComparison.Ordinal);
                    if (idx < 0)
                        break;
                    int tStart = idx + safeMarker.Length;
                    int tEnd = noComments.IndexOf(')', tStart);
                    if (tEnd > tStart)
                    {
                        string typeName = noComments.Substring(tStart, tEnd - tStart).Trim();
                        if (!safePatchTypes.Add(typeName))
                        {
                            Console.Error.WriteLine($"  [STATIC LINT ERROR] {relPath}: duplicate SafePatch registration for '{typeName}'.");
                            errors++;
                        }
                    }
                    spPos = tStart;
                }

                var nativeDetourTypes = new HashSet<string>(StringComparer.Ordinal);
                const string detourMarker = ".InstallNativeDetour()";
                int dtPos = 0;
                while (dtPos < noComments.Length)
                {
                    int idx = noComments.IndexOf(detourMarker, dtPos, StringComparison.Ordinal);
                    if (idx < 0)
                        break;
                    int tEnd = idx;
                    int tStart = tEnd - 1;
                    while (tStart >= 0 && (IsIdentChar(noComments[tStart]) || noComments[tStart] == '.'))
                        tStart--;
                    tStart++;
                    if (tEnd > tStart)
                    {
                        string typeName = noComments.Substring(tStart, tEnd - tStart).Trim('.');
                        if (!string.IsNullOrEmpty(typeName) && !nativeDetourTypes.Add(typeName))
                        {
                            Console.Error.WriteLine($"  [STATIC LINT ERROR] {relPath}: duplicate InstallNativeDetour registration for '{typeName}'.");
                            errors++;
                        }
                    }
                    dtPos = idx + detourMarker.Length;
                }
            }

            if (checkBotRpc)
            {
                string fileNameOnly = Path.GetFileName(relPath);
                int firstDot = fileNameOnly.IndexOf('.');
                string familyStem = firstDot > 0 ? fileNameOnly.Substring(0, firstDot) : Path.GetFileNameWithoutExtension(fileNameOnly);
                string familyKey = Path.GetDirectoryName(relPath)?.Replace('\\', '/') + "/" + familyStem;

                bool hasOwnerGuard = false;
                for (int i = 0; i < ownerGuardMarkers.Length && !hasOwnerGuard; i++)
                    hasOwnerGuard = noComments.Contains(ownerGuardMarkers[i], StringComparison.Ordinal);
                if (hasOwnerGuard)
                    familiesWithOwnerGuard.Add(familyKey);

                bool touchedBotRpc = false;
                for (int i = 0; i < botRpcCallMarkers.Length && !touchedBotRpc; i++)
                    touchedBotRpc = noComments.Contains(botRpcCallMarkers[i], StringComparison.Ordinal);

                if (touchedBotRpc && !hasOwnerGuard)
                    botRpcFilesPending.Add((relPath, familyKey));
            }

            if (hasDllImport && !noComments.Contains("OperatingSystem.IsWindows()", StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"  [STATIC LINT ERROR] {relPath} uses [DllImport] without an OperatingSystem.IsWindows() runtime guard.");
                errors++;
            }
        }

        foreach (var pending in botRpcFilesPending)
        {
            if (!familiesWithOwnerGuard.Contains(pending.FamilyKey))
            {
                Console.Error.WriteLine($"  [COOP OWNER ERROR] {pending.RelPath} invokes networked bot actions without an ownership guard (IsLocallyOwnedBot / IsMasterClient / OwnSyncher).");
                errors++;
            }
        }

        string allCodeNoComments = string.Join("\n", strippedSources);
        int dictCount = 0;
        int setCount = 0;
        foreach (var d in intPtrDicts)
        {
            if (d.IsSet) setCount++;
            else dictCount++;
            bool hasClean =
                ContainsIdentPrefix(allCodeNoComments, d.Name + ".Clear(") ||
                ContainsIdentPrefix(allCodeNoComments, d.Name + ".Remove(") ||
                ContainsPruneCall(allCodeNoComments, "PruneDict(", d.Name) ||
                ContainsPruneCall(allCodeNoComments, "PruneSet(", d.Name) ||
                ContainsAliasClearCall(allCodeNoComments, d.Name);
            if (!hasClean)
            {
                string kind = d.IsSet ? "HashSet<IntPtr>" : "Dictionary<IntPtr, ...>";
                Console.Error.WriteLine($"  [STATIC LINT ERROR] {d.RelPath}:{d.LineNo} static {kind} '{d.Name}' has no Clear/Remove/PruneDict eviction path.");
                errors++;
            }
        }

        if (errors > 0)
            return errors;

        Console.WriteLine($"  -> Verified {dictCount} static IntPtr dictionaries & {setCount} sets (0 leaks), {checkedBotRpcCalls} Co-op bot-RPC call sites (0 unthrottled) & 0 IL2CPP footguns");
        return 0;
    }

    private static string StripCSharpCommentsAndStrings(string line, ref bool inBlockComment, ref bool inVerbatimString)
    {
        var sb = new System.Text.StringBuilder(line.Length);
        bool inStr = false;
        bool inChar = false;
        bool escape = false;
        int n = line.Length;

        for (int i = 0; i < n; i++)
        {
            char c = line[i];
            char next = i + 1 < n ? line[i + 1] : '\0';

            if (inBlockComment)
            {
                if (c == '*' && next == '/')
                {
                    inBlockComment = false;
                    i++;
                }
                continue;
            }

            if (inVerbatimString)
            {
                if (c == '"' && next == '"')
                {
                    i++;
                    continue;
                }
                if (c == '"')
                {
                    inVerbatimString = false;
                    sb.Append('"');
                }
                else
                {
                    sb.Append(' ');
                }
                continue;
            }

            if (inStr)
            {
                if (escape)
                {
                    escape = false;
                }
                else if (c == '\\')
                {
                    escape = true;
                }
                else if (c == '"')
                {
                    inStr = false;
                    sb.Append('"');
                    continue;
                }
                sb.Append(' ');
                continue;
            }

            if (inChar)
            {
                if (escape)
                {
                    escape = false;
                }
                else if (c == '\\')
                {
                    escape = true;
                }
                else if (c == '\'')
                {
                    inChar = false;
                    sb.Append('\'');
                    continue;
                }
                sb.Append(' ');
                continue;
            }

            if (c == '/' && next == '/')
                break;

            if (c == '/' && next == '*')
            {
                inBlockComment = true;
                i++;
                continue;
            }

            if (c == '@' && next == '"')
            {
                inVerbatimString = true;
                sb.Append('"');
                i++;
                continue;
            }

            if (c == '"')
            {
                inStr = true;
                sb.Append('"');
                continue;
            }

            if (c == '\'')
            {
                inChar = true;
                sb.Append('\'');
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    private static int CountNewlinesBefore(string s, int index)
    {
        int line = 1;
        int lim = Math.Min(index, s.Length);
        for (int i = 0; i < lim; i++)
        {
            if (s[i] == '\n')
                line++;
        }
        return line;
    }

    private static bool ContainsKeywordBefore(string text, int startIdx, int endIdx, string keyword)
    {
        int pos = startIdx;
        while (pos < endIdx)
        {
            int hit = text.IndexOf(keyword, pos, endIdx - pos, StringComparison.Ordinal);
            if (hit < 0)
                return false;
            bool leftOk = hit == startIdx || !IsIdentChar(text[hit - 1]);
            int after = hit + keyword.Length;
            bool rightOk = after >= endIdx || !IsIdentChar(text[after]);
            if (leftOk && rightOk)
                return true;
            pos = after;
        }
        return false;
    }

    private static string ExtractClassBodyFromStripped(string codeNoStrings, string className)
    {
        int searchPos = 0;
        while (searchPos < codeNoStrings.Length)
        {
            int cIdx = codeNoStrings.IndexOf("class", searchPos, StringComparison.Ordinal);
            if (cIdx < 0)
                return null;

            bool leftOk = cIdx == 0 || !IsIdentChar(codeNoStrings[cIdx - 1]);
            int afterClass = cIdx + "class".Length;
            bool rightWs = afterClass < codeNoStrings.Length && char.IsWhiteSpace(codeNoStrings[afterClass]);
            if (leftOk && rightWs)
            {
                int p = afterClass;
                while (p < codeNoStrings.Length && char.IsWhiteSpace(codeNoStrings[p]))
                    p++;

                if (p + className.Length <= codeNoStrings.Length &&
                    string.CompareOrdinal(codeNoStrings, p, className, 0, className.Length) == 0)
                {
                    int afterName = p + className.Length;
                    if (afterName >= codeNoStrings.Length || !IsIdentChar(codeNoStrings[afterName]))
                    {
                        int bracePos = afterName;
                        while (bracePos < codeNoStrings.Length && codeNoStrings[bracePos] != '{' && codeNoStrings[bracePos] != ';')
                            bracePos++;

                        if (bracePos < codeNoStrings.Length && codeNoStrings[bracePos] == '{')
                        {
                            int depth = 1;
                            int scan = bracePos + 1;
                            while (scan < codeNoStrings.Length && depth > 0)
                            {
                                char ch = codeNoStrings[scan];
                                if (ch == '{') depth++;
                                else if (ch == '}') depth--;
                                scan++;
                            }
                            if (depth == 0)
                                return codeNoStrings.Substring(bracePos, scan - bracePos);
                        }
                    }
                }
            }

            searchPos = cIdx + 1;
        }
        return null;
    }

    private static int VerifyArchitecturalContracts(Assembly modAsm, string workspaceDir, string modDll)
    {
        string srcRoot = Path.Combine(workspaceDir, @"src\EasyRed2AI");
        if (!Directory.Exists(srcRoot))
            return 0;

        string[] files = Directory.GetFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        int errors = 0;
        int logicFileCount = 0;
        int driverLeakCount = 0;
        int coopPlayerLeakCount = 0;
        int vehicleHealthLeakCount = 0;
        int regressionGuardLeakCount = 0;
        int staticCollectionCount = 0;
        string[] bannedLogicTokens = { "UnityEngine", "Il2Cpp", "HarmonyLib", "BepInEx", "Photon" };
        string[] bannedCoopPlayerMethods = { ".IsPlayer", ".PlayerIsDriving", ".PlayerIsInside" };
        string[] bannedProtectedFields = { ".hiddenValue", ".fakeValue", ".cryptoKey" };
        var isOpenForJoinersAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "src/EasyRed2AI/Core/AiCore.WorldQuery.cs",
            "src/EasyRed2AI/Logic/VehicleCrewSeatPolicy.cs",
            "src/EasyRed2AI/Modules/MacroAndVehicles/TurretAmmoAndBailout.cs",
            "src/EasyRed2AI/Modules/Goap/SoldierGoapExecution.ScavengeAndCrew.cs",
            "src/EasyRed2AI/UI/ConfigMenuAndHud.HudAndRoster.cs"
        };
        var protectedFieldAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "src/EasyRed2AI/Core/AiCore.WorldQuery.cs",
            "src/EasyRed2AI/UI/MapPickerMenu.cs"
        };
        var radioNotifyAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "src/EasyRed2AI/Core/AiCore.TheaterAndOverrides.cs",
            "src/EasyRed2AI/UI/ConfigMenuAndHud.HudAndRoster.cs",
            "src/EasyRed2AI/Modules/Goap/TeamNetAndSquadCommand.cs",
            "src/EasyRed2AI/Modules/Goap/SoldierGoapExecution.ScavengeAndCrew.cs",
            "src/EasyRed2AI/Modules/MacroAndVehicles/MacroObjectiveDirector.cs"
        };
        string[] bannedMojibakeSeqs = { "\u00e2\u20ac", "\u00c3\u00a2", "\u00c2\u00a0", "\u00c5\u00ab", "\u00c5\u008d", "\u00c2\u00b0", "\u00c2\u00b1", "\u00c3\u2014" };
        var fileCodeNoStrings = new List<(string RelPath, string FullCode)>(files.Length);
        var fileCodeLines = new List<(string RelPath, string[] Lines)>(files.Length);

        foreach (string filePath in files)
        {
            string relPath = Path.GetRelativePath(workspaceDir, filePath).Replace('\\', '/');
            string[] lines = File.ReadAllLines(filePath, System.Text.Encoding.UTF8);
            bool inBlockCommentForLogic = false;
            bool inBlockComment = false;
            bool inVerbatimString = false;
            var fullCodeSb = new System.Text.StringBuilder(lines.Length * 40);
            var strippedLines = new string[lines.Length];
            string currentClassName = string.Empty;

            bool isLogicFile = relPath.StartsWith("src/EasyRed2AI/Logic/", StringComparison.OrdinalIgnoreCase);
            bool isAiCoreFile = relPath.StartsWith("src/EasyRed2AI/Core/AiCore.", StringComparison.OrdinalIgnoreCase) &&
                                !relPath.Equals("src/EasyRed2AI/Core/AiCore.WorldQuery.cs", StringComparison.OrdinalIgnoreCase);
            bool checkDriverContract = !isAiCoreFile;
            bool checkVehicleHealthContract = !isLogicFile && !isAiCoreFile;
            bool checkCoopPlayerContract =
                !isLogicFile &&
                !relPath.StartsWith("src/EasyRed2AI/UI/", StringComparison.OrdinalIgnoreCase) &&
                !relPath.Equals("src/EasyRed2AI/Core/AiCore.OwnershipAndCoop.cs", StringComparison.OrdinalIgnoreCase);
            if (isLogicFile)
                logicFileCount++;

            for (int li = 0; li < lines.Length; li++)
            {
                string rawLine = lines[li];
                for (int mi = 0; mi < bannedMojibakeSeqs.Length; mi++)
                {
                    if (rawLine.IndexOf(bannedMojibakeSeqs[mi], StringComparison.Ordinal) >= 0)
                    {
                        Console.Error.WriteLine($"  [UTF8 MOJIBAKE CONTRACT ERROR] {relPath}:{li + 1} contains UTF-8/CP1252 mojibake sequence.");
                        errors++;
                        break;
                    }
                }

                string codeWithStr = StripCSharpCommentsPreservingStrings(lines[li], ref inBlockCommentForLogic);
                if (isLogicFile && !string.IsNullOrWhiteSpace(codeWithStr))
                {
                    foreach (string banned in bannedLogicTokens)
                    {
                        if (codeWithStr.Contains(banned, StringComparison.Ordinal))
                        {
                            Console.Error.WriteLine($"  [LOGIC CORE ERROR] {relPath}:{li + 1} references engine/modding token '{banned}'; Logic/ must remain pure C#.");
                            errors++;
                        }
                    }
                }

                string codeNoStr = StripCSharpCommentsAndStrings(lines[li], ref inBlockComment, ref inVerbatimString);
                strippedLines[li] = codeNoStr;
                fullCodeSb.Append(codeNoStr).Append('\n');

                // Track enclosing class declaration name for scoped contract allowlists
                if (!string.IsNullOrWhiteSpace(codeNoStr))
                {
                    int clIdx = 0;
                    while ((clIdx = codeNoStr.IndexOf("class", clIdx, StringComparison.Ordinal)) >= 0)
                    {
                        bool leftOk = clIdx == 0 || !IsIdentChar(codeNoStr[clIdx - 1]);
                        int after = clIdx + "class".Length;
                        if (leftOk && after < codeNoStr.Length && char.IsWhiteSpace(codeNoStr[after]))
                        {
                            int p = after;
                            while (p < codeNoStr.Length && char.IsWhiteSpace(codeNoStr[p])) p++;
                            if (p < codeNoStr.Length && IsIdentChar(codeNoStr[p]) && !(codeNoStr[p] >= '0' && codeNoStr[p] <= '9'))
                            {
                                int nameStart = p;
                                while (p < codeNoStr.Length && IsIdentChar(codeNoStr[p])) p++;
                                currentClassName = codeNoStr.Substring(nameStart, p - nameStart);
                            }
                        }
                        clIdx = after;
                    }
                }

                // 2e. High-signal zero-noise regression-guard contracts
                if (!string.IsNullOrWhiteSpace(codeWithStr))
                {
                    bool allowRefreshAnim =
                        relPath.Equals("src/EasyRed2AI/Modules/Infantry/CloseCombatAndSupport.cs", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(currentClassName, "Soldier_RefreshAnimatorState_Patch", StringComparison.Ordinal);
                    if (!allowRefreshAnim)
                    {
                        int faIdx = 0;
                        while ((faIdx = codeWithStr.IndexOf("ForceAnimatorState", faIdx, StringComparison.Ordinal)) >= 0)
                        {
                            bool leftOk = faIdx == 0 || !IsIdentChar(codeWithStr[faIdx - 1]);
                            int after = faIdx + "ForceAnimatorState".Length;
                            if (leftOk && (after >= codeWithStr.Length || !IsIdentChar(codeWithStr[after])))
                            {
                                int p = after;
                                while (p < codeWithStr.Length && char.IsWhiteSpace(codeWithStr[p])) p++;
                                if (p < codeWithStr.Length && codeWithStr[p] == '(')
                                {
                                    p++;
                                    while (p < codeWithStr.Length && char.IsWhiteSpace(codeWithStr[p])) p++;
                                    if (p + "\"Injured\"".Length <= codeWithStr.Length &&
                                        string.CompareOrdinal(codeWithStr, p, "\"Injured\"", 0, "\"Injured\"".Length) == 0)
                                    {
                                        Console.Error.WriteLine($"  [ANIM CONTRACT ERROR] {relPath}:{li + 1} calls 'ForceAnimatorState(\"Injured\", ...)' (corrupts incapacitated/revive animator state).");
                                        regressionGuardLeakCount++;
                                        errors++;
                                        break;
                                    }
                                }
                            }
                            faIdx = after;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(codeNoStr))
                {
                    int rwIdx = 0;
                    while ((rwIdx = codeNoStr.IndexOf("RadioRequestWaiting", rwIdx, StringComparison.Ordinal)) >= 0)
                    {
                        bool leftOk = rwIdx == 0 || !IsIdentChar(codeNoStr[rwIdx - 1]);
                        int after = rwIdx + "RadioRequestWaiting".Length;
                        if (leftOk && (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after])))
                        {
                            Console.Error.WriteLine($"  [ARTY CONTRACT ERROR] {relPath}:{li + 1} calls unconfirmed 'RadioRequestWaiting()' (fires before artillery confirmation); use RadioRequestActiveAndConfirmed() + live battery verification.");
                            regressionGuardLeakCount++;
                            errors++;
                            break;
                        }
                        rwIdx = after;
                    }

                    int fcIdx = 0;
                    while ((fcIdx = codeNoStr.IndexOf("ForceControllerEnabled", fcIdx, StringComparison.Ordinal)) >= 0)
                    {
                        bool leftOk = fcIdx == 0 || !IsIdentChar(codeNoStr[fcIdx - 1]);
                        int after = fcIdx + "ForceControllerEnabled".Length;
                        if (leftOk && (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after])))
                        {
                            Console.Error.WriteLine($"  [PHYSICS CONTRACT ERROR] {relPath}:{li + 1} calls 'ForceControllerEnabled()' (breaks >45 deg slope CharacterController handling on grounded AI).");
                            regressionGuardLeakCount++;
                            errors++;
                            break;
                        }
                        fcIdx = after;
                    }

                    int apIdx = 0;
                    while ((apIdx = codeNoStr.IndexOf("AudioListener.pause", apIdx, StringComparison.Ordinal)) >= 0)
                    {
                        bool leftOk = apIdx == 0 || !IsIdentChar(codeNoStr[apIdx - 1]);
                        int after = apIdx + "AudioListener.pause".Length;
                        if (leftOk && (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after])))
                        {
                            int p = after;
                            while (p < codeNoStr.Length && char.IsWhiteSpace(codeNoStr[p])) p++;
                            if (p < codeNoStr.Length && codeNoStr[p] == '=' && (p + 1 >= codeNoStr.Length || codeNoStr[p + 1] != '='))
                            {
                                p++;
                                while (p < codeNoStr.Length && char.IsWhiteSpace(codeNoStr[p])) p++;
                                if (p + 4 <= codeNoStr.Length &&
                                    string.CompareOrdinal(codeNoStr, p, "true", 0, 4) == 0 &&
                                    (p + 4 >= codeNoStr.Length || !IsIdentChar(codeNoStr[p + 4])))
                                {
                                    Console.Error.WriteLine($"  [AUDIO CONTRACT ERROR] {relPath}:{li + 1} sets 'AudioListener.pause = true' (causes FMOD 'Ran out of virtual channels' spam); mute via AudioListener.volume = 0f.");
                                    regressionGuardLeakCount++;
                                    errors++;
                                    break;
                                }
                            }
                        }
                        apIdx = after;
                    }

                    if (!protectedFieldAllowlist.Contains(relPath))
                    {
                        for (int pi = 0; pi < bannedProtectedFields.Length; pi++)
                        {
                            string tok = bannedProtectedFields[pi];
                            int pfIdx = 0;
                            while ((pfIdx = codeNoStr.IndexOf(tok, pfIdx, StringComparison.Ordinal)) >= 0)
                            {
                                int after = pfIdx + tok.Length;
                                if (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after]))
                                {
                                    Console.Error.WriteLine($"  [PROTECTED FIELD CONTRACT ERROR] {relPath}:{li + 1} accesses Protected* internal field '{tok}' directly; use vanilla Protected* wrapper APIs.");
                                    regressionGuardLeakCount++;
                                    errors++;
                                    break;
                                }
                                pfIdx = after;
                            }
                        }
                    }

                    if (!isOpenForJoinersAllowlist.Contains(relPath))
                    {
                        int ojIdx = 0;
                        while ((ojIdx = codeNoStr.IndexOf("isOpenForJoiners", ojIdx, StringComparison.Ordinal)) >= 0)
                        {
                            bool leftOk = ojIdx == 0 || !IsIdentChar(codeNoStr[ojIdx - 1]);
                            int after = ojIdx + "isOpenForJoiners".Length;
                            if (leftOk && (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after])))
                            {
                                Console.Error.WriteLine($"  [CREW CONTRACT ERROR] {relPath}:{li + 1} reads 'isOpenForJoiners' outside allowlisted squad/crew modules; use AiCore.IsTrueVehicleCrewSquad.");
                                regressionGuardLeakCount++;
                                errors++;
                                break;
                            }
                            ojIdx = after;
                        }
                    }

                    if (!radioNotifyAllowlist.Contains(relPath))
                    {
                        int rnIdx = 0;
                        while ((rnIdx = codeNoStr.IndexOf("ShowPlayerOrderOrRadioNotification", rnIdx, StringComparison.Ordinal)) >= 0)
                        {
                            bool leftOk = rnIdx == 0 || !IsIdentChar(codeNoStr[rnIdx - 1]);
                            int after = rnIdx + "ShowPlayerOrderOrRadioNotification".Length;
                            if (leftOk && (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after])))
                            {
                                Console.Error.WriteLine($"  [RADIO UX CONTRACT ERROR] {relPath}:{li + 1} calls 'ShowPlayerOrderOrRadioNotification' outside allowlisted radio-gated/local UX modules; use AiCore.TryShowLocalPlayerRadioHint or gate with radio link.");
                                regressionGuardLeakCount++;
                                errors++;
                                break;
                            }
                            rnIdx = after;
                        }
                    }
                }

                if (checkDriverContract && !string.IsNullOrWhiteSpace(codeNoStr))
                {
                    int idx = 0;
                    while ((idx = codeNoStr.IndexOf(".isDriver", idx, StringComparison.Ordinal)) >= 0)
                    {
                        int after = idx + ".isDriver".Length;
                        if (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after]))
                        {
                            Console.Error.WriteLine($"  [DRIVER SEAT CONTRACT ERROR] {relPath}:{li + 1} reads raw '.isDriver' outside AiCore; use AiCore.IsDriverSeatIndex / AiCore.IsVehicleDriverSeat.");
                            driverLeakCount++;
                            errors++;
                            break;
                        }
                        idx = after;
                    }

                    // 2b. Faction comparison contract outside AiCore.cs
                    int fIdx = 0;
                    while ((fIdx = codeNoStr.IndexOf(".faction", fIdx, StringComparison.Ordinal)) >= 0)
                    {
                        int after = fIdx + ".faction".Length;
                        if (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after]))
                        {
                            int p = after;
                            while (p < codeNoStr.Length && char.IsWhiteSpace(codeNoStr[p])) p++;
                            if (p + 1 < codeNoStr.Length &&
                                ((codeNoStr[p] == '=' && codeNoStr[p + 1] == '=') ||
                                 (codeNoStr[p] == '!' && codeNoStr[p + 1] == '=')))
                            {
                                Console.Error.WriteLine($"  [FACTION CONTRACT ERROR] {relPath}:{li + 1} compares raw '.faction' outside AiCore; use AiCore.AreSameSideFactions / AiCore.IsNeutralFaction.");
                                errors++;
                                break;
                            }
                        }
                        fIdx = after;
                    }
                }

                // 2d. Vehicle hull health / damage contract outside AiCore
                if (checkVehicleHealthContract && !string.IsNullOrWhiteSpace(codeNoStr))
                {
                    int gIdx = 0;
                    while ((gIdx = codeNoStr.IndexOf(".GetDamage", gIdx, StringComparison.Ordinal)) >= 0)
                    {
                        int after = gIdx + ".GetDamage".Length;
                        if (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after]))
                        {
                            int p = after;
                            while (p < codeNoStr.Length && char.IsWhiteSpace(codeNoStr[p])) p++;
                            if (p < codeNoStr.Length && codeNoStr[p] == '(')
                            {
                                Console.Error.WriteLine($"  [VEHICLE HEALTH CONTRACT ERROR] {relPath}:{li + 1} calls raw '.GetDamage()' outside AiCore (ER2 returns remaining hull HP); use AiCore.GetVehicleRemainingHullLife / GetVehicleHullDamageTaken / GetVehicleHullDamage01 / IsVehicleHullDoomed.");
                                vehicleHealthLeakCount++;
                                errors++;
                                break;
                            }
                        }
                        gIdx = after;
                    }

                    int lIdx = 0;
                    while ((lIdx = codeNoStr.IndexOf(".life", lIdx, StringComparison.Ordinal)) >= 0)
                    {
                        int after = lIdx + ".life".Length;
                        if (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after]))
                        {
                            Console.Error.WriteLine($"  [VEHICLE HEALTH CONTRACT ERROR] {relPath}:{li + 1} reads raw '.life' outside AiCore; use AiCore.GetVehicleRemainingHullLife / GetVehicleHullDamage01 / IsVehicleHullDoomed.");
                            vehicleHealthLeakCount++;
                            errors++;
                            break;
                        }
                        lIdx = after;
                    }
                }

                // 2c. Co-op human player contract outside AiCore.OwnershipAndCoop / UI
                if (checkCoopPlayerContract && !string.IsNullOrWhiteSpace(codeNoStr))
                {
                    foreach (string bannedMethod in bannedCoopPlayerMethods)
                    {
                        int cIdx = 0;
                        while ((cIdx = codeNoStr.IndexOf(bannedMethod, cIdx, StringComparison.Ordinal)) >= 0)
                        {
                            int after = cIdx + bannedMethod.Length;
                            if (after >= codeNoStr.Length || !IsIdentChar(codeNoStr[after]))
                            {
                                int p = after;
                                while (p < codeNoStr.Length && char.IsWhiteSpace(codeNoStr[p])) p++;
                                if (p < codeNoStr.Length && codeNoStr[p] == '(')
                                {
                                    Console.Error.WriteLine($"  [COOP PLAYER CONTRACT ERROR] {relPath}:{li + 1} calls raw '{bannedMethod}()' outside AiCore.OwnershipAndCoop / UI; use AiCore.IsAnyHumanPlayer* or AiCore.IsLocalPlayer*.");
                                    coopPlayerLeakCount++;
                                    errors++;
                                    break;
                                }
                            }
                            cIdx = after;
                        }
                    }
                }
            }

            fileCodeNoStrings.Add((relPath, fullCodeSb.ToString()));
            fileCodeLines.Add((relPath, strippedLines));
        }

        // 2f. Exact IL MemberReference regression bans against Assembly-CSharp
        using (FileStream banFs = File.OpenRead(modDll))
        using (var banPe = new PEReader(banFs))
        {
            MetadataReader banMr = banPe.GetMetadataReader();
            foreach (MemberReferenceHandle mrh in banMr.MemberReferences)
            {
                MemberReference mem = banMr.GetMemberReference(mrh);
                if (mem.Parent.Kind != HandleKind.TypeReference)
                    continue;
                string parentFullName = ResolveTypeReferenceFullName(banMr, (TypeReferenceHandle)mem.Parent, out string parentAsmName);
                if (!string.Equals(parentAsmName, "Assembly-CSharp", StringComparison.Ordinal))
                    continue;
                string memberName = banMr.GetString(mem.Name);
                if (parentFullName == "Squad" && memberName == "get_IsVehicleCrew")
                {
                    Console.Error.WriteLine("  [CREW CONTRACT ERROR] EasyRed2HumanAI.dll references vanilla 'Squad.get_IsVehicleCrew()' (compiles to '!isOpenForJoiners', broken on Co-op/transport infantry); use AiCore.IsTrueVehicleCrewSquad.");
                    regressionGuardLeakCount++;
                    errors++;
                }
                else if (parentFullName == "Squad" && memberName == "RadioRequestWaiting")
                {
                    Console.Error.WriteLine("  [ARTY CONTRACT ERROR] EasyRed2HumanAI.dll references unconfirmed 'Squad.RadioRequestWaiting()'; use RadioRequestActiveAndConfirmed() + live battery verification.");
                    regressionGuardLeakCount++;
                    errors++;
                }
                else if (parentFullName == "Soldier" && memberName == "ForceControllerEnabled")
                {
                    Console.Error.WriteLine("  [PHYSICS CONTRACT ERROR] EasyRed2HumanAI.dll references 'Soldier.ForceControllerEnabled()' (breaks >45 deg slope CharacterController handling on grounded AI).");
                    regressionGuardLeakCount++;
                    errors++;
                }
            }
        }

        // 3. CoopProtocol single-registry & uniqueness + anti-hardcode scan
        int coopCodeCount = 0;
        Type coopProtocolType = modAsm.GetType("EasyRed2HumanAI.CoopProtocol");
        if (coopProtocolType == null)
        {
            Console.Error.WriteLine("  [COOP PROTOCOL ERROR] Missing EasyRed2HumanAI.CoopProtocol type.");
            errors++;
        }
        else
        {
            var seenCodes = new Dictionary<byte, string>();
            foreach (FieldInfo f in coopProtocolType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (!f.IsLiteral || f.FieldType != typeof(byte))
                    continue;

                byte codeVal = (byte)f.GetRawConstantValue();
                coopCodeCount++;
                if (codeVal < 1 || codeVal > 199)
                {
                    Console.Error.WriteLine($"  [COOP PROTOCOL ERROR] CoopProtocol.{f.Name} = {codeVal} is outside Photon PUN custom event range [1, 199].");
                    errors++;
                }
                if (seenCodes.TryGetValue(codeVal, out string existingName))
                {
                    Console.Error.WriteLine($"  [COOP PROTOCOL ERROR] CoopProtocol duplicate event code {codeVal} on '{f.Name}' and '{existingName}'.");
                    errors++;
                }
                else
                {
                    seenCodes[codeVal] = f.Name;
                }
            }

            if (coopCodeCount < 3)
            {
                Console.Error.WriteLine($"  [COOP PROTOCOL ERROR] Expected at least 3 literal byte event codes in CoopProtocol, found {coopCodeCount}.");
                errors++;
            }
        }

        foreach (var fileEntry in fileCodeNoStrings)
        {
            if (fileEntry.RelPath.Equals("src/EasyRed2AI/Core/BattleContracts.cs", StringComparison.OrdinalIgnoreCase))
                continue;

            string s = fileEntry.FullCode;
            int idx = 0;
            while ((idx = s.IndexOf("PhotonEventCode", idx, StringComparison.Ordinal)) >= 0)
            {
                int p = idx + "PhotonEventCode".Length;
                while (p < s.Length && char.IsWhiteSpace(s[p])) p++;
                if (p < s.Length && s[p] == '=' && (p + 1 >= s.Length || s[p + 1] != '='))
                {
                    p++;
                    while (p < s.Length && char.IsWhiteSpace(s[p])) p++;
                    if (p < s.Length && s[p] >= '0' && s[p] <= '9')
                    {
                        int lineNo = CountNewlinesBefore(s, idx);
                        Console.Error.WriteLine($"  [COOP PROTOCOL ERROR] {fileEntry.RelPath}:{lineNo} hardcodes numeric PhotonEventCode literal; reference CoopProtocol.* instead.");
                        errors++;
                    }
                }
                idx += "PhotonEventCode".Length;
            }

            idx = 0;
            while ((idx = s.IndexOf("RaiseEvent", idx, StringComparison.Ordinal)) >= 0)
            {
                bool leftOk = idx == 0 || !IsIdentChar(s[idx - 1]);
                int p = idx + "RaiseEvent".Length;
                if (leftOk)
                {
                    while (p < s.Length && char.IsWhiteSpace(s[p])) p++;
                    if (p < s.Length && s[p] == '(')
                    {
                        p++;
                        while (p < s.Length && char.IsWhiteSpace(s[p])) p++;
                        if (p < s.Length && s[p] >= '0' && s[p] <= '9')
                        {
                            int lineNo = CountNewlinesBefore(s, idx);
                            Console.Error.WriteLine($"  [COOP PROTOCOL ERROR] {fileEntry.RelPath}:{lineNo} passes numeric literal directly to RaiseEvent(...); use CoopProtocol.* constant.");
                            errors++;
                        }
                    }
                }
                idx = p > idx ? p : idx + 1;
            }
        }

        // 4. Bidirectional [CompatDomain] gate enforcement
        int compatDomainCount = 0;
        string[] compatCheckPrefixes = { "ModCompat.IsEnabled(", "ModCompat.IsYielded(", "AiCore.IsHotEnabled(" };
        var compatFlagNames = new HashSet<string>(StringComparer.Ordinal);
        Type compatEnumType = modAsm.GetType("EasyRed2HumanAI.Logic.CompatYieldFlags");
        if (compatEnumType != null && compatEnumType.IsEnum)
        {
            foreach (string n in Enum.GetNames(compatEnumType))
                compatFlagNames.Add(n);
        }

        foreach (Type t in modAsm.GetTypes())
        {
            var declaredFlags = new HashSet<string>(StringComparer.Ordinal);
            bool hasCompatAttr = false;
            bool isHarmonyPatchType = false;
            foreach (CustomAttributeData a in t.GetCustomAttributesData())
            {
                if (a.AttributeType.Name == "HarmonyPatchAttribute")
                    isHarmonyPatchType = true;

                if (a.AttributeType.Name != "CompatDomainAttribute")
                    continue;

                hasCompatAttr = true;
                if (a.ConstructorArguments.Count != 1)
                {
                    Console.Error.WriteLine($"  [COMPAT CONTRACT ERROR] {t.FullName} has invalid [CompatDomain] constructor arguments.");
                    errors++;
                    continue;
                }

                CustomAttributeTypedArgument arg = a.ConstructorArguments[0];
                string flagName = Enum.GetName(arg.ArgumentType, arg.Value);
                if (string.IsNullOrEmpty(flagName))
                {
                    Console.Error.WriteLine($"  [COMPAT CONTRACT ERROR] {t.FullName} [CompatDomain] must specify a single named CompatYieldFlags member.");
                    errors++;
                    continue;
                }
                declaredFlags.Add(flagName);
            }
            if (!hasCompatAttr && !isHarmonyPatchType)
                continue;

            if (declaredFlags.Count > 0)
                compatDomainCount++;

            System.Text.StringBuilder classBodySb = null;
            string matchedRelPath = null;
            foreach (var fileEntry in fileCodeNoStrings)
            {
                string body = ExtractClassBodyFromStripped(fileEntry.FullCode, t.Name);
                if (body != null)
                {
                    if (classBodySb == null)
                    {
                        classBodySb = new System.Text.StringBuilder(body.Length + 256);
                        matchedRelPath = fileEntry.RelPath;
                    }
                    classBodySb.Append('\n').Append(body);
                }
            }
            string classBody = classBodySb != null ? classBodySb.ToString() : null;

            if (classBody == null)
            {
                if (hasCompatAttr)
                {
                    Console.Error.WriteLine($"  [COMPAT CONTRACT ERROR] Could not locate source class body for [CompatDomain] type '{t.Name}'.");
                    errors++;
                }
                continue;
            }

            bool hasCompatCall = classBody.Contains("ModCompat.IsEnabled(", StringComparison.Ordinal) ||
                                 classBody.Contains("ModCompat.IsYielded(", StringComparison.Ordinal) ||
                                 classBody.Contains("AiCore.IsHotEnabled(", StringComparison.Ordinal);
            foreach (string flagName in declaredFlags)
            {
                bool hasFlagRef = classBody.Contains("CompatYieldFlags." + flagName, StringComparison.Ordinal) ||
                                  classBody.Contains("HotFlag." + flagName, StringComparison.Ordinal);
                if (!hasFlagRef || !hasCompatCall)
                {
                    Console.Error.WriteLine($"  [COMPAT CONTRACT ERROR] {matchedRelPath} ({t.Name}) declares [CompatDomain(CompatYieldFlags.{flagName})] without checking ModCompat.IsEnabled/IsYielded/AiCore.IsHotEnabled for {flagName}.");
                    errors++;
                }
            }

            if (isHarmonyPatchType && hasCompatCall)
            {
                var missingReported = new HashSet<string>(StringComparer.Ordinal);
                foreach (string prefix in compatCheckPrefixes)
                {
                    bool isHotPrefix = prefix == "AiCore.IsHotEnabled(";
                    string tokenPrefix = isHotPrefix ? "HotFlag." : "CompatYieldFlags.";
                    int searchIdx = 0;
                    while ((searchIdx = classBody.IndexOf(prefix, searchIdx, StringComparison.Ordinal)) >= 0)
                    {
                        int openParen = searchIdx + prefix.Length - 1;
                        int pDepth = 1;
                        int pScan = openParen + 1;
                        while (pScan < classBody.Length && pDepth > 0)
                        {
                            char ch = classBody[pScan];
                            if (ch == '(') pDepth++;
                            else if (ch == ')') pDepth--;
                            else if (ch == ';' || ch == '{' || ch == '}') break;
                            pScan++;
                        }

                        int fScan = openParen;
                        while ((fScan = classBody.IndexOf(tokenPrefix, fScan, pScan - fScan, StringComparison.Ordinal)) >= 0)
                        {
                            int fnStart = fScan + tokenPrefix.Length;
                            int fnEnd = fnStart;
                            while (fnEnd < pScan && IsIdentChar(classBody[fnEnd]))
                                fnEnd++;
                            if (fnEnd > fnStart)
                            {
                                string usedFlag = classBody.Substring(fnStart, fnEnd - fnStart);
                                if ((!isHotPrefix || compatFlagNames.Contains(usedFlag)) &&
                                    !declaredFlags.Contains(usedFlag) &&
                                    missingReported.Add(usedFlag))
                                {
                                    Console.Error.WriteLine($"  [COMPAT CONTRACT ERROR] {matchedRelPath} ({t.Name}) checks {prefix}{tokenPrefix}{usedFlag}) without [CompatDomain(CompatYieldFlags.{usedFlag})].");
                                    errors++;
                                }
                            }
                            fScan = fnEnd;
                        }
                        searchIdx = openParen + 1;
                    }
                }
            }
        }

        // 5. Cross-branch Enum Drift Guard (stable_interop vs beta_interop)
        string stableDllPath = Path.Combine(workspaceDir, @"tools\bepinex\stable_interop\Assembly-CSharp.dll");
        string betaDllPath = Path.Combine(workspaceDir, @"tools\bepinex\beta_interop\Assembly-CSharp.dll");
        int checkedEnumCount = 0;
        if (File.Exists(stableDllPath) && File.Exists(betaDllPath))
        {
            var stableEnums = ReadEnumDefinitionsFromAssembly(stableDllPath);
            var betaEnums = ReadEnumDefinitionsFromAssembly(betaDllPath);

            var referencedAsmCSharpEnums = new HashSet<string>(StringComparer.Ordinal);
            using (FileStream mFs = File.OpenRead(modDll))
            using (var mPe = new PEReader(mFs))
            {
                MetadataReader mMr = mPe.GetMetadataReader();
                foreach (TypeReferenceHandle trh in mMr.TypeReferences)
                {
                    string fName = ResolveTypeReferenceFullName(mMr, trh, out string asmName);
                    if (string.Equals(asmName, "Assembly-CSharp", StringComparison.Ordinal) &&
                        stableEnums.ContainsKey(fName))
                    {
                        referencedAsmCSharpEnums.Add(fName);
                    }
                }
            }

            foreach (string enumFullName in referencedAsmCSharpEnums)
            {
                checkedEnumCount++;
                var stMembers = stableEnums[enumFullName];
                if (!betaEnums.TryGetValue(enumFullName, out var btMembers))
                    continue;

                string shortEnumName = enumFullName;
                int plusIdx = shortEnumName.LastIndexOf('+');
                if (plusIdx >= 0)
                    shortEnumName = shortEnumName.Substring(plusIdx + 1);
                int dotIdx = shortEnumName.LastIndexOf('.');
                if (dotIdx >= 0)
                    shortEnumName = shortEnumName.Substring(dotIdx + 1);

                foreach (var kv in stMembers)
                {
                    bool removed = !btMembers.TryGetValue(kv.Key, out long betaVal);
                    bool shifted = !removed && betaVal != kv.Value;
                    if (!removed && !shifted)
                        continue;

                    string needle = shortEnumName + "." + kv.Key;
                    foreach (var fileEntry in fileCodeNoStrings)
                    {
                        int hitIdx = 0;
                        while ((hitIdx = fileEntry.FullCode.IndexOf(needle, hitIdx, StringComparison.Ordinal)) >= 0)
                        {
                            bool leftOk = hitIdx == 0 || !IsIdentChar(fileEntry.FullCode[hitIdx - 1]);
                            int after = hitIdx + needle.Length;
                            bool rightOk = after >= fileEntry.FullCode.Length || !IsIdentChar(fileEntry.FullCode[after]);
                            if (leftOk && rightOk)
                            {
                                int lineNo = CountNewlinesBefore(fileEntry.FullCode, hitIdx);
                                string detail = removed ? "removed in beta" : $"value shifted stable={kv.Value} -> beta={betaVal}";
                                Console.Error.WriteLine($"  [ENUM DRIFT ERROR] {fileEntry.RelPath}:{lineNo} references '{needle}' ({detail}); use name-based matching instead.");
                                errors++;
                            }
                            hitIdx = after;
                        }
                    }
                }
            }
        }

        // 6. Static collection lifecycle enforcement ([STATIC STATE CONTRACT ERROR])
        var resetRootQueue = new Queue<string>();
        var visitedResetMethods = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fileEntry in fileCodeNoStrings)
        {
            string fc = fileEntry.FullCode;
            int rIdx = 0;
            while ((rIdx = fc.IndexOf("BattleStateRegistry.RegisterSceneReset", rIdx, StringComparison.Ordinal)) >= 0)
            {
                int semi = fc.IndexOf(';', rIdx);
                if (semi < 0)
                    break;
                int comma = fc.IndexOf(',', rIdx, semi - rIdx);
                if (comma > 0)
                {
                    int i = comma + 1;
                    while (i < semi)
                    {
                        if (IsIdentChar(fc[i]) && !(fc[i] >= '0' && fc[i] <= '9'))
                        {
                            int s = i;
                            while (i < semi && IsIdentChar(fc[i])) i++;
                            int p = i;
                            while (p < semi && char.IsWhiteSpace(fc[p])) p++;
                            if (p < semi && (fc[p] == '(' || fc[p] == ',' || fc[p] == ')'))
                            {
                                string ident = fc.Substring(s, i - s);
                                if (visitedResetMethods.Add(ident))
                                    resetRootQueue.Enqueue(ident);
                            }
                        }
                        else
                        {
                            i++;
                        }
                    }
                }
                rIdx = semi + 1;
            }
        }

        var staticMethodsByName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var fileEntry in fileCodeNoStrings)
        {
            string fullCode = fileEntry.FullCode;
            for (int pos = 0; pos < fullCode.Length; pos++)
            {
                if (fullCode[pos] != '{')
                    continue;

                int prev = pos - 1;
                while (prev >= 0 && char.IsWhiteSpace(fullCode[prev])) prev--;
                if (prev < 0 || fullCode[prev] != ')')
                    continue;

                int pDepth = 1;
                int openP = prev - 1;
                while (openP >= 0 && pDepth > 0)
                {
                    if (fullCode[openP] == ')') pDepth++;
                    else if (fullCode[openP] == '(') pDepth--;
                    openP--;
                }
                if (pDepth != 0)
                    continue;

                int nameEnd = openP;
                while (nameEnd >= 0 && char.IsWhiteSpace(fullCode[nameEnd])) nameEnd--;
                if (nameEnd < 0 || !IsIdentChar(fullCode[nameEnd]))
                    continue;
                int nameStart = nameEnd;
                while (nameStart >= 0 && IsIdentChar(fullCode[nameStart])) nameStart--;
                nameStart++;
                string mName = fullCode.Substring(nameStart, nameEnd - nameStart + 1);
                if (mName == "if" || mName == "for" || mName == "foreach" || mName == "while" || mName == "switch" || mName == "lock" || mName == "catch" || mName == "using" || mName == "fixed")
                    continue;

                int declStart = nameStart - 1;
                while (declStart >= 0 && fullCode[declStart] != ';' && fullCode[declStart] != '{' && fullCode[declStart] != '}')
                    declStart--;
                declStart++;
                if (!ContainsKeywordBefore(fullCode, declStart, nameStart, "static") ||
                    ContainsKeywordBefore(fullCode, declStart, nameStart, "=>"))
                {
                    continue;
                }

                int depth = 1;
                int scan = pos + 1;
                while (scan < fullCode.Length && depth > 0)
                {
                    char ch = fullCode[scan];
                    if (ch == '{') depth++;
                    else if (ch == '}') depth--;
                    scan++;
                }
                if (depth == 0)
                {
                    if (!staticMethodsByName.TryGetValue(mName, out List<string> bodies))
                    {
                        bodies = new List<string>(2);
                        staticMethodsByName[mName] = bodies;
                    }
                    bodies.Add(fullCode.Substring(pos, scan - pos));
                }
            }
        }

        var clearedOnReset = new HashSet<string>(StringComparer.Ordinal);
        while (resetRootQueue.Count > 0)
        {
            string mName = resetRootQueue.Dequeue();
            if (!staticMethodsByName.TryGetValue(mName, out List<string> bodies))
                continue;

            for (int bi = 0; bi < bodies.Count; bi++)
            {
                string body = bodies[bi];

                // Record every `fieldName.Clear(`
                int cPos = 0;
                while ((cPos = body.IndexOf(".Clear", cPos, StringComparison.Ordinal)) >= 0)
                {
                    int after = cPos + ".Clear".Length;
                    while (after < body.Length && char.IsWhiteSpace(body[after])) after++;
                    if (after < body.Length && body[after] == '(')
                    {
                        int idEnd = cPos - 1;
                        while (idEnd >= 0 && char.IsWhiteSpace(body[idEnd])) idEnd--;
                        if (idEnd >= 0 && IsIdentChar(body[idEnd]))
                        {
                            int idStart = idEnd;
                            while (idStart >= 0 && IsIdentChar(body[idStart])) idStart--;
                            idStart++;
                            clearedOnReset.Add(body.Substring(idStart, idEnd - idStart + 1));
                        }
                    }
                    cPos += ".Clear".Length;
                }

                // Record every `fieldName = null;`
                int nPos = 0;
                while ((nPos = body.IndexOf("null", nPos, StringComparison.Ordinal)) >= 0)
                {
                    bool leftOk = nPos == 0 || !IsIdentChar(body[nPos - 1]);
                    int afterNull = nPos + "null".Length;
                    bool rightOk = afterNull >= body.Length || !IsIdentChar(body[afterNull]);
                    if (leftOk && rightOk)
                    {
                        int eqPos = nPos - 1;
                        while (eqPos >= 0 && char.IsWhiteSpace(body[eqPos])) eqPos--;
                        if (eqPos >= 0 && body[eqPos] == '=' && (eqPos == 0 || (body[eqPos - 1] != '=' && body[eqPos - 1] != '!' && body[eqPos - 1] != '<' && body[eqPos - 1] != '>')))
                        {
                            int idEnd = eqPos - 1;
                            while (idEnd >= 0 && char.IsWhiteSpace(body[idEnd])) idEnd--;
                            if (idEnd >= 0 && IsIdentChar(body[idEnd]))
                            {
                                int idStart = idEnd;
                                while (idStart >= 0 && IsIdentChar(body[idStart])) idStart--;
                                idStart++;
                                clearedOnReset.Add(body.Substring(idStart, idEnd - idStart + 1));
                            }
                        }
                    }
                    nPos += "null".Length;
                }

                // Enqueue static helper callees `callee(`
                for (int idx = 0; idx < body.Length; idx++)
                {
                    if (body[idx] != '(')
                        continue;
                    int idEnd = idx - 1;
                    while (idEnd >= 0 && char.IsWhiteSpace(body[idEnd])) idEnd--;
                    if (idEnd >= 0 && IsIdentChar(body[idEnd]))
                    {
                        int idStart = idEnd;
                        while (idStart >= 0 && IsIdentChar(body[idStart])) idStart--;
                        idStart++;
                        string callee = body.Substring(idStart, idEnd - idStart + 1);
                        if (staticMethodsByName.ContainsKey(callee) && visitedResetMethods.Add(callee))
                            resetRootQueue.Enqueue(callee);
                    }
                }
            }
        }

        string[] staticCollectionTypes = { "Dictionary", "HashSet", "List", "Queue", "Stack" };
        foreach (var entry in fileCodeLines)
        {
            string relPath = entry.RelPath;
            if (relPath.Equals("src/EasyRed2AI/Core/BattleContracts.cs", StringComparison.OrdinalIgnoreCase) ||
                relPath.StartsWith("src/EasyRed2AI/Logic/", StringComparison.OrdinalIgnoreCase) ||
                relPath.StartsWith("src/EasyRed2AI/UI/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] cLines = entry.Lines;
            for (int li = 0; li < cLines.Length; li++)
            {
                string line = cLines[li];
                if (!ContainsKeywordBefore(line, 0, line.Length, "static"))
                    continue;

                foreach (string colType in staticCollectionTypes)
                {
                    int tPos = 0;
                    while ((tPos = line.IndexOf(colType, tPos, StringComparison.Ordinal)) >= 0)
                    {
                        bool leftOk = tPos == 0 || !IsIdentChar(line[tPos - 1]);
                        int afterType = tPos + colType.Length;
                        bool rightOk = afterType < line.Length && !IsIdentChar(line[afterType]);
                        if (!leftOk || !rightOk || !ContainsKeywordBefore(line, 0, tPos, "static"))
                        {
                            tPos = afterType;
                            continue;
                        }

                        int p = afterType;
                        while (p < line.Length && char.IsWhiteSpace(line[p])) p++;
                        if (p >= line.Length || line[p] != '<')
                        {
                            tPos = afterType;
                            continue;
                        }

                        int angleDepth = 1;
                        int scan = p + 1;
                        while (scan < line.Length && angleDepth > 0)
                        {
                            if (line[scan] == '<') angleDepth++;
                            else if (line[scan] == '>') angleDepth--;
                            scan++;
                        }
                        if (angleDepth != 0)
                        {
                            tPos = afterType;
                            continue;
                        }

                        while (scan < line.Length && char.IsWhiteSpace(line[scan])) scan++;
                        int nameStart = scan;
                        while (scan < line.Length && IsIdentChar(line[scan])) scan++;
                        if (scan <= nameStart)
                        {
                            tPos = afterType;
                            continue;
                        }

                        string fieldName = line.Substring(nameStart, scan - nameStart);
                        while (scan < line.Length && char.IsWhiteSpace(line[scan])) scan++;
                        if (scan < line.Length && line[scan] != '=' && line[scan] != ';')
                        {
                            tPos = afterType;
                            continue;
                        }

                        staticCollectionCount++;
                        bool hasPersistentAttr = false;
                        for (int prev = Math.Max(0, li - 4); prev <= li; prev++)
                        {
                            if (cLines[prev].Contains("PersistentAcrossScenes", StringComparison.Ordinal))
                            {
                                hasPersistentAttr = true;
                                break;
                            }
                        }

                        if (!hasPersistentAttr && !clearedOnReset.Contains(fieldName))
                        {
                            Console.Error.WriteLine($"  [STATIC STATE CONTRACT ERROR] {relPath}:{li + 1} static collection '{fieldName}' is neither cleared by a BattleStateRegistry.RegisterSceneReset callback nor tagged [PersistentAcrossScenes].");
                            errors++;
                        }
                        break;
                    }
                }
            }
        }

        // 7. FeatureRegistry 1:1 parity, mojibake, getter & UI slot contract ([FEATURE REGISTRY CONTRACT ERROR])
        int featureDescriptorCount = VerifyFeatureRegistryContract(workspaceDir, ref errors);

        // 8. External companion reflection contracts (ER2.ReduxMinimap >= 0.6.9)
        int externalContractCount = VerifyExternalCompanionContracts(modAsm, ref errors);

        if (errors > 0)
            return errors;

        Console.WriteLine($"  -> Verified architectural contracts: {logicFileCount} pure Logic file(s), {driverLeakCount} raw .isDriver leaks, {coopPlayerLeakCount} raw player leaks, {vehicleHealthLeakCount} raw vehicle health leaks, {regressionGuardLeakCount} regression-guard leaks, {staticCollectionCount} guarded static collections, {coopCodeCount} unique CoopProtocol event code(s), {compatDomainCount} [CompatDomain] patch(es), {checkedEnumCount} cross-branch enum(s), {featureDescriptorCount} FeatureDescriptor binding(s), {externalContractCount} external-companion contract check(s)");
        return 0;
    }

    private static int VerifyExternalCompanionContracts(Assembly modAsm, ref int errors)
    {
        const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        int checks = 0;
        int localErrors = 0;

        void CheckFields(string typeName, BindingFlags flags, params string[] fieldNames)
        {
            Type t = modAsm.GetType(typeName);
            if (t == null)
            {
                Console.Error.WriteLine($"  [EXTERNAL COMPAT CONTRACT ERROR] Missing type '{typeName}' (reflected by ER2.ReduxMinimap >= 0.6.9).");
                localErrors += fieldNames.Length;
                checks += fieldNames.Length;
                return;
            }
            foreach (string fn in fieldNames)
            {
                checks++;
                if (t.GetField(fn, flags) == null)
                {
                    Console.Error.WriteLine($"  [EXTERNAL COMPAT CONTRACT ERROR] Missing field '{typeName}.{fn}' ({((flags & BindingFlags.Static) != 0 ? "static" : "instance")}, reflected by ER2.ReduxMinimap >= 0.6.9).");
                    localErrors++;
                }
            }
        }

        void CheckStaticMethod(string typeName, string methodName, params (string TypeFullName, bool IsOut)[] expectedParams)
        {
            checks++;
            Type t = modAsm.GetType(typeName);
            if (t == null)
            {
                Console.Error.WriteLine($"  [EXTERNAL COMPAT CONTRACT ERROR] Missing type '{typeName}' for method '{methodName}' (reflected by ER2.ReduxMinimap >= 0.6.9).");
                localErrors++;
                return;
            }
            MethodInfo[] candidates = t.GetMethods(AnyStatic).Where(m => string.Equals(m.Name, methodName, StringComparison.Ordinal)).ToArray();
            if (candidates.Length == 0)
            {
                Console.Error.WriteLine($"  [EXTERNAL COMPAT CONTRACT ERROR] Missing static method '{typeName}.{methodName}' (reflected by ER2.ReduxMinimap >= 0.6.9).");
                localErrors++;
                return;
            }
            foreach (MethodInfo m in candidates)
            {
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length != expectedParams.Length)
                    continue;
                bool match = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    string actualType = ps[i].ParameterType.FullName ?? ps[i].ParameterType.Name;
                    if (!string.Equals(actualType, expectedParams[i].TypeFullName, StringComparison.Ordinal) ||
                        ps[i].IsOut != expectedParams[i].IsOut)
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                    return;
            }

            string expSig = string.Join(", ", expectedParams.Select(p => (p.IsOut ? "out " : "") + p.TypeFullName));
            string actSigs = string.Join(" | ", candidates.Select(m => "(" + string.Join(", ", m.GetParameters().Select(p => (p.IsOut ? "out " : "") + (p.ParameterType.FullName ?? p.ParameterType.Name))) + ")"));
            Console.Error.WriteLine($"  [EXTERNAL COMPAT CONTRACT ERROR] Signature mismatch on '{typeName}.{methodName}': expected ({expSig}), found {actSigs} (reflected by ER2.ReduxMinimap >= 0.6.9).");
            localErrors++;
        }

        CheckFields("EasyRed2HumanAI.VisionConfig", AnyStatic, "EnableMod", "EnableRadioMapHqOverlay");
        CheckFields("EasyRed2HumanAI.VeteranAndTacticsPatches", AnyStatic,
            "_hqNetSide0", "_hqNetSide1",
            "HqColArtyZone", "HqColSmokeZone", "HqColDangerZone", "HqColPlayerHighlight");
        CheckFields("EasyRed2HumanAI.Logic.HqMapNetSnapshot", AnyInstance,
            "SideIdx", "HasData", "Squads", "SquadCount", "Zones", "ZoneCount");
        CheckFields("EasyRed2HumanAI.Logic.HqMapNetSquadEntry", AnyInstance,
            "X", "Z", "TargetX", "TargetZ", "Role", "Callsign",
            "HasWaypoint", "WaypointX", "WaypointZ");
        CheckFields("EasyRed2HumanAI.Logic.HqMapZoneEntry", AnyInstance,
            "X", "Z", "Radius", "Kind");

        CheckStaticMethod("EasyRed2HumanAI.VeteranAndTacticsPatches", "ResolveKnownLocalPlayerSideIndex",
            ("Soldier", false), ("Squad", false), ("System.Boolean", false), ("System.String&", true));
        CheckStaticMethod("EasyRed2HumanAI.VeteranAndTacticsPatches", "ResolveLocalPlayerHqMapLinkMode",
            ("Soldier", false), ("Squad", false), ("System.String", false), ("System.String&", true));
        CheckStaticMethod("EasyRed2HumanAI.VeteranAndTacticsPatches", "GetHqRoleColor",
            ("EasyRed2HumanAI.Logic.HqMapNetRoleCode", false));
        CheckStaticMethod("EasyRed2HumanAI.VeteranAndTacticsPatches", "GetHqRoleBadge",
            ("EasyRed2HumanAI.Logic.HqMapNetRoleCode", false));
        CheckStaticMethod("EasyRed2HumanAI.AiCore", "TryResolveSquadActiveFlankWaypoint",
            ("Squad", false), ("System.Single", false), ("UnityEngine.Vector3&", true), ("UnityEngine.Vector3&", true));
        CheckStaticMethod("EasyRed2HumanAI.AiCore", "get_FastTime");
        CheckStaticMethod("EasyRed2HumanAI.AiCore", "FormatSquadPhoneticCallsign",
            ("Squad", false));
        CheckStaticMethod("EasyRed2HumanAI.Logic.CommandAndHqPolicy", "CleanHqCallsign",
            ("System.String", false));

        errors += localErrors;
        return checks;
    }

    private static int VerifyFeatureRegistryContract(string workspaceDir, ref int errors)
    {
        string fdPath = Path.Combine(workspaceDir, @"src\EasyRed2AI\Core\FeatureDescriptor.cs");
        string vcPath = Path.Combine(workspaceDir, @"src\EasyRed2AI\Core\VisionConfig.cs");
        if (!File.Exists(fdPath) || !File.Exists(vcPath))
        {
            Console.Error.WriteLine("  [FEATURE REGISTRY CONTRACT ERROR] Missing Core/FeatureDescriptor.cs or Core/VisionConfig.cs.");
            errors++;
            return 0;
        }

        string fdRaw = File.ReadAllText(fdPath, System.Text.Encoding.UTF8);
        string vcRaw = File.ReadAllText(vcPath, System.Text.Encoding.UTF8);

        string[] mojibakeSeqs = { "\u00e2\u20ac", "\u00c3\u00a2", "\u00c2\u00a0" };
        foreach (string seq in mojibakeSeqs)
        {
            int mIdx = fdRaw.IndexOf(seq, StringComparison.Ordinal);
            if (mIdx >= 0)
            {
                int lineNo = CountNewlinesBefore(fdRaw, mIdx);
                Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] Core/FeatureDescriptor.cs:{lineNo} contains UTF-8/CP1252 mojibake sequence.");
                errors++;
            }
        }

        int secCount = 0;
        int secAnchor = fdRaw.IndexOf("FeatureSectionDescriptor[] Sections", StringComparison.Ordinal);
        if (secAnchor >= 0)
        {
            int secSemi = fdRaw.IndexOf("};", secAnchor, StringComparison.Ordinal);
            if (secSemi > secAnchor)
            {
                int sp = secAnchor;
                while ((sp = fdRaw.IndexOf("new FeatureSectionDescriptor(", sp, secSemi - sp, StringComparison.Ordinal)) >= 0)
                {
                    secCount++;
                    sp += "new FeatureSectionDescriptor(".Length;
                }
            }
        }
        if (secCount <= 0)
        {
            Console.Error.WriteLine("  [FEATURE REGISTRY CONTRACT ERROR] FeatureRegistry.Sections count is 0.");
            errors++;
        }

        int allAnchor = fdRaw.IndexOf("FeatureDescriptor[] All", StringComparison.Ordinal);
        int allBraceStart = allAnchor >= 0 ? fdRaw.IndexOf('{', allAnchor) : -1;
        int allBraceEnd = -1;
        if (allBraceStart >= 0)
        {
            int depth = 1;
            int scan = allBraceStart + 1;
            bool inLineCmt = false, inBlkCmt = false, inStr = false, esc = false;
            while (scan < fdRaw.Length && depth > 0)
            {
                char c = fdRaw[scan];
                char nx = scan + 1 < fdRaw.Length ? fdRaw[scan + 1] : '\0';
                if (inLineCmt) { if (c == '\n') inLineCmt = false; scan++; continue; }
                if (inBlkCmt) { if (c == '*' && nx == '/') { inBlkCmt = false; scan += 2; continue; } scan++; continue; }
                if (inStr)
                {
                    if (esc) esc = false;
                    else if (c == '\\') esc = true;
                    else if (c == '"') inStr = false;
                    scan++;
                    continue;
                }
                if (c == '/' && nx == '/') { inLineCmt = true; scan += 2; continue; }
                if (c == '/' && nx == '*') { inBlkCmt = true; scan += 2; continue; }
                if (c == '"') { inStr = true; scan++; continue; }
                if (c == '{') depth++;
                else if (c == '}') depth--;
                if (depth == 0) { allBraceEnd = scan; break; }
                scan++;
            }
        }

        if (allBraceStart < 0 || allBraceEnd <= allBraceStart)
        {
            Console.Error.WriteLine("  [FEATURE REGISTRY CONTRACT ERROR] Could not locate FeatureRegistry.All initializer block.");
            errors++;
            return 0;
        }

        var boundFields = new HashSet<string>(StringComparer.Ordinal);
        var seenConfigKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenUiSlots = new HashSet<string>(StringComparer.Ordinal);
        var customCycleKeys = new HashSet<string>(StringComparer.Ordinal);
        int descriptorCount = 0;
        string[] entryKinds = { "Bool", "Float", "Int", "Str", "Key" };

        int pos = allBraceStart + 1;
        bool topLineCmt = false, topBlkCmt = false;
        while (pos < allBraceEnd)
        {
            char c = fdRaw[pos];
            char nx = pos + 1 < allBraceEnd ? fdRaw[pos + 1] : '\0';
            if (topLineCmt) { if (c == '\n') topLineCmt = false; pos++; continue; }
            if (topBlkCmt) { if (c == '*' && nx == '/') { topBlkCmt = false; pos += 2; continue; } pos++; continue; }
            if (c == '/' && nx == '/') { topLineCmt = true; pos += 2; continue; }
            if (c == '/' && nx == '*') { topBlkCmt = true; pos += 2; continue; }

            string matchedKind = null;
            if (pos == 0 || !IsIdentChar(fdRaw[pos - 1]))
            {
                foreach (string ek in entryKinds)
                {
                    if (pos + ek.Length < allBraceEnd &&
                        string.CompareOrdinal(fdRaw, pos, ek, 0, ek.Length) == 0 &&
                        !IsIdentChar(fdRaw[pos + ek.Length]))
                    {
                        int p = pos + ek.Length;
                        while (p < allBraceEnd && char.IsWhiteSpace(fdRaw[p])) p++;
                        if (p < allBraceEnd && fdRaw[p] == '(')
                        {
                            matchedKind = ek;
                            break;
                        }
                    }
                }
            }

            if (matchedKind == null)
            {
                pos++;
                continue;
            }

            int openP = fdRaw.IndexOf('(', pos);
            int pDepth = 1;
            int scan = openP + 1;
            bool inStr = false, inChar = false, esc = false;
            var callNoStrSb = new System.Text.StringBuilder(256);
            var strLiterals = new List<string>(4);
            var curStrSb = new System.Text.StringBuilder(128);

            while (scan < allBraceEnd && pDepth > 0)
            {
                char ch = fdRaw[scan];
                if (inStr)
                {
                    if (esc)
                    {
                        curStrSb.Append(ch);
                        esc = false;
                    }
                    else if (ch == '\\')
                    {
                        esc = true;
                    }
                    else if (ch == '"')
                    {
                        inStr = false;
                        strLiterals.Add(curStrSb.ToString());
                        curStrSb.Clear();
                        callNoStrSb.Append("\"\"");
                    }
                    else
                    {
                        curStrSb.Append(ch);
                    }
                    scan++;
                    continue;
                }
                if (inChar)
                {
                    if (esc) esc = false;
                    else if (ch == '\\') esc = true;
                    else if (ch == '\'') inChar = false;
                    callNoStrSb.Append(' ');
                    scan++;
                    continue;
                }
                if (ch == '"')
                {
                    inStr = true;
                    scan++;
                    continue;
                }
                if (ch == '\'')
                {
                    inChar = true;
                    callNoStrSb.Append('\'');
                    scan++;
                    continue;
                }
                if (ch == '(') pDepth++;
                else if (ch == ')') pDepth--;
                if (pDepth > 0)
                    callNoStrSb.Append(ch);
                scan++;
            }

            int entryLine = CountNewlinesBefore(fdRaw, pos);
            descriptorCount++;
            pos = scan;

            string callNoStr = callNoStrSb.ToString();
            if (strLiterals.Count < 2)
            {
                Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] Core/FeatureDescriptor.cs:{entryLine} {matchedKind}(...) entry missing section/key string literals.");
                errors++;
                continue;
            }

            string cfgSection = strLiterals[0];
            string cfgKey = strLiterals[1];
            if (!seenConfigKeys.Add(cfgSection + "\0" + cfgKey))
            {
                Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] Core/FeatureDescriptor.cs:{entryLine} duplicate config key '{cfgSection}.{cfgKey}'.");
                errors++;
            }

            string setterField = ExtractVisionConfigFieldAccess(callNoStr, "=>", allowAssign: true);
            if (string.IsNullOrEmpty(setterField))
            {
                Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] Core/FeatureDescriptor.cs:{entryLine} '{cfgKey}' missing VisionConfig.<Field> = e setter.");
                errors++;
            }
            else if (!boundFields.Add(setterField))
            {
                Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] Core/FeatureDescriptor.cs:{entryLine} duplicate setter target VisionConfig.{setterField}.");
                errors++;
            }

            if (matchedKind == "Bool")
            {
                bool needsGetter =
                    ContainsNamedArg(callNoStr, "uiWidget", "FeatureUiWidget.Toggle") ||
                    ContainsNamedArgPrefix(callNoStr, "compatFlag") ||
                    ContainsNamedArg(callNoStr, "isVanillaPvpEntry", "true");
                if (needsGetter)
                {
                    string getterField = ExtractVisionConfigGetterField(callNoStr);
                    if (string.IsNullOrEmpty(getterField) || !string.Equals(getterField, setterField, StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] Core/FeatureDescriptor.cs:{entryLine} '{cfgKey}' getter '() => VisionConfig.{getterField ?? "<missing>"}' does not match setter '{setterField}'.");
                        errors++;
                    }
                }
            }

            if (TryExtractNamedArgIdent(callNoStr, "uiWidget", out string uiWidgetVal) &&
                !string.Equals(uiWidgetVal, "FeatureUiWidget.None", StringComparison.Ordinal))
            {
                if (!TryExtractNamedArgInt(callNoStr, "sectionId", out int secId) || secId < 0 || secId >= secCount)
                {
                    Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] Core/FeatureDescriptor.cs:{entryLine} '{cfgKey}' has invalid sectionId for {uiWidgetVal}.");
                    errors++;
                }
                else if (!TryExtractNamedArgInt(callNoStr, "uiOrder", out int uiOrd))
                {
                    Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] Core/FeatureDescriptor.cs:{entryLine} '{cfgKey}' with {uiWidgetVal} is missing uiOrder.");
                    errors++;
                }
                else if (!seenUiSlots.Add(secId + ":" + uiOrd))
                {
                    Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] Core/FeatureDescriptor.cs:{entryLine} '{cfgKey}' collides on F6 UI slot (sectionId={secId}, uiOrder={uiOrd}).");
                    errors++;
                }

                if (string.Equals(uiWidgetVal, "FeatureUiWidget.CustomCycle", StringComparison.Ordinal))
                    customCycleKeys.Add(cfgKey);
            }
        }

        var vcFields = new HashSet<string>(StringComparer.Ordinal);
        string[] vcLines = vcRaw.Split('\n');
        bool vcInBlk = false, vcInVerb = false;
        for (int li = 0; li < vcLines.Length; li++)
        {
            string line = StripCSharpCommentsAndStrings(vcLines[li], ref vcInBlk, ref vcInVerb);
            int ceIdx = line.IndexOf("ConfigEntry<", StringComparison.Ordinal);
            if (ceIdx < 0 || !ContainsKeywordBefore(line, 0, ceIdx, "public") || !ContainsKeywordBefore(line, 0, ceIdx, "static"))
                continue;

            int gt = line.IndexOf('>', ceIdx + "ConfigEntry<".Length);
            if (gt < 0)
                continue;

            int p = gt + 1;
            while (p < line.Length && char.IsWhiteSpace(line[p])) p++;
            int fStart = p;
            while (p < line.Length && IsIdentChar(line[p])) p++;
            if (p <= fStart)
                continue;

            string fName = line.Substring(fStart, p - fStart);
            while (p < line.Length && char.IsWhiteSpace(line[p])) p++;
            if (p < line.Length && line[p] == ';')
                vcFields.Add(fName);
        }

        foreach (string vf in vcFields)
        {
            if (!boundFields.Contains(vf))
            {
                Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] VisionConfig.{vf} is not bound in FeatureRegistry.All.");
                errors++;
            }
        }
        foreach (string bf in boundFields)
        {
            if (!vcFields.Contains(bf))
            {
                Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] FeatureRegistry.All references unknown VisionConfig field '{bf}'.");
                errors++;
            }
        }

        if (descriptorCount <= 0 || descriptorCount != boundFields.Count)
        {
            Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] Descriptor count ({descriptorCount}) does not match unique bound field count ({boundFields.Count}).");
            errors++;
        }

        // Enforce 1:1 parity between FeatureUiWidget.CustomCycle descriptors and ConfigMenuAndHud.DrawCustomFeatureRow cases
        string uiPath = Path.Combine(workspaceDir, @"src\EasyRed2AI\UI\ConfigMenuAndHud.cs");
        if (!File.Exists(uiPath))
        {
            Console.Error.WriteLine("  [FEATURE REGISTRY CONTRACT ERROR] Missing UI/ConfigMenuAndHud.cs for CustomCycle parity check.");
            errors++;
        }
        else
        {
            string uiRaw = File.ReadAllText(uiPath, System.Text.Encoding.UTF8);
            var handledCycleKeys = new HashSet<string>(StringComparer.Ordinal);
            int fnSig = uiRaw.IndexOf("private static void DrawCustomFeatureRow(", StringComparison.Ordinal);
            int bodyOpen = fnSig >= 0 ? uiRaw.IndexOf('{', fnSig) : -1;
            int bodyEnd = -1;
            if (bodyOpen >= 0)
            {
                int depth = 1;
                int scan = bodyOpen + 1;
                bool inLine = false, inBlk = false, inStr = false, inVerb = false, inChar = false, esc = false;
                while (scan < uiRaw.Length && depth > 0)
                {
                    char c = uiRaw[scan];
                    char nx = scan + 1 < uiRaw.Length ? uiRaw[scan + 1] : '\0';
                    if (inLine) { if (c == '\n') inLine = false; scan++; continue; }
                    if (inBlk) { if (c == '*' && nx == '/') { inBlk = false; scan += 2; continue; } scan++; continue; }
                    if (inVerb) { if (c == '"') { if (nx == '"') { scan += 2; continue; } inVerb = false; } scan++; continue; }
                    if (inStr) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') inStr = false; scan++; continue; }
                    if (inChar) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '\'') inChar = false; scan++; continue; }
                    if (c == '/' && nx == '/') { inLine = true; scan += 2; continue; }
                    if (c == '/' && nx == '*') { inBlk = true; scan += 2; continue; }
                    if (c == '@' && nx == '"') { inVerb = true; scan += 2; continue; }
                    if (c == '"') { inStr = true; scan++; continue; }
                    if (c == '\'') { inChar = true; scan++; continue; }
                    if (c == '{') depth++;
                    else if (c == '}') { depth--; if (depth == 0) { bodyEnd = scan; break; } }
                    scan++;
                }
            }

            if (bodyOpen < 0 || bodyEnd <= bodyOpen)
            {
                Console.Error.WriteLine("  [FEATURE REGISTRY CONTRACT ERROR] Could not locate UI/ConfigMenuAndHud.cs::DrawCustomFeatureRow body.");
                errors++;
            }
            else
            {
                int k = bodyOpen + 1;
                bool inLine = false, inBlk = false, inStr = false, inVerb = false, inChar = false, esc = false;
                while (k < bodyEnd)
                {
                    char c = uiRaw[k];
                    char nx = k + 1 < bodyEnd ? uiRaw[k + 1] : '\0';
                    if (inLine) { if (c == '\n') inLine = false; k++; continue; }
                    if (inBlk) { if (c == '*' && nx == '/') { inBlk = false; k += 2; continue; } k++; continue; }
                    if (inVerb) { if (c == '"') { if (nx == '"') { k += 2; continue; } inVerb = false; } k++; continue; }
                    if (inStr) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') inStr = false; k++; continue; }
                    if (inChar) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '\'') inChar = false; k++; continue; }
                    if (c == '/' && nx == '/') { inLine = true; k += 2; continue; }
                    if (c == '/' && nx == '*') { inBlk = true; k += 2; continue; }
                    if (c == '@' && nx == '"') { inVerb = true; k += 2; continue; }
                    if (c == '"') { inStr = true; k++; continue; }
                    if (c == '\'') { inChar = true; k++; continue; }

                    if (k + 4 < bodyEnd &&
                        (k == bodyOpen + 1 || !IsIdentChar(uiRaw[k - 1])) &&
                        string.CompareOrdinal(uiRaw, k, "case", 0, 4) == 0 &&
                        !IsIdentChar(uiRaw[k + 4]))
                    {
                        int p = k + 4;
                        while (p < bodyEnd && char.IsWhiteSpace(uiRaw[p])) p++;
                        if (p < bodyEnd && uiRaw[p] == '"')
                        {
                            p++;
                            int sStart = p;
                            bool sEsc = false;
                            while (p < bodyEnd)
                            {
                                char sc = uiRaw[p];
                                if (sEsc) sEsc = false;
                                else if (sc == '\\') sEsc = true;
                                else if (sc == '"') break;
                                p++;
                            }
                            if (p < bodyEnd && uiRaw[p] == '"')
                            {
                                string caseKey = uiRaw.Substring(sStart, p - sStart);
                                int colonCheck = p + 1;
                                while (colonCheck < bodyEnd && char.IsWhiteSpace(uiRaw[colonCheck])) colonCheck++;
                                if (colonCheck < bodyEnd && uiRaw[colonCheck] == ':' && !string.IsNullOrEmpty(caseKey))
                                    handledCycleKeys.Add(caseKey);
                                k = colonCheck + 1;
                                continue;
                            }
                        }
                    }

                    k++;
                }

                if (handledCycleKeys.Count == 0)
                {
                    Console.Error.WriteLine("  [FEATURE REGISTRY CONTRACT ERROR] UI/ConfigMenuAndHud.cs::DrawCustomFeatureRow declared zero case handlers.");
                    errors++;
                }
                else
                {
                    foreach (string ck in customCycleKeys)
                    {
                        if (!handledCycleKeys.Contains(ck))
                        {
                            Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] FeatureUiWidget.CustomCycle '{ck}' is missing a 'case \"{ck}\":' handler in UI/ConfigMenuAndHud.cs::DrawCustomFeatureRow.");
                            errors++;
                        }
                    }
                    foreach (string hk in handledCycleKeys)
                    {
                        if (!customCycleKeys.Contains(hk))
                        {
                            Console.Error.WriteLine($"  [FEATURE REGISTRY CONTRACT ERROR] UI/ConfigMenuAndHud.cs::DrawCustomFeatureRow handles orphaned case '{hk}' not registered as FeatureUiWidget.CustomCycle in Core/FeatureDescriptor.cs.");
                            errors++;
                        }
                    }
                }
            }
        }

        return descriptorCount;
    }

    private static string ExtractVisionConfigFieldAccess(string text, string arrowToken, bool allowAssign)
    {
        int idx = 0;
        while ((idx = text.IndexOf("VisionConfig.", idx, StringComparison.Ordinal)) >= 0)
        {
            int fStart = idx + "VisionConfig.".Length;
            int fEnd = fStart;
            while (fEnd < text.Length && IsIdentChar(text[fEnd])) fEnd++;
            if (fEnd > fStart)
            {
                int after = fEnd;
                while (after < text.Length && char.IsWhiteSpace(text[after])) after++;
                bool isAssign = after < text.Length && text[after] == '=' && (after + 1 >= text.Length || text[after + 1] != '=');
                if (allowAssign == isAssign)
                    return text.Substring(fStart, fEnd - fStart);
            }
            idx = fEnd;
        }
        return null;
    }

    private static string ExtractVisionConfigGetterField(string text)
    {
        int idx = 0;
        while ((idx = text.IndexOf("()", idx, StringComparison.Ordinal)) >= 0)
        {
            int p = idx + 2;
            while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
            if (p + 1 < text.Length && text[p] == '=' && text[p + 1] == '>')
            {
                p += 2;
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                if (p + "VisionConfig.".Length <= text.Length &&
                    string.CompareOrdinal(text, p, "VisionConfig.", 0, "VisionConfig.".Length) == 0)
                {
                    int fStart = p + "VisionConfig.".Length;
                    int fEnd = fStart;
                    while (fEnd < text.Length && IsIdentChar(text[fEnd])) fEnd++;
                    if (fEnd > fStart)
                        return text.Substring(fStart, fEnd - fStart);
                }
            }
            idx += 2;
        }
        return null;
    }

    private static bool ContainsNamedArgPrefix(string text, string argName)
    {
        int idx = 0;
        while ((idx = text.IndexOf(argName, idx, StringComparison.Ordinal)) >= 0)
        {
            bool leftOk = idx == 0 || !IsIdentChar(text[idx - 1]);
            int p = idx + argName.Length;
            while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
            if (leftOk && p < text.Length && text[p] == ':')
                return true;
            idx += argName.Length;
        }
        return false;
    }

    private static bool ContainsNamedArg(string text, string argName, string expectedVal)
    {
        return TryExtractNamedArgIdent(text, argName, out string val) &&
               string.Equals(val, expectedVal, StringComparison.Ordinal);
    }

    private static bool TryExtractNamedArgIdent(string text, string argName, out string value)
    {
        value = null;
        int idx = 0;
        while ((idx = text.IndexOf(argName, idx, StringComparison.Ordinal)) >= 0)
        {
            bool leftOk = idx == 0 || !IsIdentChar(text[idx - 1]);
            int p = idx + argName.Length;
            while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
            if (leftOk && p < text.Length && text[p] == ':')
            {
                p++;
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                int vStart = p;
                while (p < text.Length && (IsIdentChar(text[p]) || text[p] == '.')) p++;
                if (p > vStart)
                {
                    value = text.Substring(vStart, p - vStart);
                    return true;
                }
            }
            idx += argName.Length;
        }
        return false;
    }

    private static bool TryExtractNamedArgInt(string text, string argName, out int value)
    {
        value = 0;
        int idx = 0;
        while ((idx = text.IndexOf(argName, idx, StringComparison.Ordinal)) >= 0)
        {
            bool leftOk = idx == 0 || !IsIdentChar(text[idx - 1]);
            int p = idx + argName.Length;
            while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
            if (leftOk && p < text.Length && text[p] == ':')
            {
                p++;
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                int vStart = p;
                if (p < text.Length && text[p] == '-') p++;
                while (p < text.Length && char.IsDigit(text[p])) p++;
                if (p > vStart && int.TryParse(text.Substring(vStart, p - vStart), out value))
                    return true;
            }
            idx += argName.Length;
        }
        return false;
    }

    private static string ResolveTypeReferenceFullName(MetadataReader reader, TypeReferenceHandle handle, out string asmName)
    {
        var parts = new Stack<string>();
        TypeReference tr = reader.GetTypeReference(handle);
        parts.Push(reader.GetString(tr.Name));
        string ns = reader.GetString(tr.Namespace);
        EntityHandle scope = tr.ResolutionScope;

        while (scope.Kind == HandleKind.TypeReference)
        {
            TypeReference parentTr = reader.GetTypeReference((TypeReferenceHandle)scope);
            parts.Push(reader.GetString(parentTr.Name));
            ns = reader.GetString(parentTr.Namespace);
            scope = parentTr.ResolutionScope;
        }

        asmName = "";
        if (scope.Kind == HandleKind.AssemblyReference)
        {
            AssemblyReference asmRef = reader.GetAssemblyReference((AssemblyReferenceHandle)scope);
            asmName = reader.GetString(asmRef.Name);
        }

        string joined = string.Join("+", parts);
        return string.IsNullOrEmpty(ns) ? joined : ns + "." + joined;
    }

    private static Dictionary<string, Dictionary<string, long>> ReadEnumDefinitionsFromAssembly(string dllPath)
    {
        var result = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);
        using FileStream fs = File.OpenRead(dllPath);
        using var pe = new PEReader(fs);
        MetadataReader mr = pe.GetMetadataReader();

        foreach (TypeDefinitionHandle tdh in mr.TypeDefinitions)
        {
            TypeDefinition td = mr.GetTypeDefinition(tdh);
            if (td.BaseType.Kind != HandleKind.TypeReference)
                continue;

            string baseName = ResolveTypeReferenceFullName(mr, (TypeReferenceHandle)td.BaseType, out _);
            if (!string.Equals(baseName, "System.Enum", StringComparison.Ordinal))
                continue;

            string fullName = BuildTypeDefFullName(mr, td);
            var members = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (FieldDefinitionHandle fdh in td.GetFields())
            {
                FieldDefinition fd = mr.GetFieldDefinition(fdh);
                if ((fd.Attributes & (FieldAttributes.Static | FieldAttributes.Literal)) != (FieldAttributes.Static | FieldAttributes.Literal))
                    continue;

                ConstantHandle ch = fd.GetDefaultValue();
                if (ch.IsNil)
                    continue;

                Constant c = mr.GetConstant(ch);
                BlobReader br = mr.GetBlobReader(c.Value);
                long val = c.TypeCode switch
                {
                    ConstantTypeCode.SByte => br.ReadSByte(),
                    ConstantTypeCode.Byte => br.ReadByte(),
                    ConstantTypeCode.Int16 => br.ReadInt16(),
                    ConstantTypeCode.UInt16 => br.ReadUInt16(),
                    ConstantTypeCode.Int32 => br.ReadInt32(),
                    ConstantTypeCode.UInt32 => br.ReadUInt32(),
                    ConstantTypeCode.Int64 => br.ReadInt64(),
                    ConstantTypeCode.UInt64 => unchecked((long)br.ReadUInt64()),
                    _ => 0L
                };
                members[mr.GetString(fd.Name)] = val;
            }
            if (members.Count > 0)
                result[fullName] = members;
        }
        return result;
    }

    private sealed class GenericParamMarker
    {
        public bool IsMethod { get; }
        public int Index { get; }
        public GenericParamMarker(bool isMethod, int index) { IsMethod = isMethod; Index = index; }
    }

    private sealed class SigTypeContext
    {
        public Type[] TypeArgs { get; }
        public Type[] MethodArgs { get; }
        public SigTypeContext(Type[] typeArgs, Type[] methodArgs) { TypeArgs = typeArgs; MethodArgs = methodArgs; }
    }

    private sealed class MetadataTypeRefProvider : ISignatureTypeProvider<object, SigTypeContext>
    {
        private readonly Dictionary<string, Assembly> _interopByName;
        private readonly Dictionary<string, Assembly> _allByName;
        private readonly HashSet<string> _unresolvedTypes;

        public MetadataTypeRefProvider(
            Dictionary<string, Assembly> interopByName,
            Dictionary<string, Assembly> allByName,
            HashSet<string> unresolvedTypes)
        {
            _interopByName = interopByName;
            _allByName = allByName;
            _unresolvedTypes = unresolvedTypes;
        }

        public object GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
        {
            PrimitiveTypeCode.Void => typeof(void),
            PrimitiveTypeCode.Boolean => typeof(bool),
            PrimitiveTypeCode.Char => typeof(char),
            PrimitiveTypeCode.SByte => typeof(sbyte),
            PrimitiveTypeCode.Byte => typeof(byte),
            PrimitiveTypeCode.Int16 => typeof(short),
            PrimitiveTypeCode.UInt16 => typeof(ushort),
            PrimitiveTypeCode.Int32 => typeof(int),
            PrimitiveTypeCode.UInt32 => typeof(uint),
            PrimitiveTypeCode.Int64 => typeof(long),
            PrimitiveTypeCode.UInt64 => typeof(ulong),
            PrimitiveTypeCode.Single => typeof(float),
            PrimitiveTypeCode.Double => typeof(double),
            PrimitiveTypeCode.String => typeof(string),
            PrimitiveTypeCode.IntPtr => typeof(IntPtr),
            PrimitiveTypeCode.UIntPtr => typeof(UIntPtr),
            PrimitiveTypeCode.Object => typeof(object),
            PrimitiveTypeCode.TypedReference => typeof(TypedReference),
            _ => null
        };

        public object GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            TypeDefinition td = reader.GetTypeDefinition(handle);
            string fullName = BuildTypeDefFullName(reader, td);
            foreach (Assembly a in _allByName.Values)
            {
                Type t = a.GetType(fullName, throwOnError: false);
                if (t != null)
                    return t;
            }
            return null;
        }

        public object GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            return ResolveTypeReference(reader, handle, _interopByName, _allByName, out bool isInterop, out string fullName, out string asmName)
                ?? (isInterop ? RecordMissing(fullName, asmName) : null);
        }

        private object RecordMissing(string fullName, string asmName)
        {
            _unresolvedTypes.Add($"{asmName}!{fullName}");
            return null;
        }

        public object GetTypeFromSpecification(MetadataReader reader, SigTypeContext genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
        {
            TypeSpecification ts = reader.GetTypeSpecification(handle);
            return ts.DecodeSignature(this, genericContext);
        }

        public object GetSZArrayType(object elementType) => elementType is Type t ? t.MakeArrayType() : null;

        public object GetArrayType(object elementType, ArrayShape shape) => elementType is Type t ? t.MakeArrayType(shape.Rank) : null;

        public object GetByReferenceType(object elementType) => elementType is Type t ? t.MakeByRefType() : null;

        public object GetPointerType(object elementType) => elementType is Type t ? t.MakePointerType() : null;

        public object GetPinnedType(object elementType) => elementType;

        public object GetModifiedType(object modifier, object unmodifiedType, bool isRequired) => unmodifiedType;

        public object GetFunctionPointerType(MethodSignature<object> signature) => typeof(IntPtr);

        public object GetGenericInstantiation(object genericType, ImmutableArray<object> typeArguments)
        {
            if (!(genericType is Type gt))
                return null;
            var args = new Type[typeArguments.Length];
            for (int i = 0; i < typeArguments.Length; i++)
            {
                if (!(typeArguments[i] is Type argT))
                    return null;
                args[i] = argT;
            }
            try { return gt.MakeGenericType(args); }
            catch { return null; }
        }

        public object GetGenericTypeParameter(SigTypeContext genericContext, int index)
        {
            if (genericContext?.TypeArgs != null && index < genericContext.TypeArgs.Length)
                return genericContext.TypeArgs[index];
            return new GenericParamMarker(false, index);
        }

        public object GetGenericMethodParameter(SigTypeContext genericContext, int index)
        {
            if (genericContext?.MethodArgs != null && index < genericContext.MethodArgs.Length)
                return genericContext.MethodArgs[index];
            return new GenericParamMarker(true, index);
        }
    }

    private static string BuildTypeDefFullName(MetadataReader reader, TypeDefinition td)
    {
        var names = new Stack<string>();
        names.Push(reader.GetString(td.Name));
        string ns = reader.GetString(td.Namespace);
        TypeDefinitionHandle decl = td.GetDeclaringType();
        while (!decl.IsNil)
        {
            TypeDefinition d = reader.GetTypeDefinition(decl);
            names.Push(reader.GetString(d.Name));
            ns = reader.GetString(d.Namespace);
            decl = d.GetDeclaringType();
        }
        string joined = string.Join("+", names);
        return string.IsNullOrEmpty(ns) ? joined : ns + "." + joined;
    }

    private static Type ResolveTypeReference(
        MetadataReader reader,
        TypeReferenceHandle handle,
        Dictionary<string, Assembly> interopByName,
        Dictionary<string, Assembly> allByName,
        out bool isInterop,
        out string fullName,
        out string asmName)
    {
        var parts = new Stack<string>();
        TypeReference tr = reader.GetTypeReference(handle);
        parts.Push(reader.GetString(tr.Name));
        string ns = reader.GetString(tr.Namespace);
        EntityHandle scope = tr.ResolutionScope;

        while (scope.Kind == HandleKind.TypeReference)
        {
            TypeReference parentTr = reader.GetTypeReference((TypeReferenceHandle)scope);
            parts.Push(reader.GetString(parentTr.Name));
            ns = reader.GetString(parentTr.Namespace);
            scope = parentTr.ResolutionScope;
        }

        string joined = string.Join("+", parts);
        fullName = string.IsNullOrEmpty(ns) ? joined : ns + "." + joined;
        asmName = "";
        isInterop = false;

        if (scope.Kind == HandleKind.AssemblyReference)
        {
            AssemblyReference asmRef = reader.GetAssemblyReference((AssemblyReferenceHandle)scope);
            asmName = reader.GetString(asmRef.Name);
            if (interopByName.TryGetValue(asmName, out Assembly interopAsm))
            {
                isInterop = true;
                return interopAsm.GetType(fullName, throwOnError: false);
            }
            if (allByName.TryGetValue(asmName, out Assembly otherAsm))
                return otherAsm.GetType(fullName, throwOnError: false);
        }

        return null;
    }

    private static bool MetadataTypeMatches(Type actual, object expected)
    {
        if (expected == null)
            return true;
        if (expected is GenericParamMarker gm)
            return actual.IsGenericParameter &&
                   ((gm.IsMethod && actual.DeclaringMethod != null) || (!gm.IsMethod && actual.DeclaringMethod == null)) &&
                   actual.GenericParameterPosition == gm.Index;

        if (!(expected is Type expType))
            return true;
        if (actual == expType)
            return true;
        if (actual.IsByRef && expType.IsByRef)
            return MetadataTypeMatches(actual.GetElementType(), expType.GetElementType());
        if (actual.IsArray && expType.IsArray)
            return actual.GetArrayRank() == expType.GetArrayRank() && MetadataTypeMatches(actual.GetElementType(), expType.GetElementType());
        if (actual.IsGenericType && expType.IsGenericType)
        {
            if (actual.GetGenericTypeDefinition() != expType.GetGenericTypeDefinition())
                return false;
            Type[] aArgs = actual.GetGenericArguments();
            Type[] eArgs = expType.GetGenericArguments();
            if (aArgs.Length != eArgs.Length)
                return false;
            for (int i = 0; i < aArgs.Length; i++)
            {
                if (!MetadataTypeMatches(aArgs[i], eArgs[i]))
                    return false;
            }
            return true;
        }
        return string.Equals(actual.FullName, expType.FullName, StringComparison.Ordinal);
    }

    private static IEnumerable<Type> EnumerateTypeHierarchy(Type t)
    {
        var seen = new HashSet<Type>();
        for (Type cur = t; cur != null; cur = cur.BaseType)
        {
            if (seen.Add(cur))
                yield return cur;
        }
        foreach (Type iface in t.GetInterfaces())
        {
            if (seen.Add(iface))
                yield return iface;
        }
    }

    private static int VerifyMetadataReferences(string modDll, string interopDir, string coreDir, string dotnetDir, string interopLabel)
    {
        var interopByName = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        var allByName = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
        {
            string an = a.GetName().Name;
            if (!string.IsNullOrEmpty(an))
                allByName[an] = a;
        }

        foreach (string dllPath in Directory.GetFiles(interopDir, "*.dll"))
        {
            string an = Path.GetFileNameWithoutExtension(dllPath);
            try
            {
                Assembly a = Assembly.LoadFrom(dllPath);
                interopByName[an] = a;
                allByName[an] = a;
            }
            catch { }
        }

        foreach (string extraDir in new[] { coreDir, dotnetDir })
        {
            if (!Directory.Exists(extraDir))
                continue;
            foreach (string dllPath in Directory.GetFiles(extraDir, "*.dll"))
            {
                string an = Path.GetFileNameWithoutExtension(dllPath);
                if (!allByName.ContainsKey(an))
                {
                    try { allByName[an] = Assembly.LoadFrom(dllPath); }
                    catch { }
                }
            }
        }

        int errors = 0;
        int checkedTypeRefs = 0;
        int checkedMemberRefs = 0;
        var unresolvedTypes = new HashSet<string>(StringComparer.Ordinal);
        var provider = new MetadataTypeRefProvider(interopByName, allByName, unresolvedTypes);

        using FileStream fs = File.OpenRead(modDll);
        using var pe = new PEReader(fs);
        MetadataReader mr = pe.GetMetadataReader();

        foreach (TypeReferenceHandle trh in mr.TypeReferences)
        {
            Type t = ResolveTypeReference(mr, trh, interopByName, allByName, out bool isInterop, out string fullName, out string asmName);
            if (!isInterop)
                continue;
            checkedTypeRefs++;
            if (t == null)
            {
                Console.Error.WriteLine($"  [BINARY COMPAT ERROR] [{interopLabel}] Missing imported TypeRef: {asmName}!{fullName}");
                errors++;
            }
        }

        foreach (MemberReferenceHandle mrh in mr.MemberReferences)
        {
            MemberReference mem = mr.GetMemberReference(mrh);
            string memberName = mr.GetString(mem.Name);
            Type parentType = null;
            bool isInteropParent = false;

            if (mem.Parent.Kind == HandleKind.TypeReference)
            {
                parentType = ResolveTypeReference(mr, (TypeReferenceHandle)mem.Parent, interopByName, allByName, out isInteropParent, out _, out _);
            }
            else if (mem.Parent.Kind == HandleKind.TypeSpecification)
            {
                TypeSpecification ts = mr.GetTypeSpecification((TypeSpecificationHandle)mem.Parent);
                object decoded = ts.DecodeSignature(provider, new SigTypeContext(null, null));
                parentType = decoded as Type;
                if (parentType != null)
                {
                    string parentAsm = parentType.Assembly.GetName().Name ?? "";
                    isInteropParent = interopByName.ContainsKey(parentAsm) ||
                        parentType.GetGenericArguments().Any(ga => interopByName.ContainsKey(ga.Assembly.GetName().Name ?? ""));
                }
            }

            if (!isInteropParent || parentType == null)
                continue;

            checkedMemberRefs++;
            MemberReferenceKind kind = mem.GetKind();
            if (kind == MemberReferenceKind.Method)
            {
                var ctx = new SigTypeContext(parentType.IsGenericType ? parentType.GetGenericArguments() : null, null);
                MethodSignature<object> sig = mem.DecodeMethodSignature(provider, ctx);
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                bool matched = false;

                foreach (Type ht in EnumerateTypeHierarchy(parentType))
                {
                    MemberInfo[] candidates = memberName == ".ctor" || memberName == ".cctor"
                        ? ht.GetConstructors(flags).Cast<MemberInfo>().ToArray()
                        : ht.GetMethods(flags).Where(m => m.Name == memberName).Cast<MemberInfo>().ToArray();

                    foreach (MethodBase cand in candidates.Cast<MethodBase>())
                    {
                        if (cand.Name != memberName)
                            continue;
                        if (cand.IsGenericMethod != (sig.GenericParameterCount > 0))
                            continue;
                        if (sig.GenericParameterCount > 0 && cand.GetGenericArguments().Length != sig.GenericParameterCount)
                            continue;

                        ParameterInfo[] cParams = cand.GetParameters();
                        if (cParams.Length != sig.ParameterTypes.Length)
                            continue;

                        if (cand is MethodInfo mi && !MetadataTypeMatches(mi.ReturnType, sig.ReturnType))
                            continue;

                        bool allParamsMatch = true;
                        for (int i = 0; i < cParams.Length; i++)
                        {
                            if (!MetadataTypeMatches(cParams[i].ParameterType, sig.ParameterTypes[i]))
                            {
                                allParamsMatch = false;
                                break;
                            }
                        }
                        if (allParamsMatch)
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (matched)
                        break;
                }

                if (!matched)
                {
                    Console.Error.WriteLine($"  [BINARY COMPAT ERROR] [{interopLabel}] Missing imported MethodRef: {parentType.FullName}.{memberName} (params={sig.ParameterTypes.Length})");
                    errors++;
                }
            }
            else if (kind == MemberReferenceKind.Field)
            {
                var ctx = new SigTypeContext(parentType.IsGenericType ? parentType.GetGenericArguments() : null, null);
                object fTypeObj = mem.DecodeFieldSignature(provider, ctx);
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                bool matched = false;
                foreach (Type ht in EnumerateTypeHierarchy(parentType))
                {
                    FieldInfo fi = ht.GetField(memberName, flags);
                    if (fi != null && MetadataTypeMatches(fi.FieldType, fTypeObj))
                    {
                        matched = true;
                        break;
                    }
                }
                if (!matched)
                {
                    Console.Error.WriteLine($"  [BINARY COMPAT ERROR] [{interopLabel}] Missing imported FieldRef: {parentType.FullName}.{memberName}");
                    errors++;
                }
            }
        }

        if (unresolvedTypes.Count > 0)
        {
            foreach (string ut in unresolvedTypes.OrderBy(x => x, StringComparer.Ordinal))
            {
                Console.Error.WriteLine($"  [BINARY COMPAT ERROR] [{interopLabel}] Unresolved signature TypeRef: {ut}");
                errors++;
            }
        }

        if (errors == 0)
            Console.WriteLine($"  -> [{interopLabel}] Verified {checkedTypeRefs} imported interop TypeRefs & {checkedMemberRefs} MemberRefs (0 mismatches)");
        return errors;
    }
}
