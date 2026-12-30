#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Rils.CSharp;

namespace Rils.Unity.Editor
{
    internal static class UnityBindingCSharpEmitter
    {
        private sealed class ResolvedSpecialization
        {
            internal ResolvedSpecialization(
                RilsHostGenericInstantiation instantiation,
                UnityBindingMember member,
                Type[] clrTypeArguments)
            {
                Instantiation = instantiation;
                Member = member;
                ClrTypeArguments = clrTypeArguments;
            }

            internal RilsHostGenericInstantiation Instantiation { get; }
            internal UnityBindingMember Member { get; }
            internal Type[] ClrTypeArguments { get; }
        }

        internal static IReadOnlyDictionary<string, string> Emit(
            UnityBindingScan scan,
            RilsHostUsageReport? usage = null,
            bool treeShakeNonGeneric = false)
        {
            // Monomorphized generic templates have no type-erased C# handler; they are realized
            // via RilsGenericSpecializations.g.cs (static) or RilsEditorDynamicHostBinder (Editor).
            List<UnityBindingMember> eligibleMembers = scan.Members
                .Where(member => !member.IsGeneric || member.GenericDispatchMode == RilsHostGenericDispatchMode.TypeErased)
                .ToList();

            List<UnityBindingMember> emittedMembers;
            if (treeShakeNonGeneric)
            {
                HashSet<ulong> usedIds = CollectUsedStaticMemberIds(scan, usage);
                emittedMembers = eligibleMembers
                    .Where(member => usedIds.Contains(
                        RilsHostStableId.FromCanonicalName(member.Report.assembly + ":" + member.Report.managedMember)))
                    .ToList();
            }
            else
            {
                emittedMembers = eligibleMembers;
            }

            List<ResolvedSpecialization> specializations = ResolveMonomorphizedSpecializations(scan, usage);

            var output = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["RilsGeneratedBindings.asmdef"] = Asmdef(scan),
                ["RilsGeneratedBindingCatalog.g.cs"] = Catalog(scan, emittedMembers, specializations),
            };
            Dictionary<Type, UnityBindingMember[]> membersByType = emittedMembers
                .GroupBy(member => member.DeclaringType)
                .ToDictionary(group => group.Key, group => group.ToArray());
            foreach (Type type in scan.Types
                         .Where(pair => pair.Value.transport == "InlineValue" || membersByType.ContainsKey(pair.Key))
                         .Select(pair => pair.Key)
                         .OrderBy(ManagedTypeName, StringComparer.Ordinal))
            {
                output[ClassName(type) + ".g.cs"] = TypeBindings(
                    type,
                    scan.Types[type],
                    membersByType.TryGetValue(type, out UnityBindingMember[]? members)
                        ? members
                        : Array.Empty<UnityBindingMember>(),
                    scan.Types);
            }
            if (specializations.Count > 0)
            {
                output["RilsGenericSpecializations.g.cs"] = GenericSpecializations(specializations, scan.Types);
            }
            return output;
        }

        private static HashSet<ulong> CollectUsedStaticMemberIds(
            UnityBindingScan scan,
            RilsHostUsageReport? usage)
        {
            var used = new HashSet<ulong>();
            if (usage == null || usage.IsEmpty)
            {
                return used;
            }
            if (usage.functions != null)
            {
                foreach (RilsHostFunctionUsage fn in usage.functions)
                {
                    UnityBindingMember? member = RilsEditorDynamicHostBinder.ResolveNonGenericMember(scan, fn);
                    if (member != null)
                    {
                        used.Add(RilsHostStableId.FromCanonicalName(
                            member.Report.assembly + ":" + member.Report.managedMember));
                    }
                }
            }
            if (usage.generic_instantiations != null)
            {
                foreach (RilsHostGenericInstantiation inst in usage.generic_instantiations)
                {
                    if (inst.monomorphized) continue;
                    UnityBindingMember? member = RilsEditorDynamicHostBinder.ResolveGenericMember(scan, inst);
                    if (member != null)
                    {
                        used.Add(RilsHostStableId.FromCanonicalName(
                            member.Report.assembly + ":" + member.Report.managedMember));
                    }
                }
            }
            return used;
        }

        private static List<ResolvedSpecialization> ResolveMonomorphizedSpecializations(
            UnityBindingScan scan,
            RilsHostUsageReport? usage)
        {
            var result = new List<ResolvedSpecialization>();
            if (usage?.generic_instantiations == null || usage.generic_instantiations.Count == 0)
            {
                return result;
            }

            var clrTypeByRils = BuildClrTypeLookup(scan);
            var seenIds = new HashSet<ulong>();

            foreach (RilsHostGenericInstantiation inst in usage.generic_instantiations
                         .Where(i => i != null && i.monomorphized)
                         .OrderBy(RilsHostUsageStore.SpecializedCanonicalKey, StringComparer.Ordinal))
            {
                ulong id = RilsHostUsageStore.SpecializedFunctionId(inst);
                if (!seenIds.Add(id)) continue;

                UnityBindingMember? member = RilsEditorDynamicHostBinder.ResolveGenericMember(scan, inst);
                if (member == null) continue;

                if (inst.type_arguments == null || inst.type_arguments.Count == 0) continue;
                var clrArgs = new Type[inst.type_arguments.Count];
                bool resolvedAll = true;
                for (int i = 0; i < inst.type_arguments.Count; i++)
                {
                    if (!clrTypeByRils.TryGetValue(inst.type_arguments[i], out Type? clrType))
                    {
                        resolvedAll = false;
                        break;
                    }
                    clrArgs[i] = clrType;
                }
                if (!resolvedAll) continue;

                result.Add(new ResolvedSpecialization(inst, member, clrArgs));
            }
            return result;
        }

        private static Dictionary<string, Type> BuildClrTypeLookup(UnityBindingScan scan)
        {
            var map = new Dictionary<string, Type>(StringComparer.Ordinal)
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
            foreach (KeyValuePair<Type, UnityBindingTypeReport> pair in scan.Types)
            {
                if (pair.Value.transport == "StaticModule") continue;
                map[pair.Value.rilsType] = pair.Key;
            }
            return map;
        }

        private static string Asmdef(UnityBindingScan scan)
        {
            var references = new List<string> { "Rils.CSharp", "RilsForUnity.Runtime" };
            var seen = new HashSet<string>(references, StringComparer.Ordinal);
            foreach (string assemblyName in scan.Report.assemblies.OrderBy(name => name, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(assemblyName) || !seen.Add(assemblyName))
                {
                    continue;
                }
                if (UnityBindingAssemblyCatalog.IsAsmdefAssembly(assemblyName))
                {
                    references.Add(assemblyName);
                }
            }

            string refList = string.Join(", ", references.Select(name => "\"" + Escape(name) + "\""));
            return
                "{\n" +
                "    \"name\": \"RilsGeneratedBindings\",\n" +
                "    \"rootNamespace\": \"RilsForUnity.Generated\",\n" +
                "    \"references\": [" + refList + "],\n" +
                "    \"autoReferenced\": true,\n" +
                "    \"noEngineReferences\": false\n" +
                "}\n";
        }

        private static string Catalog(
            UnityBindingScan scan,
            IReadOnlyList<UnityBindingMember> emittedMembers,
            IReadOnlyList<ResolvedSpecialization> specializations)
        {
            var source = Header();
            source.AppendLine("    public static class RilsGeneratedBindingCatalog");
            source.AppendLine("    {");
            source.AppendLine("        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.BeforeSceneLoad)]");
            source.AppendLine("        private static void Install() => UnityGeneratedBindingRegistry.Install(");
            source.AppendLine("            \"rils.unity.generated\", RegisterAll, AllowAllCapabilities, TryFormat);");
            source.AppendLine();
            source.AppendLine("        public static void RegisterAll(RilsHostRegistry registry, UnityObjectHandleTable handles)");
            source.AppendLine("        {");
            source.AppendLine("            if (registry == null) throw new ArgumentNullException(nameof(registry));");
            source.AppendLine("            if (handles == null) throw new ArgumentNullException(nameof(handles));");
            foreach (UnityBindingTypeReport type in scan.Types
                         .Where(pair => pair.Value.transport != "StaticModule")
                         .OrderBy(pair => UnityBindingManifestEmitter.InheritanceDepth(pair.Key))
                         .ThenBy(pair => pair.Value.rilsType, StringComparer.Ordinal)
                         .Select(pair => pair.Value))
            {
                source.Append("            registry.Register(")
                    .Append(TypeDescriptorExpression(type)).AppendLine(");");
            }
            foreach (Type type in emittedMembers.Select(member => member.DeclaringType)
                         .Distinct().OrderBy(ManagedTypeName, StringComparer.Ordinal))
            {
                source.Append("            ").Append(ClassName(type))
                    .AppendLine(".Register(registry, handles);");
            }
            if (specializations.Count > 0)
            {
                source.AppendLine("            RilsGenericSpecializationsBindings.Register(registry, handles);");
            }
            RilsHostConstArgRewrite[] constArgRewrites = UnityBindingManifestEmitter.DiscoverConstArgRewrites(emittedMembers);
            if (constArgRewrites.Length > 0)
            {
                source.AppendLine("            registry.RegisterConstArgRewrites(new RilsHostConstArgRewrite[]");
                source.AppendLine("            {");
                for (int i = 0; i < constArgRewrites.Length; i++)
                {
                    RilsHostConstArgRewrite rule = constArgRewrites[i];
                    source.Append("                new RilsHostConstArgRewrite(")
                        .Append(rule.SourceFunctionId).Append("UL, ")
                        .Append(rule.TargetFunctionId).Append("UL, ")
                        .Append(rule.ResolverFunctionId).Append("UL, ")
                        .Append(rule.ArgIndex).AppendLine("),");
                }
                source.AppendLine("            });");
            }
            RilsHostCallFusionRule[] callFusions = UnityBindingManifestEmitter.DiscoverCallFusions(emittedMembers);
            if (callFusions.Length > 0)
            {
                source.AppendLine("            registry.RegisterCallFusions(new RilsHostCallFusionRule[]");
                source.AppendLine("            {");
                for (int i = 0; i < callFusions.Length; i++)
                {
                    RilsHostCallFusionRule rule = callFusions[i];
                    source.Append("                new RilsHostCallFusionRule(RilsHostCallFusionKind.")
                        .Append(rule.Kind).Append(", ")
                        .Append(rule.FirstFunctionId).Append("UL, ")
                        .Append(rule.SecondFunctionId).Append("UL, ")
                        .Append(rule.CombineFunctionId).Append("UL, ")
                        .Append(rule.TargetFunctionId).Append("UL, ")
                        .Append(rule.OrderInsensitive ? "true" : "false").AppendLine("),");
                }
                source.AppendLine("            });");
            }
            source.AppendLine("        }");
            source.AppendLine();
            source.AppendLine("        public static void AllowAllCapabilities(RilsHostRegistry registry)");
            source.AppendLine("        {");
            var capabilities = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string assembly in scan.Report.assemblies)
            {
                if (!string.IsNullOrWhiteSpace(assembly))
                {
                    capabilities.Add(
                        "unity.generated." +
                        UnityBindingManifestEmitter.SafeFileName(assembly).ToLowerInvariant());
                }
            }
            foreach (UnityBindingMember member in emittedMembers)
            {
                capabilities.Add(Capability(member));
            }
            foreach (ResolvedSpecialization spec in specializations)
            {
                if (!string.IsNullOrWhiteSpace(spec.Instantiation.capability))
                {
                    capabilities.Add(spec.Instantiation.capability);
                }
            }
            foreach (string capability in capabilities)
            {
                source.Append("            registry.AllowCapability(\"")
                    .Append(Escape(capability)).AppendLine("\");");
            }
            source.AppendLine("        }");
            source.AppendLine();
            source.AppendLine("        public static string? TryFormat(string logicalType, RilsValue value, RilsHostFormatSpec spec, UnityObjectHandleTable handles)");
            source.AppendLine("        {");
            source.AppendLine("            _ = spec;");
            source.AppendLine("            switch (logicalType)");
            source.AppendLine("            {");
            foreach (KeyValuePair<Type, UnityBindingTypeReport> pair in scan.Types
                         .Where(pair => pair.Value.transport != "StaticModule")
                         .OrderBy(pair => pair.Value.rilsType, StringComparer.Ordinal))
            {
                string managedValue = pair.Value.transport == "InlineValue"
                    ? ClassName(pair.Key) + ".Read(value)"
                    : pair.Value.transport == "Enum"
                        ? ReadEnumValue(pair.Key, "value")
                        : "RilsGeneratedBindingSupport.Resolve<" + ManagedTypeName(pair.Key) + ">(handles, value)";
                source.Append("                case \"").Append(Escape(pair.Value.rilsType))
                    .Append("\": return ").Append(managedValue).AppendLine(".ToString();");
            }
            source.AppendLine("                default: return null;");
            source.AppendLine("            }");
            source.AppendLine("        }");
            source.AppendLine("    }");
            source.AppendLine();
            source.AppendLine("    internal static class RilsGeneratedBindingSupport");
            source.AppendLine("    {");
            source.AppendLine("        internal static T Resolve<T>(UnityObjectHandleTable handles, RilsValue value) where T : UnityEngine.Object");
            source.AppendLine("        {");
            source.AppendLine("            if (!handles.TryResolve(value.AsHostHandle(handles.SessionId), out T? target))");
            source.AppendLine("                throw new InvalidOperationException($\"Rils host handle does not reference a live {typeof(T).FullName}.\");");
            source.AppendLine("            return target!;");
            source.AppendLine("        }");
            source.AppendLine();
            source.AppendLine("        internal static T Resolve<T>(UnityObjectHandleTable handles, RilsRawValue value) where T : UnityEngine.Object");
            source.AppendLine("        {");
            source.AppendLine("            if (!handles.TryResolve(value.AsHostHandle(handles.SessionId), out T? target))");
            source.AppendLine("                throw new InvalidOperationException($\"Rils host handle does not reference a live {typeof(T).FullName}.\");");
            source.AppendLine("            return target!;");
            source.AppendLine("        }");
            source.AppendLine();
            source.AppendLine("        internal static T? TryResolveOrNull<T>(UnityObjectHandleTable handles, RilsRawValue value) where T : UnityEngine.Object");
            source.AppendLine("        {");
            source.AppendLine("            return handles.TryResolve(value.AsHostHandle(handles.SessionId), out T? target) ? target : null;");
            source.AppendLine("        }");
            source.AppendLine();
            source.AppendLine("        internal static RilsValue Box(UnityObjectHandleTable handles, UnityEngine.Object value)");
            source.AppendLine("        {");
            source.AppendLine("            if (value == null) throw new InvalidOperationException(\"Unity API returned null where a host handle was required.\");");
            source.AppendLine("            return RilsValue.From(handles.Acquire(value));");
            source.AppendLine("        }");
            source.AppendLine();
            source.AppendLine("        internal static RilsRawValue BoxRaw(UnityObjectHandleTable handles, UnityEngine.Object value)");
            source.AppendLine("        {");
            source.AppendLine("            if (ReferenceEquals(value, null)) throw new InvalidOperationException(\"Unity API returned null where a host handle was required.\");");
            source.AppendLine("            return RilsRawValue.From(handles.Acquire(value));");
            source.AppendLine("        }");
            source.AppendLine();
            source.AppendLine("        internal static RilsRawValue BoxOptionalRaw(UnityObjectHandleTable handles, UnityEngine.Object? value)");
            source.AppendLine("        {");
            source.AppendLine("            if (value == null) return RilsRawValue.NullHandle;");
            source.AppendLine("            return RilsRawValue.From(handles.Acquire(value));");
            source.AppendLine("        }");
            source.AppendLine();
            source.AppendLine("        private static readonly System.Collections.Generic.Dictionary<ulong, Type> s_hostTypes =");
            source.AppendLine("            new System.Collections.Generic.Dictionary<ulong, Type>");
            source.AppendLine("            {");
            foreach (KeyValuePair<Type, UnityBindingTypeReport> pair in scan.Types
                         .Where(pair => pair.Value.transport == "HostHandle")
                         .OrderBy(pair => pair.Value.rilsType, StringComparer.Ordinal))
            {
                source.Append("                { RilsHostStableId.FromCanonicalName(\"")
                    .Append(Escape(pair.Value.rilsType))
                    .Append("\"), typeof(")
                    .Append(ManagedTypeName(pair.Key))
                    .AppendLine(") },");
            }
            source.AppendLine("            };");
            source.AppendLine();
            source.AppendLine("        internal static Type ResolveHostType(ulong typeId)");
            source.AppendLine("        {");
            source.AppendLine("            if (!s_hostTypes.TryGetValue(typeId, out Type? type))");
            source.AppendLine("                throw new InvalidOperationException($\"Unknown Rils host type id 0x{typeId:X16}.\");");
            source.AppendLine("            return type;");
            source.AppendLine("        }");
            source.AppendLine("    }");
            source.AppendLine("}");
            return source.ToString();
        }

        private static string TypeBindings(
            Type managedType,
            UnityBindingTypeReport owner,
            IReadOnlyList<UnityBindingMember> members,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            var source = Header();
            string className = ClassName(managedType);
            source.Append("    internal static class ").AppendLine(className);
            source.AppendLine("    {");
            source.AppendLine("        internal static void Register(RilsHostRegistry registry, UnityObjectHandleTable handles)");
            source.AppendLine("        {");
            foreach (UnityBindingMember member in members)
            {
                source.AppendLine("            registry.Register(RilsHostFunction.FromRaw(");
                source.Append("                ").Append(DescriptorExpression(member, types)).AppendLine(",");
                source.AppendLine("                arguments =>");
                source.AppendLine("                {");
                AppendInvocation(source, member, types);
                source.AppendLine("                }));");
            }
            source.AppendLine("        }");
            if (owner.transport == "InlineValue") AppendInlineTransport(source, managedType);
            source.AppendLine("    }");
            source.AppendLine("}");
            return source.ToString();
        }

        private static void AppendInvocation(
            StringBuilder source,
            UnityBindingMember binding,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            if (binding.Accessor == UnityBindingAccessor.ObjectIsValid)
            {
                source.AppendLine("                    return RilsRawValue.From(handles.IsAlive(arguments[0].AsHostHandle(handles.SessionId)));");
                return;
            }

            int argumentIndex = 0;
            string? receiver = null;
            bool isStatic = IsStatic(binding);
            if (!isStatic && binding.Accessor != UnityBindingAccessor.Constructor)
            {
                receiver = ReadValue(binding.DeclaringType, argumentIndex++, types);
                source.Append("                    ").Append(ManagedTypeName(binding.DeclaringType))
                    .Append(" receiver = ").Append(receiver).AppendLine(";");
                receiver = "receiver";
            }

            string invocation;
            Type returnType;
            switch (binding.Accessor)
            {
                case UnityBindingAccessor.Constructor:
                    var constructor = (ConstructorInfo)binding.Member;
                    invocation = "new " + ManagedTypeName(constructor.DeclaringType!) + "(" +
                                 Arguments(constructor.GetParameters(), ref argumentIndex, types) + ")";
                    returnType = constructor.DeclaringType!;
                    break;
                case UnityBindingAccessor.Method:
                    var method = (MethodInfo)binding.Member;
                    string target = method.IsStatic ? ManagedTypeName(method.DeclaringType!) : receiver!;
                    if (binding.CompanionTypeMethod != null)
                    {
                        ParameterInfo[] genericParams = method.GetParameters();
                        int inputCount = binding.OutParamIndex >= 0 ? genericParams.Length - 1 : genericParams.Length;
                        int typeIdArgIndex = argumentIndex + inputCount;
                        source.Append("                    Type targetType = RilsGeneratedBindingSupport.ResolveHostType(arguments[")
                            .Append(typeIdArgIndex).AppendLine("].AsU64());");
                        if (binding.OutParamIndex >= 0)
                        {
                            ParameterInfo[] compParams = binding.CompanionTypeMethod.GetParameters();
                            int compOutIdx = Array.FindIndex(compParams, p => p.IsOut && p.ParameterType.IsByRef);
                            var callArgs = new List<string>(compParams.Length);
                            for (int i = 0; i < compParams.Length; i++)
                            {
                                if (i == binding.CompanionTypeArgIndex)
                                    callArgs.Add("targetType");
                                else if (i == compOutIdx)
                                    callArgs.Add("out var __rilsOut");
                                else
                                    callArgs.Add(ReadValue(compParams[i].ParameterType, argumentIndex++, types));
                            }
                            string genericInvocation = target + ".@" + binding.CompanionTypeMethod.Name +
                                                       "(" + string.Join(", ", callArgs) + ")";
                            source.Append("                    return ").Append(genericInvocation)
                                .AppendLine(" ? RilsGeneratedBindingSupport.BoxOptionalRaw(handles, __rilsOut) : RilsRawValue.NullHandle;");
                            return;
                        }
                        else
                        {
                            var callArgs = new List<string>(genericParams.Length + 1);
                            for (int i = 0; i < genericParams.Length; i++)
                            {
                                callArgs.Add(ReadValue(genericParams[i].ParameterType, argumentIndex++, types));
                            }
                            callArgs.Insert(binding.CompanionTypeArgIndex, "targetType");
                            string genericInvocation = target + ".@" + binding.CompanionTypeMethod.Name +
                                                       "(" + string.Join(", ", callArgs) + ")";
                            string boxMethod = binding.ReturnOptional ? "BoxOptionalRaw" : "BoxRaw";
                            source.Append("                    return RilsGeneratedBindingSupport.")
                                .Append(boxMethod).Append("(handles, ").Append(genericInvocation).AppendLine(");");
                            return;
                        }
                    }
                    if (binding.OutParamIndex >= 0)
                    {
                        ParameterInfo[] methodParams = method.GetParameters();
                        Type outElemType = methodParams[binding.OutParamIndex].ParameterType.GetElementType()!;
                        string argsSyntax = ArgumentsWithOut(methodParams, binding.OutParamIndex, ref argumentIndex, types);
                        string outCall = target + ".@" + method.Name + "(" + argsSyntax + ")";
                        bool isHandleOut = typeof(UnityEngine.Object).IsAssignableFrom(outElemType);
                        string someExpr = WriteValue(outElemType, "__rilsOut", types, returnOptional: isHandleOut);
                        string noneExpr = isHandleOut ? "RilsRawValue.NullHandle" : "RilsRawValue.None";
                        source.Append("                    return ").Append(outCall)
                            .Append(" ? ").Append(someExpr).Append(" : ").Append(noneExpr).AppendLine(";");
                        return;
                    }
                    invocation = target + ".@" + method.Name + "(" +
                                 Arguments(method.GetParameters(), ref argumentIndex, types) + ")";
                    returnType = method.ReturnType;
                    break;
                case UnityBindingAccessor.Operator:
                    var opMethod = (MethodInfo)binding.Member;
                    invocation = FormatOperatorExpression(opMethod.Name, opMethod.GetParameters(), ref argumentIndex, types);
                    returnType = opMethod.ReturnType;
                    break;
                case UnityBindingAccessor.FieldGet:
                    var getField = (FieldInfo)binding.Member;
                    invocation = (getField.IsStatic ? ManagedTypeName(getField.DeclaringType!) : receiver!) +
                                 ".@" + getField.Name;
                    returnType = getField.FieldType;
                    break;
                case UnityBindingAccessor.FieldSet:
                    var setField = (FieldInfo)binding.Member;
                    invocation = (setField.IsStatic ? ManagedTypeName(setField.DeclaringType!) : receiver!) +
                                 ".@" + setField.Name + " = " +
                                 ReadValue(setField.FieldType, argumentIndex, types);
                    returnType = typeof(void);
                    break;
                case UnityBindingAccessor.PropertyGet:
                    var getProperty = (PropertyInfo)binding.Member;
                    invocation = (getProperty.GetMethod!.IsStatic
                                     ? ManagedTypeName(getProperty.DeclaringType!)
                                     : receiver!) + ".@" + getProperty.Name;
                    returnType = getProperty.PropertyType;
                    break;
                case UnityBindingAccessor.PropertySet:
                    var setProperty = (PropertyInfo)binding.Member;
                    invocation = (setProperty.SetMethod!.IsStatic
                                     ? ManagedTypeName(setProperty.DeclaringType!)
                                     : receiver!) + ".@" + setProperty.Name + " = " +
                                 ReadValue(setProperty.PropertyType, argumentIndex, types);
                    returnType = typeof(void);
                    break;
                case UnityBindingAccessor.PropertyRmwAdd:
                    var addProperty = (PropertyInfo)binding.Member;
                    invocation = receiver! + ".@" + addProperty.Name + " += " +
                                 ReadValue(addProperty.PropertyType, argumentIndex, types);
                    returnType = typeof(void);
                    break;
                case UnityBindingAccessor.PropertyRmwSub:
                    var subProperty = (PropertyInfo)binding.Member;
                    invocation = receiver! + ".@" + subProperty.Name + " -= " +
                                 ReadValue(subProperty.PropertyType, argumentIndex, types);
                    returnType = typeof(void);
                    break;
                case UnityBindingAccessor.ObjectTryCast:
                    source.Append("                    Type targetType = RilsGeneratedBindingSupport.ResolveHostType(arguments[")
                        .Append(argumentIndex).AppendLine("].AsU64());");
                    source.AppendLine("                    return targetType.IsInstanceOfType(receiver) ? arguments[0] : RilsRawValue.NullHandle;");
                    return;
                case UnityBindingAccessor.ObjectIsType:
                    source.Append("                    Type targetType = RilsGeneratedBindingSupport.ResolveHostType(arguments[")
                        .Append(argumentIndex).AppendLine("].AsU64());");
                    source.AppendLine("                    return RilsRawValue.From(targetType.IsInstanceOfType(receiver));");
                    return;
                default: throw new InvalidOperationException("Unsupported binding accessor.");
            }

            if (returnType == typeof(void))
            {
                source.Append("                    ").Append(invocation).AppendLine(";");
                source.AppendLine("                    return RilsRawValue.Unit;");
            }
            else
            {
                source.Append("                    return ").Append(WriteValue(returnType, invocation, types, binding.ReturnOptional))
                    .AppendLine(";");
            }
        }

        private static string Arguments(
            IReadOnlyList<ParameterInfo> parameters,
            ref int argumentIndex,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            IReadOnlyList<string>? rilsParameters = null)
        {
            var values = new string[parameters.Count];
            for (int index = 0; index < parameters.Count; index++)
            {
                int currentArg = argumentIndex++;
                bool stringAsStrRef = rilsParameters == null || currentArg >= rilsParameters.Count
                    ? true
                    : string.Equals(rilsParameters[currentArg], "&str", StringComparison.Ordinal);
                values[index] = ReadValue(parameters[index].ParameterType, currentArg, types, stringAsStrRef);
            }
            return string.Join(", ", values);
        }

        private static string ArgumentsWithOut(
            IReadOnlyList<ParameterInfo> parameters,
            int outParamIndex,
            ref int argumentIndex,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            IReadOnlyList<string>? rilsParameters = null)
        {
            var values = new string[parameters.Count];
            for (int index = 0; index < parameters.Count; index++)
            {
                if (index == outParamIndex)
                {
                    values[index] = "out var __rilsOut";
                    continue;
                }
                int currentArg = argumentIndex++;
                bool stringAsStrRef = rilsParameters == null || currentArg >= rilsParameters.Count
                    ? true
                    : string.Equals(rilsParameters[currentArg], "&str", StringComparison.Ordinal);
                values[index] = ReadValue(parameters[index].ParameterType, currentArg, types, stringAsStrRef);
            }
            return string.Join(", ", values);
        }

        private static string FormatOperatorExpression(
            string opMethodName,
            ParameterInfo[] parameters,
            ref int argumentIndex,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            if (opMethodName == "op_UnaryNegation")
            {
                string operand = ReadValue(parameters[0].ParameterType, argumentIndex++, types);
                return "(-(" + operand + "))";
            }
            bool safeUnityNullEquality = opMethodName == "op_Equality" || opMethodName == "op_Inequality";
            string left = ReadValue(parameters[0].ParameterType, argumentIndex++, types, safeUnityNull: safeUnityNullEquality);
            string right = ReadValue(parameters[1].ParameterType, argumentIndex++, types, safeUnityNull: safeUnityNullEquality);
            string op = opMethodName switch
            {
                "op_Addition" => "+",
                "op_Subtraction" => "-",
                "op_Multiply" => "*",
                "op_Division" => "/",
                "op_Equality" => "==",
                "op_Inequality" => "!=",
                _ => throw new InvalidOperationException($"Unsupported operator '{opMethodName}'."),
            };
            return "((" + left + ") " + op + " (" + right + "))";
        }

        private static string ReadValue(
            Type type,
            int index,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            bool stringAsStrRef = true,
            bool safeUnityNull = false)
        {
            string value = $"arguments[{index}]";
            if (type == typeof(bool)) return value + ".AsBool()";
            if (type == typeof(sbyte)) return value + ".AsI8()";
            if (type == typeof(short)) return value + ".AsI16()";
            if (type == typeof(int)) return value + ".AsI32()";
            if (type == typeof(long)) return value + ".AsI64()";
            if (type == typeof(byte)) return value + ".AsU8()";
            if (type == typeof(ushort)) return value + ".AsU16()";
            if (type == typeof(uint)) return value + ".AsU32()";
            if (type == typeof(ulong)) return value + ".AsU64()";
            if (type == typeof(float)) return value + ".AsF32()";
            if (type == typeof(double)) return value + ".AsF64()";
            if (type == typeof(char)) return "checked((char)" + value + ".AsChar().Value)";
            if (type == typeof(string)) return stringAsStrRef ? value + ".AsStrRef()" : value + ".AsString()";
            UnityBindingTypeReport mapped = types[type];
            if (mapped.transport == "Enum") return ReadEnumValue(type, value);
            if (mapped.transport == "InlineValue") return ClassName(type) + ".Read(" + value + ")";
            return (safeUnityNull ? "RilsGeneratedBindingSupport.TryResolveOrNull<" : "RilsGeneratedBindingSupport.Resolve<") +
                   ManagedTypeName(type) + ">(handles, " + value + ")";
        }

        private static string WriteValue(
            Type type,
            string expression,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            bool returnOptional = false)
        {
            if (type == typeof(string))
                return "RilsRawValue.From((" + expression + ") ?? string.Empty)";
            if (type == typeof(bool) || type == typeof(sbyte) || type == typeof(short) ||
                type == typeof(int) || type == typeof(long) || type == typeof(byte) ||
                type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong) ||
                type == typeof(float) || type == typeof(double) || type == typeof(char))
                return "RilsRawValue.From(" + expression + ")";
            UnityBindingTypeReport mapped = types[type];
            if (mapped.transport == "Enum")
                return "RilsRawValue.From((" + ManagedTypeName(Enum.GetUnderlyingType(type)) + ")(" +
                       expression + "))";
            if (mapped.transport == "InlineValue")
                return ClassName(type) + ".WriteRaw(" + expression + ")";
            return returnOptional
                ? "RilsGeneratedBindingSupport.BoxOptionalRaw(handles, " + expression + ")"
                : "RilsGeneratedBindingSupport.BoxRaw(handles, " + expression + ")";
        }

        private static void AppendInlineTransport(StringBuilder source, Type type)
        {
            FlattenedField[] fields = FlattenFields(type).ToArray();
            bool allF32 = fields.Length >= 2 && fields.Length <= 4 &&
                          fields.All(field => field.Type == typeof(float));

            source.AppendLine();
            source.Append("        internal static ").Append(ManagedTypeName(type))
                .AppendLine(" Read(RilsValue value)");
            source.AppendLine("        {");
            source.AppendLine("            var reader = new RilsInlineValueReader(value.AsInlineValue());");
            source.Append("            var result = new ").Append(ManagedTypeName(type)).AppendLine("();");
            foreach (FlattenedField field in fields)
            {
                source.Append("            result.").Append(field.Path)
                    .Append(" = reader.").Append(ReadMethod(field.Type)).AppendLine("();");
            }
            source.AppendLine("            return result;");
            source.AppendLine("        }");
            source.AppendLine();
            source.Append("        internal static ").Append(ManagedTypeName(type))
                .AppendLine(" Read(RilsRawValue value)");
            source.AppendLine("        {");
            if (allF32)
            {
                source.Append("            var result = new ").Append(ManagedTypeName(type)).AppendLine("();");
                for (int i = 0; i < fields.Length; i++)
                {
                    source.Append("            result.").Append(fields[i].Path)
                        .Append(" = value.GetInlineF32_").Append(i).AppendLine("();");
                }
                source.AppendLine("            return result;");
            }
            else
            {
                source.AppendLine("            var reader = new RilsInlineValueReader(value.AsInlineValue());");
                source.Append("            var result = new ").Append(ManagedTypeName(type)).AppendLine("();");
                foreach (FlattenedField field in fields)
                {
                    source.Append("            result.").Append(field.Path)
                        .Append(" = reader.").Append(ReadMethod(field.Type)).AppendLine("();");
                }
                source.AppendLine("            return result;");
            }
            source.AppendLine("        }");
            source.AppendLine();
            source.Append("        internal static RilsRawValue WriteRaw(").Append(ManagedTypeName(type))
                .AppendLine(" value)");
            source.AppendLine("        {");
            if (allF32)
            {
                string args = string.Join(", ", fields.Select(field => "value." + field.Path));
                source.Append("            return RilsRawValue.FromInlineF32(").Append(args).AppendLine(");");
            }
            else
            {
                source.AppendLine("            var writer = new RilsInlineValueWriter();");
                foreach (FlattenedField field in fields)
                {
                    source.Append("            writer.").Append(WriteMethod(field.Type)).Append("(value.")
                        .Append(field.Path).AppendLine(");");
                }
                source.AppendLine("            return RilsRawValue.From(writer.Build());");
            }
            source.AppendLine("        }");
        }

        private static IEnumerable<FlattenedField> FlattenFields(Type type) =>
            FlattenFields(type, string.Empty);

        private static IEnumerable<FlattenedField> FlattenFields(Type type, string prefix)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Instance)
                         .OrderBy(field => field.MetadataToken))
            {
                string path = prefix + "@" + field.Name;
                if (ScalarSuffix(field.FieldType) != null)
                    yield return new FlattenedField(path, field.FieldType);
                else
                {
                    foreach (FlattenedField nested in FlattenFields(field.FieldType, path + "."))
                        yield return nested;
                }
            }
        }

        private sealed class FlattenedField
        {
            internal FlattenedField(string path, Type type)
            {
                Path = path;
                Type = type;
            }
            internal string Path { get; }
            internal Type Type { get; }
        }

        private static string ReadMethod(Type type) => "Read" + ScalarSuffix(type);
        private static string WriteMethod(Type type) => "Write" + ScalarSuffix(type);

        private static string? ScalarSuffix(Type type)
        {
            if (type == typeof(bool)) return "Bool";
            if (type == typeof(sbyte)) return "I8";
            if (type == typeof(short)) return "I16";
            if (type == typeof(int)) return "I32";
            if (type == typeof(long)) return "I64";
            if (type == typeof(byte)) return "U8";
            if (type == typeof(ushort)) return "U16";
            if (type == typeof(uint)) return "U32";
            if (type == typeof(ulong)) return "U64";
            if (type == typeof(float)) return "F32";
            if (type == typeof(double)) return "F64";
            return null;
        }

        private static string GenericSpecializations(
            IReadOnlyList<ResolvedSpecialization> specializations,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            var source = Header();
            source.AppendLine("    internal static class RilsGenericSpecializationsBindings");
            source.AppendLine("    {");
            source.AppendLine("        internal static void Register(RilsHostRegistry registry, UnityObjectHandleTable handles)");
            source.AppendLine("        {");
            foreach (ResolvedSpecialization spec in specializations)
            {
                RilsHostGenericInstantiation inst = spec.Instantiation;
                string canonicalKey = RilsHostUsageStore.SpecializedCanonicalKey(inst);
                string capability = string.IsNullOrWhiteSpace(inst.capability)
                    ? Capability(spec.Member)
                    : inst.capability;
                string paramExprs = string.Join(", ",
                    (inst.parameters ?? new List<string>()).Select(p => ParameterExpression(p, types)));
                string descriptorExpr =
                    "new RilsHostFunctionDescriptor(" +
                    "RilsHostStableId.FromCanonicalName(\"" + Escape(canonicalKey) + "\"), " +
                    "\"" + Escape(inst.specialized_symbol) + "\", " +
                    "\"" + Escape(capability) + "\", " +
                    ParameterExpression(inst.return_type, types) + ", " +
                    "new RilsHostParameter[] { " + paramExprs + " }, " +
                    "receiver: RilsHostReceiver.None, " +
                    "managedMemberName: \"" + Escape(canonicalKey) + "\")";

                source.AppendLine("            registry.Register(RilsHostFunction.FromRaw(");
                source.Append("                ").Append(descriptorExpr).AppendLine(",");
                source.AppendLine("                arguments =>");
                source.AppendLine("                {");
                if (spec.Member.Accessor == UnityBindingAccessor.ObjectTryCast)
                {
                    source.AppendLine("                    global::UnityEngine.Object receiver = RilsGeneratedBindingSupport.Resolve<global::UnityEngine.Object>(handles, arguments[0]);");
                    source.Append("                    return receiver is ")
                        .Append(ManagedTypeName(spec.ClrTypeArguments[0]))
                        .AppendLine(" ? arguments[0] : RilsRawValue.NullHandle;");
                }
                else if (spec.Member.Accessor == UnityBindingAccessor.ObjectIsType)
                {
                    source.AppendLine("                    global::UnityEngine.Object receiver = RilsGeneratedBindingSupport.Resolve<global::UnityEngine.Object>(handles, arguments[0]);");
                    source.Append("                    return RilsRawValue.From(receiver is ")
                        .Append(ManagedTypeName(spec.ClrTypeArguments[0]))
                        .AppendLine(");");
                }
                else
                {
                    var genericMethod = (MethodInfo)spec.Member.Member;
                    MethodInfo closedMethod = genericMethod.MakeGenericMethod(spec.ClrTypeArguments);
                    AppendMonomorphizedInvocation(
                        source, closedMethod, spec.ClrTypeArguments, inst.parameters, inst.return_type, types,
                        spec.Member.OutParamIndex);
                }
                source.AppendLine("                }));");
            }
            source.AppendLine("        }");
            source.AppendLine("    }");
            source.AppendLine("}");
            return source.ToString();
        }

        private static void AppendMonomorphizedInvocation(
            StringBuilder source,
            MethodInfo closedMethod,
            Type[] clrTypeArgs,
            IReadOnlyList<string>? rilsParameters,
            string mappedReturn,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            int outParamIndex = -1)
        {
            int argumentIndex = 0;
            string target;
            if (closedMethod.IsStatic)
            {
                target = ManagedTypeName(closedMethod.DeclaringType!);
            }
            else
            {
                string receiverExpr = ReadValue(closedMethod.DeclaringType!, argumentIndex++, types);
                source.Append("                    ").Append(ManagedTypeName(closedMethod.DeclaringType!))
                    .Append(" receiver = ").Append(receiverExpr).AppendLine(";");
                target = "receiver";
            }

            string typeArgsSyntax = "<" + string.Join(", ", clrTypeArgs.Select(ManagedTypeName)) + ">";
            if (outParamIndex >= 0)
            {
                ParameterInfo[] closedParams = closedMethod.GetParameters();
                Type outElemType = closedParams[outParamIndex].ParameterType.GetElementType()!;
                string outArgsSyntax = ArgumentsWithOut(closedParams, outParamIndex, ref argumentIndex, types, rilsParameters);
                string outCall = target + ".@" + closedMethod.Name + typeArgsSyntax + "(" + outArgsSyntax + ")";
                bool isHandleOut = typeof(UnityEngine.Object).IsAssignableFrom(outElemType);
                string someExpr = WriteValue(outElemType, "__rilsOut", types, returnOptional: isHandleOut);
                string noneExpr = isHandleOut ? "RilsRawValue.NullHandle" : "RilsRawValue.None";
                source.Append("                    return ").Append(outCall)
                    .Append(" ? ").Append(someExpr).Append(" : ").Append(noneExpr).AppendLine(";");
                return;
            }
            string argsSyntax = Arguments(closedMethod.GetParameters(), ref argumentIndex, types, rilsParameters);
            string invocation = target + ".@" + closedMethod.Name + typeArgsSyntax + "(" + argsSyntax + ")";

            if (closedMethod.ReturnType == typeof(void))
            {
                source.Append("                    ").Append(invocation).AppendLine(";");
                source.AppendLine("                    return RilsRawValue.Unit;");
                return;
            }

            bool returnOptional = mappedReturn.StartsWith("Option<", StringComparison.Ordinal);
            if (returnOptional)
            {
                source.Append("                    return RilsGeneratedBindingSupport.BoxOptionalRaw(handles, ")
                    .Append(invocation).AppendLine(");");
            }
            else
            {
                source.Append("                    return ")
                    .Append(WriteValue(closedMethod.ReturnType, invocation, types))
                    .AppendLine(";");
            }
        }

        private static string DescriptorExpression(
            UnityBindingMember member,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            string canonical = member.Report.assembly + ":" + member.Report.managedMember;
            IReadOnlyList<UnityBindingGenericParamReport> genericParams =
                UnityBindingManifestEmitter.GetGenericParams(member.Report);
            string parameters = string.Join(", ",
                UnityBindingManifestEmitter.SplitParameters(member.Report.mappedParameters)
                    .Select(type => ParameterExpression(type, types, genericParams)));
            string typeParamsArg = genericParams.Count == 0
                ? string.Empty
                : ", typeParameters: new RilsHostTypeParameter[] { " +
                  string.Join(", ", genericParams.Select(tp =>
                      "new RilsHostTypeParameter(\"" + Escape(tp.name) + "\", " +
                      (string.IsNullOrEmpty(tp.baseType) ? "null" : "\"" + Escape(tp.baseType) + "\"") +
                      ", RilsHostTypeConstraint." + UnityBindingManifestEmitter.ParseTypeConstraint(tp.constraint) + ")")) +
                  " }";
            RilsHostFunctionPurity purity = UnityBindingManifestEmitter.ClassifyPurity(member);
            string purityArg = purity == RilsHostFunctionPurity.Impure
                ? string.Empty
                : ", purity: RilsHostFunctionPurity." + purity;
            return "new RilsHostFunctionDescriptor(" +
                   "RilsHostStableId.FromCanonicalName(\"" + Escape(canonical) + "\"), " +
                   "\"" + Escape(member.Report.rilsMember) + "\", " +
                   "\"" + Escape(Capability(member)) + "\", " +
                   ParameterExpression(member.Report.mappedReturn, types, genericParams) + ", " +
                   "new RilsHostParameter[] { " + parameters + " }, " +
                   "receiver: RilsHostReceiver." + UnityBindingManifestEmitter.Receiver(member) + ", " +
                   "managedMemberName: \"" + Escape(canonical) + "\"" +
                   typeParamsArg + purityArg + ")";
        }

        private static string TypeDescriptorExpression(UnityBindingTypeReport type)
        {
            if (type.transport == "HostHandle")
            {
                return "new RilsHostTypeDescriptor(\"" + Escape(type.rilsType) + "\"" +
                       (string.IsNullOrEmpty(type.baseRilsType)
                           ? ")"
                           : ", \"" + Escape(type.baseRilsType) + "\")");
            }
            if (type.transport == "Enum")
            {
                string variants = string.Join(", ", type.enumVariants.Select(variant =>
                    "new RilsHostEnumVariantDescriptor(\"" + Escape(variant.rilsName) + "\", " +
                    variant.rawLow + "UL, " + variant.rawHigh + "UL)"));
                return "RilsHostTypeDescriptor.Enum(\"" + Escape(type.rilsType) + "\", " +
                       "RilsValueTag." + TagName(type.enumUnderlying) + ", " +
                       (type.enumFlags ? "true" : "false") + ", new RilsHostEnumVariantDescriptor[] { " +
                       variants + " })";
            }
            string fields = type.layout.Substring("fields(".Length,
                type.layout.Length - "fields(".Length - 1);
            string values = string.Join(", ", fields.Split(',').Select(field =>
                "RilsHostValueFieldType." + char.ToUpperInvariant(field[0]) + field.Substring(1)));
            return "RilsHostTypeDescriptor.InlineValue(\"" + Escape(type.rilsType) +
                   "\", RilsHostValueLayout.FromFields(" + values + "))";
        }

        private static string ParameterExpression(
            string name,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            IReadOnlyList<UnityBindingGenericParamReport>? typeParams = null)
        {
            var tags = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["()"] = "Unit", ["bool"] = "Bool", ["i8"] = "I8", ["i16"] = "I16",
                ["i32"] = "I32", ["i64"] = "I64", ["u8"] = "U8", ["u16"] = "U16",
                ["u32"] = "U32", ["u64"] = "U64", ["f32"] = "F32", ["f64"] = "F64",
                ["char"] = "Char",
                ["string"] = "String",
                ["&str"] = "StrRef",
            };
            if (name.StartsWith("Option<", StringComparison.Ordinal) && name.EndsWith(">", StringComparison.Ordinal))
            {
                string inner = name.Substring("Option<".Length, name.Length - "Option<".Length - 1).Trim();
                if (typeParams != null)
                {
                    for (int i = 0; i < typeParams.Count; i++)
                    {
                        if (string.Equals(typeParams[i].name, inner, StringComparison.Ordinal))
                        {
                            RilsHostTypeConstraint constraint =
                                UnityBindingManifestEmitter.ParseTypeConstraint(typeParams[i].constraint);
                            return constraint == RilsHostTypeConstraint.InlineValue
                                ? "new RilsHostParameter(RilsValueTag.InlineValue, RilsHostTransferMode.Copy, \"Option<" + Escape(inner) + ">\")"
                                : "RilsHostParameter.OptionalTypeParameter(\"" + Escape(inner) + "\")";
                        }
                    }
                }
                if (tags.TryGetValue(inner, out string? primTag) && primTag != "Unit" && primTag != "StrRef")
                    return "RilsHostParameter.Optional(RilsValueTag." + primTag + ")";
                UnityBindingTypeReport? innerType = types.Values.FirstOrDefault(candidate => candidate.rilsType == inner);
                if (innerType != null)
                {
                    if (innerType.transport == "InlineValue")
                        return "RilsHostParameter.OptionalNamedValue(\"" + Escape(inner) + "\")";
                    if (innerType.transport == "Enum")
                        return "RilsHostParameter.OptionalNamedEnum(\"" + Escape(inner) + "\", RilsValueTag." +
                               TagName(innerType.enumUnderlying) + ")";
                }
                return "RilsHostParameter.OptionalNamedHandle(\"" + Escape(inner) + "\")";
            }
            if (typeParams != null)
            {
                for (int i = 0; i < typeParams.Count; i++)
                {
                    if (string.Equals(name, typeParams[i].name, StringComparison.Ordinal))
                    {
                        RilsHostTypeConstraint constraint =
                            UnityBindingManifestEmitter.ParseTypeConstraint(typeParams[i].constraint);
                        return "RilsHostParameter.TypeParameter(\"" + Escape(typeParams[i].name) +
                               "\", RilsHostTypeConstraint." + constraint + ")";
                    }
                }
            }
            if (tags.TryGetValue(name, out string tag))
                return "new RilsHostParameter(RilsValueTag." + tag + ")";
            UnityBindingTypeReport type = types.Values.Single(candidate => candidate.rilsType == name);
            if (type.transport == "InlineValue")
                return "RilsHostParameter.NamedValue(\"" + Escape(name) + "\")";
            if (type.transport == "Enum")
                return "RilsHostParameter.NamedEnum(\"" + Escape(name) + "\", RilsValueTag." +
                       TagName(type.enumUnderlying) + ")";
            return "RilsHostParameter.NamedHandle(\"" + Escape(name) + "\")";
        }

        private static string ReadEnumValue(Type enumType, string value) =>
            "((" + ManagedTypeName(enumType) + ")" + value + ".As" +
            TagName(UnityApiBindingScanner.RilsScalarType(Enum.GetUnderlyingType(enumType))!) + "())";

        private static string TagName(string name) => char.ToUpperInvariant(name[0]) + name.Substring(1);

        private static bool IsStatic(UnityBindingMember member)
        {
            if (member.Accessor == UnityBindingAccessor.ObjectTryCast ||
                member.Accessor == UnityBindingAccessor.ObjectIsType ||
                member.Accessor == UnityBindingAccessor.ObjectIsValid)
                return false;
            if (member.Member is MethodBase method) return method.IsStatic;
            if (member.Member is FieldInfo field) return field.IsStatic;
            if (member.Member is PropertyInfo property)
                return (property.GetMethod ?? property.SetMethod)!.IsStatic;
            return false;
        }

        private static string Capability(UnityBindingMember member) =>
            "unity.generated." + UnityBindingManifestEmitter.SafeFileName(member.Report.assembly)
                .ToLowerInvariant();

        private static StringBuilder Header()
        {
            var source = new StringBuilder();
            source.AppendLine("// <auto-generated by RilsForUnity />");
            source.AppendLine("#nullable enable");
            source.AppendLine("using System;");
            source.AppendLine("using Rils.CSharp;");
            source.AppendLine("using RilsForUnity;");
            source.AppendLine();
            source.AppendLine("namespace RilsForUnity.Generated");
            source.AppendLine("{");
            return source;
        }

        private static string ManagedTypeName(Type type) =>
            "global::" + (type.FullName ?? type.Name).Replace('+', '.');

        private static string ClassName(Type type) =>
            UnityBindingManifestEmitter.SafeFileName(type.FullName ?? type.Name) + "Bindings";

        private static string Escape(string value) =>
            value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
