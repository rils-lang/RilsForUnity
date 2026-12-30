#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Rils.CSharp;
using RilsForUnity;
using UnityEditor;
using UnityEngine;
using UnityObject = UnityEngine.Object;

namespace Rils.Unity.Editor
{
    /// Editor-only zero-Domain-Reload dynamic host binder powered by `System.Linq.Expressions`.
    /// When `.rils` scripts introduce a new monomorphized generic instantiation (e.g.
    /// `Object::instantiate::<GameObject>`, `Resources::load::<TextAsset>`) or call a Unity API
    /// that has not yet been statically emitted in DemandDriven mode, this binder compiles a
    /// strongly-typed Expression delegate once and caches it for the lifetime of the Editor domain,
    /// avoiding any C# recompilation during rapid `.rils` iteration.
    [InitializeOnLoad]
    internal static class RilsEditorDynamicHostBinder
    {
        private sealed class ScanIndex
        {
            internal readonly string AssembliesKey;
            internal readonly UnityBindingScan Scan;
            internal readonly Dictionary<string, Type> ClrTypeByRilsName;
            internal readonly Dictionary<ulong, Type> HostTypeById;
            internal readonly Dictionary<string, List<UnityBindingMember>> MembersByRilsName;

            internal ScanIndex(string assembliesKey, UnityBindingScan scan)
            {
                AssembliesKey = assembliesKey;
                Scan = scan;
                ClrTypeByRilsName = new Dictionary<string, Type>(StringComparer.Ordinal)
                {
                    ["()"] = typeof(void),
                    ["bool"] = typeof(bool),
                    ["i8"] = typeof(sbyte),
                    ["i16"] = typeof(short),
                    ["i32"] = typeof(int),
                    ["i64"] = typeof(long),
                    ["u8"] = typeof(byte),
                    ["u16"] = typeof(ushort),
                    ["u32"] = typeof(uint),
                    ["u64"] = typeof(ulong),
                    ["f32"] = typeof(float),
                    ["f64"] = typeof(double),
                    ["char"] = typeof(char),
                    ["string"] = typeof(string),
                    ["&str"] = typeof(string),
                };
                HostTypeById = new Dictionary<ulong, Type>();
                foreach (KeyValuePair<Type, UnityBindingTypeReport> pair in scan.Types)
                {
                    if (pair.Value.transport == "StaticModule") continue;
                    ClrTypeByRilsName[pair.Value.rilsType] = pair.Key;
                    if (pair.Value.transport == "HostHandle")
                    {
                        HostTypeById[RilsHostStableId.FromCanonicalName(pair.Value.rilsType)] = pair.Key;
                    }
                }

                MembersByRilsName = new Dictionary<string, List<UnityBindingMember>>(StringComparer.Ordinal);
                foreach (UnityBindingMember member in scan.Members)
                {
                    if (!MembersByRilsName.TryGetValue(member.Report.rilsMember, out List<UnityBindingMember>? list))
                    {
                        list = new List<UnityBindingMember>();
                        MembersByRilsName[member.Report.rilsMember] = list;
                    }
                    list.Add(member);
                }
            }
        }

        private sealed class CompiledHandler
        {
            private readonly Delegate _delegate;
            private readonly int _arity;

            internal CompiledHandler(Delegate compiledDelegate, int arity)
            {
                _delegate = compiledDelegate;
                _arity = arity;
            }

            internal RilsRawHostHandler Bind(UnityObjectHandleTable handles)
            {
                switch (_arity)
                {
                    case 0:
                    {
                        var fn = (Func<UnityObjectHandleTable, RilsRawValue>)_delegate;
                        return _ => fn(handles);
                    }
                    case 1:
                    {
                        var fn = (Func<UnityObjectHandleTable, RilsRawValue, RilsRawValue>)_delegate;
                        return args => fn(handles, args[0]);
                    }
                    case 2:
                    {
                        var fn = (Func<UnityObjectHandleTable, RilsRawValue, RilsRawValue, RilsRawValue>)_delegate;
                        return args => fn(handles, args[0], args[1]);
                    }
                    case 3:
                    {
                        var fn = (Func<UnityObjectHandleTable, RilsRawValue, RilsRawValue, RilsRawValue, RilsRawValue>)_delegate;
                        return args => fn(handles, args[0], args[1], args[2]);
                    }
                    case 4:
                    {
                        var fn = (Func<UnityObjectHandleTable, RilsRawValue, RilsRawValue, RilsRawValue, RilsRawValue, RilsRawValue>)_delegate;
                        return args => fn(handles, args[0], args[1], args[2], args[3]);
                    }
                    case 5:
                    {
                        var fn = (Func<UnityObjectHandleTable, RilsRawValue, RilsRawValue, RilsRawValue, RilsRawValue, RilsRawValue, RilsRawValue>)_delegate;
                        return args => fn(handles, args[0], args[1], args[2], args[3], args[4]);
                    }
                    case 6:
                    {
                        var fn = (Func<UnityObjectHandleTable, RilsRawValue, RilsRawValue, RilsRawValue, RilsRawValue, RilsRawValue, RilsRawValue, RilsRawValue>)_delegate;
                        return args => fn(handles, args[0], args[1], args[2], args[3], args[4], args[5]);
                    }
                    default:
                    {
                        var fn = (Func<UnityObjectHandleTable, RilsRawValue[], RilsRawValue>)_delegate;
                        int arity = _arity;
                        return args =>
                        {
                            var copy = new RilsRawValue[arity];
                            for (int i = 0; i < arity; i++) copy[i] = args[i];
                            return fn(handles, copy);
                        };
                    }
                }
            }
        }

        private static readonly object CacheLock = new object();
        private static ScanIndex? s_cachedIndex;
        private static readonly Dictionary<string, CompiledHandler> s_compiledCache =
            new Dictionary<string, CompiledHandler>(StringComparer.Ordinal);
        private static readonly List<string> s_lastDynamicSymbols = new List<string>();

        internal static int LastDynamicFallbackCount => s_lastDynamicSymbols.Count;
        internal static IReadOnlyList<string> LastDynamicFallbackSymbols => s_lastDynamicSymbols;

        static RilsEditorDynamicHostBinder()
        {
            RilsUnityRuntime.RegisterEditorDynamicBindings = RegisterMissingEditorBindings;
        }

        internal static void InvalidateCache()
        {
            lock (CacheLock)
            {
                s_cachedIndex = null;
                s_compiledCache.Clear();
            }
        }

        internal static void RegisterMissingEditorBindings(
            RilsHostRegistry hosts,
            UnityObjectHandleTable handles)
        {
            RilsHostUsageReport usage = RilsHostUsageStore.AggregateEditorUsage();
            if (usage.IsEmpty)
            {
                s_lastDynamicSymbols.Clear();
                return;
            }
            RegisterMissingBindings(hosts, handles, usage, explicitScan: null);
        }

        internal static int RegisterMissingBindings(
            RilsHostRegistry hosts,
            UnityObjectHandleTable handles,
            RilsHostUsageReport usage,
            UnityBindingScan? explicitScan = null)
        {
            if (hosts == null) throw new ArgumentNullException(nameof(hosts));
            if (handles == null) throw new ArgumentNullException(nameof(handles));
            if (usage == null || usage.IsEmpty)
            {
                s_lastDynamicSymbols.Clear();
                return 0;
            }

            ScanIndex index = explicitScan != null
                ? new ScanIndex("explicit", explicitScan)
                : GetOrBuildScanIndex();

            var registeredCapabilities = new HashSet<string>(StringComparer.Ordinal);
            var newlyBound = new List<string>();

            if (usage.functions != null)
            {
                foreach (RilsHostFunctionUsage fn in usage.functions)
                {
                    UnityBindingMember? member = ResolveNonGenericMember(index, fn);
                    if (member == null) continue;

                    string canonical = member.Report.assembly + ":" + member.Report.managedMember;
                    ulong id = RilsHostStableId.FromCanonicalName(canonical);
                    if (hosts.ContainsFunctionId(id)) continue;

                    CompiledHandler compiled = GetOrCompileMember(
                        cacheKey: "fn:" + canonical,
                        index: index,
                        member: member,
                        closedMethod: null,
                        returnOptional: member.ReturnOptional,
                        typeErased: false);

                    RilsHostFunctionDescriptor descriptor =
                        UnityBindingManifestEmitter.FunctionDescriptor(member, index.Scan.Types);
                    hosts.Register(RilsHostFunction.FromRaw(descriptor, compiled.Bind(handles)));
                    if (registeredCapabilities.Add(descriptor.Capability))
                    {
                        hosts.AllowCapability(descriptor.Capability);
                    }
                    newlyBound.Add(fn.name);
                }
            }

            if (usage.generic_instantiations != null)
            {
                foreach (RilsHostGenericInstantiation inst in usage.generic_instantiations)
                {
                    UnityBindingMember? member = ResolveGenericMember(index, inst);
                    if (member == null) continue;

                    bool isSyntheticCast = member.Accessor == UnityBindingAccessor.ObjectTryCast
                                           || member.Accessor == UnityBindingAccessor.ObjectIsType;
                    if (!inst.monomorphized)
                    {
                        string canonical = member.Report.assembly + ":" + member.Report.managedMember;
                        ulong id = RilsHostStableId.FromCanonicalName(canonical);
                        if (hosts.ContainsFunctionId(id)) continue;
                        if (!isSyntheticCast && member.CompanionTypeMethod == null) continue;

                        CompiledHandler compiled = GetOrCompileMember(
                            cacheKey: "te:" + canonical,
                            index: index,
                            member: member,
                            closedMethod: null,
                            returnOptional: member.ReturnOptional,
                            typeErased: true);

                        RilsHostFunctionDescriptor descriptor =
                            UnityBindingManifestEmitter.FunctionDescriptor(member, index.Scan.Types);
                        hosts.Register(RilsHostFunction.FromRaw(descriptor, compiled.Bind(handles)));
                        if (registeredCapabilities.Add(descriptor.Capability))
                        {
                            hosts.AllowCapability(descriptor.Capability);
                        }
                        newlyBound.Add(inst.canonical_name);
                    }
                    else
                    {
                        string canonicalKey = RilsHostUsageStore.SpecializedCanonicalKey(inst);
                        ulong id = RilsHostStableId.FromCanonicalName(canonicalKey);
                        if (hosts.ContainsFunctionId(id)) continue;

                        if (!TryResolveClrTypeArguments(index, inst.type_arguments, out Type[] clrTypeArgs))
                        {
                            Debug.LogWarning(
                                $"[RilsDynamic] Could not resolve CLR type arguments for '{inst.specialized_symbol}'.");
                            continue;
                        }

                        MethodInfo? closedMethod = isSyntheticCast
                            ? null
                            : ((MethodInfo)member.Member).MakeGenericMethod(clrTypeArgs);
                        bool returnOptional = inst.return_type.StartsWith("Option<", StringComparison.Ordinal);

                        CompiledHandler compiled = GetOrCompileMember(
                            cacheKey: "mono:" + canonicalKey,
                            index: index,
                            member: member,
                            closedMethod: closedMethod,
                            returnOptional: returnOptional,
                            typeErased: false,
                            rilsParameters: inst.parameters,
                            castTargetType: isSyntheticCast ? clrTypeArgs[0] : null);

                        RilsHostParameter returnParam =
                            UnityBindingManifestEmitter.Parameter(inst.return_type, index.Scan.Types);
                        RilsHostParameter[] parameters = inst.parameters
                            .Select(p => UnityBindingManifestEmitter.Parameter(p, index.Scan.Types))
                            .ToArray();
                        string capability = string.IsNullOrWhiteSpace(inst.capability)
                            ? "unity.generated." +
                              UnityBindingManifestEmitter.SafeFileName(member.Report.assembly).ToLowerInvariant()
                            : inst.capability;

                        var descriptor = new RilsHostFunctionDescriptor(
                            id,
                            inst.specialized_symbol,
                            capability,
                            returnParam,
                            parameters,
                            receiver: RilsHostReceiver.None,
                            managedMemberName: canonicalKey);

                        hosts.Register(RilsHostFunction.FromRaw(descriptor, compiled.Bind(handles)));
                        if (registeredCapabilities.Add(capability))
                        {
                            hosts.AllowCapability(capability);
                        }
                        newlyBound.Add(inst.specialized_symbol);
                    }
                }
            }

            s_lastDynamicSymbols.Clear();
            s_lastDynamicSymbols.AddRange(newlyBound);
            if (newlyBound.Count > 0)
            {
                Debug.Log(
                    $"[RilsDynamic] Bound {newlyBound.Count} Unity host symbol(s) via compiled Expression delegates " +
                    $"(zero Domain Reload). Run 'Rils/Sync Generated Bindings' or modify a C# script to flush static bindings.");
            }
            return newlyBound.Count;
        }

        internal static UnityBindingMember? ResolveNonGenericMember(
            UnityBindingScan scan,
            RilsHostFunctionUsage usage) =>
            ResolveNonGenericMember(new ScanIndex("oneshot", scan), usage);

        internal static UnityBindingMember? ResolveGenericMember(
            UnityBindingScan scan,
            RilsHostGenericInstantiation instantiation) =>
            ResolveGenericMember(new ScanIndex("oneshot", scan), instantiation);

        private static UnityBindingMember? ResolveNonGenericMember(
            ScanIndex index,
            RilsHostFunctionUsage usage)
        {
            if (!index.MembersByRilsName.TryGetValue(usage.name, out List<UnityBindingMember>? candidates))
            {
                return null;
            }
            string expectedParams = usage.parameters == null
                ? string.Empty
                : string.Join(",", usage.parameters);
            foreach (UnityBindingMember candidate in candidates)
            {
                if (candidate.IsGeneric) continue;
                if (string.Equals(candidate.Report.mappedParameters, expectedParams, StringComparison.Ordinal))
                {
                    return candidate;
                }
            }
            return null;
        }

        private static UnityBindingMember? ResolveGenericMember(
            ScanIndex index,
            RilsHostGenericInstantiation instantiation)
        {
            if (!index.MembersByRilsName.TryGetValue(instantiation.canonical_name, out List<UnityBindingMember>? candidates))
            {
                return null;
            }
            int typeArgCount = instantiation.type_arguments?.Count ?? 0;
            foreach (UnityBindingMember candidate in candidates)
            {
                if (!candidate.IsGeneric) continue;
                IReadOnlyList<UnityBindingGenericParamReport> tps =
                    UnityBindingManifestEmitter.GetGenericParams(candidate.Report);
                if (tps.Count != typeArgCount) continue;

                string[] templateParams = UnityBindingManifestEmitter.SplitParameters(candidate.Report.mappedParameters);
                if (templateParams.Length != (instantiation.parameters?.Count ?? 0)) continue;

                bool allMatch = true;
                for (int i = 0; i < templateParams.Length; i++)
                {
                    string expected = SubstituteTypeParams(templateParams[i], tps, instantiation.type_arguments!);
                    if (!string.Equals(expected, instantiation.parameters![i], StringComparison.Ordinal))
                    {
                        allMatch = false;
                        break;
                    }
                }
                if (allMatch)
                {
                    return candidate;
                }
            }
            return null;
        }

        internal static string SubstituteTypeParams(
            string mappedType,
            IReadOnlyList<UnityBindingGenericParamReport> typeParams,
            IReadOnlyList<string> typeArguments)
        {
            if (mappedType.StartsWith("Option<", StringComparison.Ordinal)
                && mappedType.EndsWith(">", StringComparison.Ordinal))
            {
                string inner = mappedType.Substring("Option<".Length, mappedType.Length - "Option<".Length - 1).Trim();
                return "Option<" + SubstituteTypeParams(inner, typeParams, typeArguments) + ">";
            }
            for (int i = 0; i < typeParams.Count; i++)
            {
                if (string.Equals(mappedType, typeParams[i].name, StringComparison.Ordinal))
                {
                    return typeArguments[i];
                }
            }
            return mappedType;
        }

        private static bool TryResolveClrTypeArguments(
            ScanIndex index,
            IReadOnlyList<string>? typeArguments,
            out Type[] clrTypes)
        {
            if (typeArguments == null || typeArguments.Count == 0)
            {
                clrTypes = Array.Empty<Type>();
                return false;
            }
            clrTypes = new Type[typeArguments.Count];
            for (int i = 0; i < typeArguments.Count; i++)
            {
                if (!index.ClrTypeByRilsName.TryGetValue(typeArguments[i], out Type? clrType))
                {
                    return false;
                }
                clrTypes[i] = clrType;
            }
            return true;
        }

        private static ScanIndex GetOrBuildScanIndex()
        {
            UnityBindingConfiguration config = UnityBindingConfiguration.LoadProjectConfiguration();
            string key = string.Join("|", config.Assemblies);
            lock (CacheLock)
            {
                if (s_cachedIndex != null && string.Equals(s_cachedIndex.AssembliesKey, key, StringComparison.Ordinal))
                {
                    return s_cachedIndex;
                }
                UnityBindingScan scan = UnityApiBindingScanner.ScanDetailed(config);
                s_cachedIndex = new ScanIndex(key, scan);
                return s_cachedIndex;
            }
        }

        private static CompiledHandler GetOrCompileMember(
            string cacheKey,
            ScanIndex index,
            UnityBindingMember member,
            MethodInfo? closedMethod,
            bool returnOptional,
            bool typeErased,
            IReadOnlyList<string>? rilsParameters = null,
            Type? castTargetType = null)
        {
            lock (CacheLock)
            {
                if (s_compiledCache.TryGetValue(cacheKey, out CompiledHandler? cached))
                {
                    return cached;
                }
            }

            CompiledHandler compiled = CompileMember(
                index, member, closedMethod, returnOptional, typeErased, rilsParameters, castTargetType);
            lock (CacheLock)
            {
                s_compiledCache[cacheKey] = compiled;
            }
            return compiled;
        }

        private static CompiledHandler CompileMember(
            ScanIndex index,
            UnityBindingMember member,
            MethodInfo? closedMethod,
            bool returnOptional,
            bool typeErased,
            IReadOnlyList<string>? rilsParameters = null,
            Type? castTargetType = null)
        {
            ParameterInfo[] clrParams = Array.Empty<ParameterInfo>();
            bool isStatic;
            Type declaringType = member.DeclaringType;
            int extraSetterParam = 0;

            switch (member.Accessor)
            {
                case UnityBindingAccessor.Constructor:
                    var ctor = (ConstructorInfo)member.Member;
                    clrParams = ctor.GetParameters();
                    isStatic = true;
                    break;
                case UnityBindingAccessor.Method:
                    MethodInfo method = closedMethod ?? (MethodInfo)member.Member;
                    clrParams = method.GetParameters();
                    isStatic = method.IsStatic;
                    break;
                case UnityBindingAccessor.Operator:
                    var opMethodInfo = (MethodInfo)member.Member;
                    clrParams = opMethodInfo.GetParameters();
                    isStatic = true;
                    break;
                case UnityBindingAccessor.FieldGet:
                    isStatic = ((FieldInfo)member.Member).IsStatic;
                    break;
                case UnityBindingAccessor.FieldSet:
                    isStatic = ((FieldInfo)member.Member).IsStatic;
                    extraSetterParam = 1;
                    break;
                case UnityBindingAccessor.PropertyGet:
                    isStatic = ((PropertyInfo)member.Member).GetMethod!.IsStatic;
                    break;
                case UnityBindingAccessor.PropertySet:
                case UnityBindingAccessor.PropertyRmwAdd:
                case UnityBindingAccessor.PropertyRmwSub:
                    isStatic = ((PropertyInfo)member.Member).SetMethod!.IsStatic;
                    extraSetterParam = 1;
                    break;
                case UnityBindingAccessor.ObjectTryCast:
                case UnityBindingAccessor.ObjectIsType:
                case UnityBindingAccessor.ObjectIsValid:
                    isStatic = false;
                    break;
                default:
                    throw new InvalidOperationException($"Unsupported accessor '{member.Accessor}'.");
            }

            int inputClrParamCount = member.OutParamIndex >= 0 ? clrParams.Length - 1 : clrParams.Length;
            int arity = (isStatic ? 0 : 1) + inputClrParamCount + extraSetterParam + (typeErased ? 1 : 0);
            ParameterExpression handlesParam = Expression.Parameter(typeof(UnityObjectHandleTable), "handles");
            ParameterExpression[] lambdaParams;
            Expression[] argExprs = new Expression[arity];

            if (arity <= 6)
            {
                lambdaParams = new ParameterExpression[1 + arity];
                lambdaParams[0] = handlesParam;
                for (int i = 0; i < arity; i++)
                {
                    ParameterExpression p = Expression.Parameter(typeof(RilsRawValue), $"a{i}");
                    lambdaParams[1 + i] = p;
                    argExprs[i] = p;
                }
            }
            else
            {
                ParameterExpression arrayParam = Expression.Parameter(typeof(RilsRawValue[]), "args");
                lambdaParams = new[] { handlesParam, arrayParam };
                for (int i = 0; i < arity; i++)
                {
                    argExprs[i] = Expression.ArrayIndex(arrayParam, Expression.Constant(i));
                }
            }

            int argCursor = 0;
            Expression? receiverExpr = null;
            if (!isStatic && member.Accessor != UnityBindingAccessor.ObjectIsValid)
            {
                receiverExpr = BuildReadValueExpression(
                    declaringType, argExprs[argCursor++], handlesParam, index.Scan.Types);
            }

            Expression body;
            Type returnType;

            switch (member.Accessor)
            {
                case UnityBindingAccessor.Constructor:
                {
                    var ctor = (ConstructorInfo)member.Member;
                    Expression[] callArgs = BuildCallArgs(
                        clrParams, argExprs, ref argCursor, handlesParam, index.Scan.Types, rilsParameters);
                    Expression call = Expression.New(ctor, callArgs);
                    returnType = declaringType;
                    body = BuildWriteValueExpression(returnType, call, handlesParam, index.Scan.Types, returnOptional: false);
                    break;
                }
                case UnityBindingAccessor.Method:
                {
                    if (typeErased)
                    {
                        MethodInfo companion = member.CompanionTypeMethod!;
                        if (member.OutParamIndex >= 0)
                        {
                            ParameterInfo[] compParams = companion.GetParameters();
                            int compOutIdx = Array.FindIndex(compParams, p => p.IsOut && p.ParameterType.IsByRef);
                            Type outElemType = compParams[compOutIdx].ParameterType.GetElementType()!;
                            ParameterExpression outVar = Expression.Variable(outElemType, "rilsOut");
                            int typeIdIdx = argCursor + inputClrParamCount;
                            Expression typeIdExpr = Expression.Call(
                                argExprs[typeIdIdx],
                                typeof(RilsRawValue).GetMethod(nameof(RilsRawValue.AsU64))!);
                            Expression targetTypeExpr = Expression.Call(
                                typeof(RilsEditorDynamicSupport).GetMethod(
                                    nameof(RilsEditorDynamicSupport.ResolveHostType))!,
                                Expression.Constant(index.HostTypeById),
                                typeIdExpr);
                            var callArgs = new List<Expression>(compParams.Length);
                            for (int i = 0; i < compParams.Length; i++)
                            {
                                if (i == member.CompanionTypeArgIndex)
                                    callArgs.Add(targetTypeExpr);
                                else if (i == compOutIdx)
                                    callArgs.Add(outVar);
                                else
                                    callArgs.Add(BuildReadValueExpression(
                                        compParams[i].ParameterType, argExprs[argCursor++], handlesParam, index.Scan.Types));
                            }
                            Expression call = Expression.Call(receiverExpr, companion, callArgs);
                            bool isHandleOut = typeof(UnityObject).IsAssignableFrom(outElemType);
                            Expression someExpr = BuildWriteValueExpression(
                                outElemType, outVar, handlesParam, index.Scan.Types, returnOptional: isHandleOut);
                            Expression noneExpr = Expression.Property(
                                null,
                                typeof(RilsRawValue).GetProperty(
                                    isHandleOut ? nameof(RilsRawValue.NullHandle) : nameof(RilsRawValue.None))!);
                            body = Expression.Block(new[] { outVar }, Expression.Condition(call, someExpr, noneExpr));
                        }
                        else
                        {
                            var callArgs = new List<Expression>(clrParams.Length + 1);
                            for (int i = 0; i < clrParams.Length; i++)
                            {
                                callArgs.Add(BuildReadValueExpression(
                                    clrParams[i].ParameterType, argExprs[argCursor++], handlesParam, index.Scan.Types));
                            }
                            Expression typeIdExpr = Expression.Call(
                                argExprs[argCursor++],
                                typeof(RilsRawValue).GetMethod(nameof(RilsRawValue.AsU64))!);
                            Expression targetTypeExpr = Expression.Call(
                                typeof(RilsEditorDynamicSupport).GetMethod(
                                    nameof(RilsEditorDynamicSupport.ResolveHostType))!,
                                Expression.Constant(index.HostTypeById),
                                typeIdExpr);
                            callArgs.Insert(member.CompanionTypeArgIndex, targetTypeExpr);
                            Expression call = Expression.Call(receiverExpr, companion, callArgs);
                            body = BuildWriteValueExpression(
                                companion.ReturnType, call, handlesParam, index.Scan.Types, returnOptional);
                        }
                    }
                    else if (member.OutParamIndex >= 0)
                    {
                        MethodInfo method = closedMethod ?? (MethodInfo)member.Member;
                        Type outElemType = clrParams[member.OutParamIndex].ParameterType.GetElementType()!;
                        ParameterExpression outVar = Expression.Variable(outElemType, "rilsOut");
                        var callArgs = new Expression[clrParams.Length];
                        for (int i = 0; i < clrParams.Length; i++)
                        {
                            if (i == member.OutParamIndex)
                            {
                                callArgs[i] = outVar;
                                continue;
                            }
                            int currentArg = argCursor++;
                            bool stringAsStrRef = rilsParameters == null || currentArg >= rilsParameters.Count
                                ? true
                                : string.Equals(rilsParameters[currentArg], "&str", StringComparison.Ordinal);
                            callArgs[i] = BuildReadValueExpression(
                                clrParams[i].ParameterType, argExprs[currentArg], handlesParam, index.Scan.Types, stringAsStrRef);
                        }
                        Expression call = Expression.Call(receiverExpr, method, callArgs);
                        bool isHandleOut = typeof(UnityObject).IsAssignableFrom(outElemType);
                        Expression someExpr = BuildWriteValueExpression(
                            outElemType, outVar, handlesParam, index.Scan.Types, returnOptional: isHandleOut);
                        Expression noneExpr = Expression.Property(
                            null,
                            typeof(RilsRawValue).GetProperty(
                                isHandleOut ? nameof(RilsRawValue.NullHandle) : nameof(RilsRawValue.None))!);
                        body = Expression.Block(new[] { outVar }, Expression.Condition(call, someExpr, noneExpr));
                    }
                    else
                    {
                        MethodInfo method = closedMethod ?? (MethodInfo)member.Member;
                        Expression[] callArgs = BuildCallArgs(
                            clrParams, argExprs, ref argCursor, handlesParam, index.Scan.Types, rilsParameters);
                        Expression call = Expression.Call(receiverExpr, method, callArgs);
                        returnType = method.ReturnType;
                        body = BuildWriteValueExpression(returnType, call, handlesParam, index.Scan.Types, returnOptional);
                    }
                    break;
                }
                case UnityBindingAccessor.Operator:
                {
                    var opMethod = (MethodInfo)member.Member;
                    bool safeUnityNullEquality =
                        opMethod.Name == "op_Equality" || opMethod.Name == "op_Inequality";
                    Expression[] callArgs = BuildCallArgs(
                        clrParams, argExprs, ref argCursor, handlesParam, index.Scan.Types, rilsParameters,
                        safeUnityNullEquality);
                    Expression call = Expression.Call(null, opMethod, callArgs);
                    body = BuildWriteValueExpression(opMethod.ReturnType, call, handlesParam, index.Scan.Types, returnOptional: false);
                    break;
                }
                case UnityBindingAccessor.FieldGet:
                {
                    var field = (FieldInfo)member.Member;
                    Expression access = Expression.Field(receiverExpr, field);
                    body = BuildWriteValueExpression(field.FieldType, access, handlesParam, index.Scan.Types, returnOptional);
                    break;
                }
                case UnityBindingAccessor.FieldSet:
                {
                    var field = (FieldInfo)member.Member;
                    Expression val = BuildReadValueExpression(field.FieldType, argExprs[argCursor], handlesParam, index.Scan.Types);
                    body = Expression.Block(
                        Expression.Assign(Expression.Field(receiverExpr, field), val),
                        Expression.Property(null, typeof(RilsRawValue).GetProperty(nameof(RilsRawValue.Unit))!));
                    break;
                }
                case UnityBindingAccessor.PropertyGet:
                {
                    var prop = (PropertyInfo)member.Member;
                    Expression access = Expression.Property(receiverExpr, prop);
                    body = BuildWriteValueExpression(prop.PropertyType, access, handlesParam, index.Scan.Types, returnOptional);
                    break;
                }
                case UnityBindingAccessor.PropertySet:
                {
                    var prop = (PropertyInfo)member.Member;
                    Expression val = BuildReadValueExpression(prop.PropertyType, argExprs[argCursor], handlesParam, index.Scan.Types);
                    body = Expression.Block(
                        Expression.Assign(Expression.Property(receiverExpr, prop), val),
                        Expression.Property(null, typeof(RilsRawValue).GetProperty(nameof(RilsRawValue.Unit))!));
                    break;
                }
                case UnityBindingAccessor.PropertyRmwAdd:
                case UnityBindingAccessor.PropertyRmwSub:
                {
                    var prop = (PropertyInfo)member.Member;
                    Expression val = BuildReadValueExpression(prop.PropertyType, argExprs[argCursor], handlesParam, index.Scan.Types);
                    MemberExpression propExpr = Expression.Property(receiverExpr, prop);
                    Expression op = member.Accessor == UnityBindingAccessor.PropertyRmwAdd
                        ? (Expression)Expression.Add(propExpr, val)
                        : Expression.Subtract(propExpr, val);
                    body = Expression.Block(
                        Expression.Assign(propExpr, op),
                        Expression.Property(null, typeof(RilsRawValue).GetProperty(nameof(RilsRawValue.Unit))!));
                    break;
                }
                case UnityBindingAccessor.ObjectTryCast:
                case UnityBindingAccessor.ObjectIsType:
                {
                    Expression isMatchExpr;
                    if (typeErased)
                    {
                        Expression typeIdExpr = Expression.Call(
                            argExprs[argCursor],
                            typeof(RilsRawValue).GetMethod(nameof(RilsRawValue.AsU64))!);
                        Expression targetTypeExpr = Expression.Call(
                            typeof(RilsEditorDynamicSupport).GetMethod(
                                nameof(RilsEditorDynamicSupport.ResolveHostType))!,
                            Expression.Constant(index.HostTypeById),
                            typeIdExpr);
                        isMatchExpr = Expression.Call(
                            targetTypeExpr,
                            typeof(Type).GetMethod(nameof(Type.IsInstanceOfType))!,
                            Expression.Convert(receiverExpr!, typeof(object)));
                    }
                    else
                    {
                        isMatchExpr = Expression.TypeIs(receiverExpr!, castTargetType!);
                    }

                    if (member.Accessor == UnityBindingAccessor.ObjectTryCast)
                    {
                        body = Expression.Condition(
                            isMatchExpr,
                            argExprs[0],
                            Expression.Property(null, typeof(RilsRawValue).GetProperty(nameof(RilsRawValue.NullHandle))!));
                    }
                    else
                    {
                        body = Expression.Call(
                            typeof(RilsRawValue).GetMethod(nameof(RilsRawValue.From), new[] { typeof(bool) })!,
                            isMatchExpr);
                    }
                    break;
                }
                case UnityBindingAccessor.ObjectIsValid:
                {
                    Expression sessionIdExpr = Expression.Property(
                        handlesParam,
                        typeof(UnityObjectHandleTable).GetProperty(nameof(UnityObjectHandleTable.SessionId))!);
                    Expression handleExpr = Expression.Call(
                        argExprs[0],
                        typeof(RilsRawValue).GetMethod(nameof(RilsRawValue.AsHostHandle), new[] { typeof(ulong) })!,
                        sessionIdExpr);
                    Expression aliveExpr = Expression.Call(
                        handlesParam,
                        typeof(UnityObjectHandleTable).GetMethod(nameof(UnityObjectHandleTable.IsAlive), new[] { typeof(RilsObjectHandle) })!,
                        handleExpr);
                    body = Expression.Call(
                        typeof(RilsRawValue).GetMethod(nameof(RilsRawValue.From), new[] { typeof(bool) })!,
                        aliveExpr);
                    break;
                }
                default:
                    throw new InvalidOperationException($"Unsupported accessor '{member.Accessor}'.");
            }

            LambdaExpression lambda = Expression.Lambda(body, lambdaParams);
            return new CompiledHandler(lambda.Compile(), arity);
        }

        private static Expression[] BuildCallArgs(
            ParameterInfo[] clrParams,
            Expression[] argExprs,
            ref int argCursor,
            ParameterExpression handlesParam,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            IReadOnlyList<string>? rilsParameters = null,
            bool safeUnityNull = false)
        {
            var result = new Expression[clrParams.Length];
            for (int i = 0; i < clrParams.Length; i++)
            {
                int currentArg = argCursor++;
                bool stringAsStrRef = rilsParameters == null || currentArg >= rilsParameters.Count
                    ? true
                    : string.Equals(rilsParameters[currentArg], "&str", StringComparison.Ordinal);
                result[i] = BuildReadValueExpression(
                    clrParams[i].ParameterType, argExprs[currentArg], handlesParam, types, stringAsStrRef, safeUnityNull);
            }
            return result;
        }

        private static Expression BuildReadValueExpression(
            Type targetType,
            Expression rawValueExpr,
            ParameterExpression handlesParam,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            bool stringAsStrRef = true,
            bool safeUnityNull = false)
        {
            if (targetType == typeof(bool)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsBool));
            if (targetType == typeof(sbyte)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsI8));
            if (targetType == typeof(short)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsI16));
            if (targetType == typeof(int)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsI32));
            if (targetType == typeof(long)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsI64));
            if (targetType == typeof(byte)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsU8));
            if (targetType == typeof(ushort)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsU16));
            if (targetType == typeof(uint)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsU32));
            if (targetType == typeof(ulong)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsU64));
            if (targetType == typeof(float)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsF32));
            if (targetType == typeof(double)) return CallRaw(rawValueExpr, nameof(RilsRawValue.AsF64));
            if (targetType == typeof(string))
                return CallRaw(rawValueExpr, stringAsStrRef ? nameof(RilsRawValue.AsStrRef) : nameof(RilsRawValue.AsString));
            if (targetType == typeof(char))
            {
                Expression rilsChar = CallRaw(rawValueExpr, nameof(RilsRawValue.AsChar));
                return Expression.ConvertChecked(
                    Expression.Property(rilsChar, nameof(RilsChar.Value)),
                    typeof(char));
            }
            if (targetType.IsEnum)
            {
                Type underlying = Enum.GetUnderlyingType(targetType);
                return Expression.Convert(
                    BuildReadValueExpression(underlying, rawValueExpr, handlesParam, types),
                    targetType);
            }
            if (typeof(UnityObject).IsAssignableFrom(targetType))
            {
                MethodInfo resolve = typeof(RilsEditorDynamicSupport)
                    .GetMethod(safeUnityNull
                        ? nameof(RilsEditorDynamicSupport.TryResolveOrNull)
                        : nameof(RilsEditorDynamicSupport.Resolve))!
                    .MakeGenericMethod(targetType);
                return Expression.Call(resolve, handlesParam, rawValueExpr);
            }

            // InlineValue struct deserialization via RilsInlineValueReader / fast f32 lane getters.
            return BuildReadInlineStructExpression(targetType, rawValueExpr);
        }

        private static Expression BuildWriteValueExpression(
            Type returnType,
            Expression valueExpr,
            ParameterExpression handlesParam,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            bool returnOptional)
        {
            if (returnType == typeof(void))
            {
                return Expression.Block(
                    valueExpr,
                    Expression.Property(null, typeof(RilsRawValue).GetProperty(nameof(RilsRawValue.Unit))!));
            }
            if (returnType == typeof(string))
            {
                MethodInfo fromMethod = typeof(RilsRawValue).GetMethod(
                    nameof(RilsRawValue.From),
                    new[] { typeof(string) })!;
                Expression nonNull = Expression.Coalesce(valueExpr, Expression.Constant(string.Empty));
                return Expression.Call(fromMethod, nonNull);
            }
            if (returnType == typeof(bool) || returnType == typeof(sbyte) || returnType == typeof(short) ||
                returnType == typeof(int) || returnType == typeof(long) || returnType == typeof(byte) ||
                returnType == typeof(ushort) || returnType == typeof(uint) || returnType == typeof(ulong) ||
                returnType == typeof(float) || returnType == typeof(double) || returnType == typeof(char))
            {
                MethodInfo fromMethod = typeof(RilsRawValue).GetMethod(
                    nameof(RilsRawValue.From),
                    new[] { returnType })!;
                return Expression.Call(fromMethod, valueExpr);
            }
            if (returnType.IsEnum)
            {
                Type underlying = Enum.GetUnderlyingType(returnType);
                MethodInfo fromMethod = typeof(RilsRawValue).GetMethod(
                    nameof(RilsRawValue.From),
                    new[] { underlying })!;
                return Expression.Call(fromMethod, Expression.Convert(valueExpr, underlying));
            }
            if (typeof(UnityObject).IsAssignableFrom(returnType))
            {
                MethodInfo boxMethod = typeof(RilsEditorDynamicSupport).GetMethod(
                    returnOptional
                        ? nameof(RilsEditorDynamicSupport.BoxOptionalRaw)
                        : nameof(RilsEditorDynamicSupport.BoxRaw))!;
                return Expression.Call(
                    boxMethod,
                    handlesParam,
                    Expression.Convert(valueExpr, typeof(UnityObject)));
            }

            return BuildWriteInlineStructExpression(returnType, valueExpr);
        }

        private static Expression BuildReadInlineStructExpression(Type structType, Expression rawValueExpr)
        {
            List<FieldInfo[]> fieldPaths = FlattenFieldPaths(structType);
            bool allF32 = fieldPaths.Count >= 2 && fieldPaths.Count <= 4
                          && fieldPaths.All(path => path[path.Length - 1].FieldType == typeof(float));

            ParameterExpression resultVar = Expression.Variable(structType, "res");
            var statements = new List<Expression>
            {
                Expression.Assign(resultVar, Expression.Default(structType)),
            };

            if (allF32)
            {
                for (int i = 0; i < fieldPaths.Count; i++)
                {
                    Expression targetField = AccessFieldPath(resultVar, fieldPaths[i]);
                    Expression laneVal = CallRaw(rawValueExpr, $"GetInlineF32_{i}");
                    statements.Add(Expression.Assign(targetField, laneVal));
                }
                statements.Add(resultVar);
                return Expression.Block(new[] { resultVar }, statements);
            }

            ParameterExpression readerVar = Expression.Variable(typeof(RilsInlineValueReader), "reader");
            ConstructorInfo readerCtor = typeof(RilsInlineValueReader).GetConstructor(new[] { typeof(RilsInlineValue) })!;
            statements.Add(Expression.Assign(
                readerVar,
                Expression.New(readerCtor, CallRaw(rawValueExpr, nameof(RilsRawValue.AsInlineValue)))));

            foreach (FieldInfo[] path in fieldPaths)
            {
                Type leafType = path[path.Length - 1].FieldType;
                MethodInfo readMethod = typeof(RilsInlineValueReader).GetMethod("Read" + ScalarSuffix(leafType))!;
                statements.Add(Expression.Assign(
                    AccessFieldPath(resultVar, path),
                    Expression.Call(readerVar, readMethod)));
            }
            statements.Add(resultVar);
            return Expression.Block(new[] { resultVar, readerVar }, statements);
        }

        private static Expression BuildWriteInlineStructExpression(Type structType, Expression valueExpr)
        {
            List<FieldInfo[]> fieldPaths = FlattenFieldPaths(structType);
            ParameterExpression valVar = Expression.Variable(structType, "val");
            bool allF32 = fieldPaths.Count >= 2 && fieldPaths.Count <= 4
                          && fieldPaths.All(path => path[path.Length - 1].FieldType == typeof(float));

            if (allF32)
            {
                Type[] sig = Enumerable.Repeat(typeof(float), fieldPaths.Count).ToArray();
                MethodInfo packMethod = typeof(RilsRawValue).GetMethod(nameof(RilsRawValue.FromInlineF32), sig)!;
                Expression[] args = fieldPaths.Select(path => AccessFieldPath(valVar, path)).ToArray();
                return Expression.Block(
                    new[] { valVar },
                    Expression.Assign(valVar, valueExpr),
                    Expression.Call(packMethod, args));
            }

            ParameterExpression writerVar = Expression.Variable(typeof(RilsInlineValueWriter), "writer");
            var statements = new List<Expression>
            {
                Expression.Assign(valVar, valueExpr),
                Expression.Assign(writerVar, Expression.Default(typeof(RilsInlineValueWriter))),
            };
            foreach (FieldInfo[] path in fieldPaths)
            {
                Type leafType = path[path.Length - 1].FieldType;
                MethodInfo writeMethod = typeof(RilsInlineValueWriter).GetMethod(
                    "Write" + ScalarSuffix(leafType),
                    new[] { leafType })!;
                statements.Add(Expression.Call(writerVar, writeMethod, AccessFieldPath(valVar, path)));
            }
            MethodInfo buildMethod = typeof(RilsInlineValueWriter).GetMethod(nameof(RilsInlineValueWriter.Build))!;
            MethodInfo fromInline = typeof(RilsRawValue).GetMethod(
                nameof(RilsRawValue.From),
                new[] { typeof(RilsInlineValue) })!;
            statements.Add(Expression.Call(fromInline, Expression.Call(writerVar, buildMethod)));
            return Expression.Block(new[] { valVar, writerVar }, statements);
        }

        private static List<FieldInfo[]> FlattenFieldPaths(Type structType)
        {
            var result = new List<FieldInfo[]>();
            FlattenFieldPaths(structType, new List<FieldInfo>(), result);
            return result;
        }

        private static void FlattenFieldPaths(Type currentType, List<FieldInfo> prefix, List<FieldInfo[]> output)
        {
            foreach (FieldInfo field in currentType
                         .GetFields(BindingFlags.Public | BindingFlags.Instance)
                         .OrderBy(f => f.MetadataToken))
            {
                prefix.Add(field);
                if (TryScalarSuffix(field.FieldType, out _))
                {
                    output.Add(prefix.ToArray());
                }
                else
                {
                    FlattenFieldPaths(field.FieldType, prefix, output);
                }
                prefix.RemoveAt(prefix.Count - 1);
            }
        }

        private static Expression AccessFieldPath(Expression root, FieldInfo[] path)
        {
            Expression current = root;
            for (int i = 0; i < path.Length; i++)
            {
                current = Expression.Field(current, path[i]);
            }
            return current;
        }

        private static Expression CallRaw(Expression rawValueExpr, string methodName) =>
            Expression.Call(rawValueExpr, typeof(RilsRawValue).GetMethod(methodName)!);

        private static string ScalarSuffix(Type type) =>
            TryScalarSuffix(type, out string suffix)
                ? suffix
                : throw new InvalidOperationException($"Unsupported inline scalar type '{type.FullName}'.");

        private static bool TryScalarSuffix(Type type, out string suffix)
        {
            if (type == typeof(bool)) { suffix = "Bool"; return true; }
            if (type == typeof(sbyte)) { suffix = "I8"; return true; }
            if (type == typeof(short)) { suffix = "I16"; return true; }
            if (type == typeof(int)) { suffix = "I32"; return true; }
            if (type == typeof(long)) { suffix = "I64"; return true; }
            if (type == typeof(byte)) { suffix = "U8"; return true; }
            if (type == typeof(ushort)) { suffix = "U16"; return true; }
            if (type == typeof(uint)) { suffix = "U32"; return true; }
            if (type == typeof(ulong)) { suffix = "U64"; return true; }
            if (type == typeof(float)) { suffix = "F32"; return true; }
            if (type == typeof(double)) { suffix = "F64"; return true; }
            suffix = string.Empty;
            return false;
        }
    }

    internal static class RilsEditorDynamicSupport
    {
        public static T Resolve<T>(UnityObjectHandleTable handles, RilsRawValue value) where T : UnityObject
        {
            if (!handles.TryResolve(value.AsHostHandle(handles.SessionId), out T? target))
            {
                throw new InvalidOperationException(
                    $"Rils host handle does not reference a live {typeof(T).FullName}.");
            }
            return target!;
        }

        public static T? TryResolveOrNull<T>(UnityObjectHandleTable handles, RilsRawValue value) where T : UnityObject
        {
            return handles.TryResolve(value.AsHostHandle(handles.SessionId), out T? target) ? target : null;
        }

        public static RilsRawValue BoxRaw(UnityObjectHandleTable handles, UnityObject value)
        {
            if (ReferenceEquals(value, null))
            {
                throw new InvalidOperationException(
                    "Unity API returned null where a host handle was required.");
            }
            return RilsRawValue.From(handles.Acquire(value));
        }

        public static RilsRawValue BoxOptionalRaw(UnityObjectHandleTable handles, UnityObject? value)
        {
            if (value == null) return RilsRawValue.NullHandle;
            return RilsRawValue.From(handles.Acquire(value));
        }

        public static Type ResolveHostType(Dictionary<ulong, Type> hostTypes, ulong typeId)
        {
            if (!hostTypes.TryGetValue(typeId, out Type? type))
            {
                throw new InvalidOperationException($"Unknown Rils host type id 0x{typeId:X16}.");
            }
            return type;
        }
    }
}
