using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Rils.CSharp;
using UnityEngine;
using UnityObject = UnityEngine.Object;

namespace Rils.Unity.Editor
{
    internal static class UnityApiBindingScanner
    {
        private const BindingFlags DeclaredPublic =
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        internal static UnityBindingReport Scan(UnityBindingConfiguration configuration) =>
            ScanDetailed(configuration).Report;

        internal static UnityBindingScan ScanDetailed(UnityBindingConfiguration configuration)
        {
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));
            var report = new UnityBindingReport
            {
                unityVersion = Application.unityVersion,
                assemblies = configuration.Assemblies.ToList(),
            };
            var supportedTypes = new Dictionary<Type, UnityBindingTypeReport>();
            var scannedAssemblies = new List<Assembly>();

            foreach (string assemblyName in configuration.Assemblies)
            {
                Assembly? assembly = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(candidate =>
                        string.Equals(candidate.GetName().Name, assemblyName, StringComparison.Ordinal));
                if (assembly == null)
                {
                    report.skippedTypes.Add(Skip(assemblyName, assemblyName, "assembly is not loaded"));
                    continue;
                }
                scannedAssemblies.Add(assembly);
                foreach (Type type in ExportedTypes(assembly).OrderBy(TypeIdentity, StringComparer.Ordinal))
                {
                    if (TryDescribeType(assemblyName, type, out UnityBindingTypeReport? generated,
                            out string reason))
                    {
                        report.generatedTypes.Add(generated!);
                        supportedTypes.Add(type, generated!);
                    }
                    else
                    {
                        report.skippedTypes.Add(Skip(assemblyName, TypeIdentity(type), reason));
                    }
                }
            }

            foreach (Assembly assembly in scannedAssemblies)
            {
                string assemblyName = assembly.GetName().Name;
                foreach (Type type in ExportedTypes(assembly).OrderBy(TypeIdentity, StringComparer.Ordinal))
                {
                    if (!supportedTypes.TryGetValue(type, out UnityBindingTypeReport? owner)) continue;
                    if (owner.transport == "HostHandle" && !string.IsNullOrEmpty(owner.baseRilsType))
                    {
                        owner.baseRilsType = ResolveNearestSupportedBaseType(type, supportedTypes);
                    }
                }
            }

            var candidates = new List<UnityBindingMember>();
            foreach (Assembly assembly in scannedAssemblies)
            {
                string assemblyName = assembly.GetName().Name;
                foreach (Type type in ExportedTypes(assembly).OrderBy(TypeIdentity, StringComparer.Ordinal))
                {
                    if (!supportedTypes.TryGetValue(type, out UnityBindingTypeReport? owner)) continue;
                    if (owner.transport == "Enum") continue;
                    ScanConstructors(assemblyName, type, owner, supportedTypes, candidates, report);
                    ScanFields(assemblyName, type, owner, supportedTypes, candidates, report);
                    ScanProperties(assemblyName, type, owner, supportedTypes, candidates, report);
                    ScanMethods(assemblyName, type, owner, supportedTypes, candidates, report);
                    if (type == typeof(UnityObject))
                    {
                        AddSyntheticObjectCastMembers(assemblyName, type, owner, candidates);
                    }
                }
            }
            IReadOnlyList<UnityBindingMember> members = ResolveOverloads(candidates, report);
            SortReport(report);
            return new UnityBindingScan(report, supportedTypes, members);
        }

        internal static int CountSupportedTypes(Assembly assembly)
        {
            if (assembly == null) return 0;
            string assemblyName = assembly.GetName().Name ?? string.Empty;
            int count = 0;
            foreach (Type type in ExportedTypes(assembly))
            {
                if (TryDescribeType(assemblyName, type, out _, out _))
                {
                    count++;
                }
            }
            return count;
        }

        private static string ResolveNearestSupportedBaseType(
            Type type,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> supportedTypes)
        {
            Type? current = type.BaseType;
            while (current != null && typeof(UnityObject).IsAssignableFrom(current))
            {
                if (supportedTypes.TryGetValue(current, out UnityBindingTypeReport? ancestor))
                {
                    return ancestor.rilsType;
                }
                current = current.BaseType;
            }
            return string.Empty;
        }

        private static IEnumerable<Type> ExportedTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetExportedTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                return exception.Types.Where(type => type != null).Cast<Type>();
            }
        }

        private static bool TryDescribeType(
            string assemblyName,
            Type type,
            out UnityBindingTypeReport? report,
            out string reason)
        {
            report = null;
            ObsoleteAttribute? obsolete = FindObsoleteType(type);
            if (obsolete != null)
            {
                reason = "obsolete Unity API" +
                    (string.IsNullOrWhiteSpace(obsolete.Message) ? string.Empty : ": " + obsolete.Message);
                return false;
            }
            if (IsCompilerGeneratedType(type))
            {
                reason = "compiler-generated type";
                return false;
            }
            if (!HasValidTypePathIdentifiers(type))
            {
                reason = "type name is not a valid C#/Rils identifier";
                return false;
            }
            if (type.IsNested && !type.IsEnum)
            {
                reason = "nested types are not supported";
                return false;
            }
            if (type.ContainsGenericParameters)
            {
                reason = "open generic types are not supported";
                return false;
            }
            if (typeof(Delegate).IsAssignableFrom(type))
            {
                reason = "delegate types are not supported";
                return false;
            }
            if (type.IsEnum)
            {
                Type underlying = Enum.GetUnderlyingType(type);
                report = new UnityBindingTypeReport
                {
                    assembly = assemblyName,
                    managedType = TypeIdentity(type),
                    rilsType = RilsTypeName(type),
                    transport = "Enum",
                    enumUnderlying = RilsReturnType(underlying,
                        new Dictionary<Type, UnityBindingTypeReport>()),
                    enumFlags = type.IsDefined(typeof(FlagsAttribute), inherit: false),
                    enumVariants = type.GetFields(BindingFlags.Public | BindingFlags.Static)
                        .Where(field => !IsCompilerGenerated(field) && IsValidIdentifier(field.Name))
                        .OrderBy(field => field.MetadataToken)
                        .Select(field =>
                        {
                            (ulong low, ulong high) = EnumRawBits(
                                field.GetRawConstantValue()!, underlying);
                            return new UnityBindingEnumVariantReport
                            {
                                managedName = field.Name,
                                rilsName = field.Name,
                                rawLow = low,
                                rawHigh = high,
                            };
                        })
                        .ToList(),
                };
                reason = string.Empty;
                return true;
            }
            if (typeof(UnityObject).IsAssignableFrom(type))
            {
                Type? baseType = type.BaseType;
                while (baseType != null && !typeof(UnityObject).IsAssignableFrom(baseType))
                    baseType = baseType.BaseType;
                report = new UnityBindingTypeReport
                {
                    assembly = assemblyName,
                    managedType = TypeIdentity(type),
                    rilsType = RilsTypeName(type),
                    baseRilsType = baseType == null || baseType == type
                        ? string.Empty
                        : RilsTypeName(baseType),
                    transport = "HostHandle",
                };
                reason = string.Empty;
                return true;
            }
            if (type.IsValueType)
            {
                if (IsByRefLike(type))
                {
                    reason = "ref struct types are not supported";
                    return false;
                }
                if (type.StructLayoutAttribute?.Value == LayoutKind.Explicit)
                {
                    reason = "explicit or overlapping struct layouts are not supported";
                    return false;
                }
                var fields = new List<RilsHostValueFieldType>();
                if (!TryFlattenStruct(type, fields, new HashSet<Type>(), out reason)) return false;
                RilsHostValueLayout layout;
                try
                {
                    layout = RilsHostValueLayout.FromFields(fields.ToArray());
                }
                catch (ArgumentException exception)
                {
                    reason = exception.Message;
                    return false;
                }
                report = new UnityBindingTypeReport
                {
                    assembly = assemblyName,
                    managedType = TypeIdentity(type),
                    rilsType = RilsTypeName(type),
                    transport = "InlineValue",
                    layout = layout.CanonicalName,
                    byteLength = layout.ByteLength,
                };
                reason = string.Empty;
                return true;
            }
            if (IsStaticApiContainer(type))
            {
                report = new UnityBindingTypeReport
                {
                    assembly = assemblyName,
                    managedType = TypeIdentity(type),
                    rilsType = RilsModuleName(type),
                    transport = "StaticModule",
                };
                reason = string.Empty;
                return true;
            }
            reason = "managed classes that do not inherit UnityEngine.Object are not supported";
            return false;
        }

        private static ObsoleteAttribute? FindObsoleteType(Type type)
        {
            for (Type? current = type; current != null; current = current.DeclaringType)
            {
                ObsoleteAttribute? obsolete = current.GetCustomAttribute<ObsoleteAttribute>();
                if (obsolete != null) return obsolete;
            }
            return null;
        }

        private static bool IsCompilerGenerated(MemberInfo member) =>
            member.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);

        private static bool IsCompilerGeneratedType(Type type)
        {
            for (Type? current = type; current != null; current = current.DeclaringType)
            {
                if (IsCompilerGenerated(current)) return true;
            }
            return false;
        }

        private static bool HasValidTypePathIdentifiers(Type type)
        {
            for (Type? current = type; current != null; current = current.DeclaringType)
            {
                if (!IsValidIdentifier(current.Name)) return false;
            }
            if (!string.IsNullOrEmpty(type.Namespace))
            {
                foreach (string segment in type.Namespace.Split('.'))
                {
                    if (!IsValidIdentifier(segment)) return false;
                }
            }
            return true;
        }

        internal static bool IsValidIdentifier(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            char first = name[0];
            if (first != '_' && !char.IsLetter(first)) return false;
            for (int i = 1; i < name.Length; i++)
            {
                char ch = name[i];
                if (ch != '_' && !char.IsLetterOrDigit(ch)) return false;
            }
            return true;
        }

        private static bool IsStaticApiContainer(Type type)
        {
            if (!type.IsClass) return false;
            if (type.IsAbstract && type.IsSealed) return true;
            if (type.BaseType != typeof(object)) return false;

            bool hasStaticMember = false;
            foreach (FieldInfo field in type.GetFields(DeclaredPublic))
            {
                if (!field.IsStatic) return false;
                hasStaticMember = true;
            }
            foreach (PropertyInfo property in type.GetProperties(DeclaredPublic))
            {
                MethodInfo? accessor = property.GetMethod ?? property.SetMethod;
                if (accessor == null) continue;
                if (!accessor.IsStatic) return false;
                hasStaticMember = true;
            }
            foreach (MethodInfo method in type.GetMethods(DeclaredPublic))
            {
                if (method.IsSpecialName) continue;
                if (!method.IsStatic) return false;
                hasStaticMember = true;
            }
            return hasStaticMember;
        }

        private static bool TryFlattenStruct(
            Type type,
            List<RilsHostValueFieldType> output,
            HashSet<Type> active,
            out string reason)
        {
            if (TryScalarField(type, out RilsHostValueFieldType scalar))
            {
                output.Add(scalar);
                reason = string.Empty;
                return true;
            }
            if (!type.IsValueType || type.IsEnum)
            {
                reason = $"field type '{TypeIdentity(type)}' is not a supported value scalar";
                return false;
            }
            if (!active.Add(type))
            {
                reason = $"recursive struct layout at '{TypeIdentity(type)}'";
                return false;
            }
            FieldInfo[] fields = type
                .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .OrderBy(field => field.MetadataToken)
                .ToArray();
            if (fields.Length == 0)
            {
                active.Remove(type);
                reason = "empty structs are not supported by InlineValue transport";
                return false;
            }
            foreach (FieldInfo field in fields)
            {
                if (IsCompilerGenerated(field) || !IsValidIdentifier(field.Name))
                {
                    active.Remove(type);
                    reason = $"field '{field.Name}' is compiler-generated or not a valid identifier";
                    return false;
                }
                if (!field.IsPublic)
                {
                    active.Remove(type);
                    reason = $"field '{field.Name}' is not public and cannot be packed by generated code";
                    return false;
                }
                if (field.IsInitOnly)
                {
                    active.Remove(type);
                    reason = $"field '{field.Name}' is readonly and cannot be unpacked by generated code";
                    return false;
                }
                if (!TryFlattenStruct(field.FieldType, output, active, out reason))
                {
                    active.Remove(type);
                    reason = $"field '{field.Name}': {reason}";
                    return false;
                }
            }
            active.Remove(type);
            reason = string.Empty;
            return true;
        }

        private static bool TryScalarField(Type type, out RilsHostValueFieldType field)
        {
            if (type == typeof(bool)) field = RilsHostValueFieldType.Bool;
            else if (type == typeof(sbyte)) field = RilsHostValueFieldType.I8;
            else if (type == typeof(short)) field = RilsHostValueFieldType.I16;
            else if (type == typeof(int)) field = RilsHostValueFieldType.I32;
            else if (type == typeof(long)) field = RilsHostValueFieldType.I64;
            else if (type == typeof(byte)) field = RilsHostValueFieldType.U8;
            else if (type == typeof(ushort)) field = RilsHostValueFieldType.U16;
            else if (type == typeof(uint)) field = RilsHostValueFieldType.U32;
            else if (type == typeof(ulong)) field = RilsHostValueFieldType.U64;
            else if (type == typeof(float)) field = RilsHostValueFieldType.F32;
            else if (type == typeof(double)) field = RilsHostValueFieldType.F64;
            else
            {
                field = default;
                return false;
            }
            return true;
        }

        private static void ScanConstructors(
            string assembly,
            Type type,
            UnityBindingTypeReport owner,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            List<UnityBindingMember> candidates,
            UnityBindingReport report)
        {
            if (owner.transport == "StaticModule") return;
            foreach (ConstructorInfo constructor in type.GetConstructors(DeclaredPublic))
            {
                if (SkipObsolete(assembly, constructor, report)) continue;
                if (SkipSyntheticMember(assembly, constructor, checkIdentifier: false, report)) continue;
                AddCallable(assembly, constructor, owner.rilsType + "::new", types, candidates, report);
            }
        }

        private static void ScanFields(
            string assembly,
            Type type,
            UnityBindingTypeReport owner,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            List<UnityBindingMember> candidates,
            UnityBindingReport report)
        {
            foreach (FieldInfo field in type.GetFields(DeclaredPublic))
            {
                if (SkipObsolete(assembly, field, report)) continue;
                if (SkipSyntheticMember(assembly, field, checkIdentifier: true, report)) continue;
                string member = owner.rilsType + "::" + SnakeCase(field.Name);
                if (!IsTransportable(field.FieldType, types, allowVoid: false, out string reason))
                {
                    report.skippedMembers.Add(Skip(assembly, MemberIdentity(field), reason));
                    continue;
                }
                string receiver = field.IsStatic ? string.Empty : owner.rilsType;
                bool returnOptional = IsNullableHostHandleReturn(field, field.FieldType, types);
                string mappedReturn = FormatReturnType(field.FieldType, types, returnOptional);
                candidates.Add(Member(assembly, MemberIdentity(field), member,
                    Parameters(receiver), mappedReturn,
                    field, UnityBindingAccessor.FieldGet, owner, returnOptional));
                if (!field.IsLiteral && !field.IsInitOnly)
                {
                    if (owner.transport == "InlineValue" && !field.IsStatic)
                    {
                        report.skippedMembers.Add(Skip(assembly, MemberIdentity(field) + " [set]",
                            "inline-value receiver writeback is not implemented"));
                    }
                    else
                    {
                        candidates.Add(Member(assembly, MemberIdentity(field) + " [set]",
                            owner.rilsType + "::set_" + SnakeCase(field.Name),
                            Parameters(receiver, RilsParameterType(field.FieldType, types)), "()",
                            field, UnityBindingAccessor.FieldSet, owner));
                    }
                }
            }
        }

        private static void ScanProperties(
            string assembly,
            Type type,
            UnityBindingTypeReport owner,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            List<UnityBindingMember> candidates,
            UnityBindingReport report)
        {
            foreach (PropertyInfo property in type.GetProperties(DeclaredPublic))
            {
                if (SkipObsolete(assembly, property, report)) continue;
                if (SkipSyntheticMember(assembly, property, checkIdentifier: true, report)) continue;
                if (property.GetIndexParameters().Length != 0)
                {
                    report.skippedMembers.Add(Skip(
                        assembly, MemberIdentity(property), "indexed properties are not supported"));
                    continue;
                }
                if (!IsTransportable(property.PropertyType, types, allowVoid: false, out string reason))
                {
                    report.skippedMembers.Add(Skip(assembly, MemberIdentity(property), reason));
                    continue;
                }
                if (property.GetMethod?.IsPublic == true)
                {
                    string receiver = property.GetMethod.IsStatic ? string.Empty : owner.rilsType;
                    bool returnOptional = IsNullableHostHandleReturn(property, property.PropertyType, types);
                    string mappedReturn = FormatReturnType(property.PropertyType, types, returnOptional);
                    candidates.Add(Member(assembly, MemberIdentity(property) + " [get]",
                        owner.rilsType + "::" + SnakeCase(property.Name), Parameters(receiver),
                        mappedReturn, property,
                        UnityBindingAccessor.PropertyGet, owner, returnOptional));
                }
                if (property.SetMethod?.IsPublic == true)
                {
                    string receiver = property.SetMethod.IsStatic ? string.Empty : owner.rilsType;
                    if (owner.transport == "InlineValue" && !property.SetMethod.IsStatic)
                    {
                        report.skippedMembers.Add(Skip(assembly, MemberIdentity(property) + " [set]",
                            "inline-value receiver writeback is not implemented"));
                    }
                    else
                    {
                        candidates.Add(Member(assembly, MemberIdentity(property) + " [set]",
                            owner.rilsType + "::set_" + SnakeCase(property.Name),
                            Parameters(receiver, RilsParameterType(property.PropertyType, types)), "()",
                            property, UnityBindingAccessor.PropertySet, owner));
                        if (string.Equals(owner.managedType, "UnityEngine.Transform", StringComparison.Ordinal) &&
                            string.Equals(property.PropertyType.FullName, "UnityEngine.Vector3", StringComparison.Ordinal) &&
                            (property.Name == "localPosition" || property.Name == "position" || property.Name == "localScale") &&
                            property.GetMethod?.IsPublic == true && !property.SetMethod.IsStatic)
                        {
                            string snake = SnakeCase(property.Name);
                            string vec3Type = RilsParameterType(property.PropertyType, types);
                            candidates.Add(Member(assembly, MemberIdentity(property) + " [rmw_add]",
                                owner.rilsType + "::__rils_add_" + snake,
                                Parameters(owner.rilsType, vec3Type), "()",
                                property, UnityBindingAccessor.PropertyRmwAdd, owner));
                            candidates.Add(Member(assembly, MemberIdentity(property) + " [rmw_sub]",
                                owner.rilsType + "::__rils_sub_" + snake,
                                Parameters(owner.rilsType, vec3Type), "()",
                                property, UnityBindingAccessor.PropertyRmwSub, owner));
                        }
                    }
                }
            }
        }

        private static void ScanMethods(
            string assembly,
            Type type,
            UnityBindingTypeReport owner,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            List<UnityBindingMember> candidates,
            UnityBindingReport report)
        {
            foreach (MethodInfo method in type.GetMethods(DeclaredPublic))
            {
                if (method.IsSpecialName)
                {
                    if (TryMapOperatorName(method, out string? operatorName))
                    {
                        if (SkipObsolete(assembly, method, report)) continue;
                        if (SkipSyntheticMember(assembly, method, checkIdentifier: false, report)) continue;
                        AddCallable(assembly, method, owner.rilsType + "::" + operatorName,
                            types, candidates, report, isOperator: true);
                    }
                    continue;
                }
                if (SkipObsolete(assembly, method, report)) continue;
                if (SkipSyntheticMember(assembly, method, checkIdentifier: true, report)) continue;
                AddCallable(assembly, method, owner.rilsType + "::" + SnakeCase(method.Name),
                    types, candidates, report);
            }
        }

        private static bool TryMapOperatorName(MethodInfo method, out string? operatorName)
        {
            operatorName = null;
            if (!method.IsStatic || method.ContainsGenericParameters) return false;
            int arity = method.GetParameters().Length;
            operatorName = method.Name switch
            {
                "op_Addition" when arity == 2 => "add",
                "op_Subtraction" when arity == 2 => "sub",
                "op_Multiply" when arity == 2 => "mul",
                "op_Division" when arity == 2 => "div",
                "op_UnaryNegation" when arity == 1 => "neg",
                "op_Equality" when arity == 2 => "eq",
                "op_Inequality" when arity == 2 => "ne",
                _ => null,
            };
            return operatorName != null;
        }

        private static void AddSyntheticObjectCastMembers(
            string assembly,
            Type objectType,
            UnityBindingTypeReport owner,
            List<UnityBindingMember> candidates)
        {
            var typeParam = new UnityBindingGenericParamReport
            {
                name = "T",
                baseType = owner.rilsType,
                constraint = "HostHandle",
            };

            var tryCastReport = new UnityBindingMemberReport
            {
                assembly = assembly,
                managedMember = "UnityEngine.Object.RilsTryCast<T>()",
                rilsMember = owner.rilsType + "::try_cast",
                genericTypeParamName = "T",
                genericTypeParamBase = owner.rilsType,
                genericTypeParams = new List<UnityBindingGenericParamReport> { typeParam },
                genericDispatchMode = "type_erased",
                mappedParameters = owner.rilsType,
                mappedReturn = "Option<T>",
            };
            candidates.Add(new UnityBindingMember(
                tryCastReport,
                objectType,
                UnityBindingAccessor.ObjectTryCast,
                owner,
                returnOptional: true,
                genericDispatchMode: RilsHostGenericDispatchMode.TypeErased));

            var isTypeReport = new UnityBindingMemberReport
            {
                assembly = assembly,
                managedMember = "UnityEngine.Object.RilsIsType<T>()",
                rilsMember = owner.rilsType + "::is_type",
                genericTypeParamName = "T",
                genericTypeParamBase = owner.rilsType,
                genericTypeParams = new List<UnityBindingGenericParamReport>
                {
                    new UnityBindingGenericParamReport
                    {
                        name = "T",
                        baseType = owner.rilsType,
                        constraint = "HostHandle",
                    },
                },
                genericDispatchMode = "type_erased",
                mappedParameters = owner.rilsType,
                mappedReturn = "bool",
            };
            candidates.Add(new UnityBindingMember(
                isTypeReport,
                objectType,
                UnityBindingAccessor.ObjectIsType,
                owner,
                returnOptional: false,
                genericDispatchMode: RilsHostGenericDispatchMode.TypeErased));

            var isValidReport = new UnityBindingMemberReport
            {
                assembly = assembly,
                managedMember = "UnityEngine.Object.RilsIsValid()",
                rilsMember = owner.rilsType + "::is_valid",
                mappedParameters = owner.rilsType,
                mappedReturn = "bool",
            };
            candidates.Add(new UnityBindingMember(
                isValidReport,
                objectType,
                UnityBindingAccessor.ObjectIsValid,
                owner,
                returnOptional: false));
        }

        private static void AddCallable(
            string assembly,
            MethodBase method,
            string rilsName,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            List<UnityBindingMember> candidates,
            UnityBindingReport report,
            bool isOperator = false)
        {
            string identity = MemberIdentity(method);
            if (method.ContainsGenericParameters)
            {
                if (method is MethodInfo genericMethod &&
                    TryAddGenericCallable(assembly, genericMethod, identity, rilsName, types, candidates))
                {
                    return;
                }
                report.skippedMembers.Add(Skip(assembly, identity, "generic callables are not supported"));
                return;
            }
            if (method is MethodInfo methodInfo &&
                !IsTransportable(methodInfo.ReturnType, types, allowVoid: true, out string returnReason))
            {
                report.skippedMembers.Add(Skip(assembly, identity, "return type: " + returnReason));
                return;
            }

            ParameterInfo[] clrParameters = method.GetParameters();
            int outParamIndex = -1;
            Type? outElementType = null;
            bool canTryOutOption = !isOperator && method is MethodInfo mi && mi.ReturnType == typeof(bool);

            for (int i = 0; i < clrParameters.Length; i++)
            {
                ParameterInfo parameter = clrParameters[i];
                if (parameter.ParameterType.IsByRef || parameter.IsOut || parameter.IsRetval)
                {
                    if (canTryOutOption && outParamIndex < 0 && parameter.IsOut && parameter.ParameterType.IsByRef)
                    {
                        Type? elem = parameter.ParameterType.GetElementType();
                        if (elem != null && IsTransportable(elem, types, allowVoid: false, out _))
                        {
                            outParamIndex = i;
                            outElementType = elem;
                            continue;
                        }
                    }
                    report.skippedMembers.Add(Skip(
                        assembly, identity, $"parameter '{parameter.Name}' uses ref, out, or in transport"));
                    return;
                }
                if (!IsTransportable(parameter.ParameterType, types, allowVoid: false, out string reason))
                {
                    report.skippedMembers.Add(Skip(
                        assembly, identity, $"parameter '{parameter.Name}': {reason}"));
                    return;
                }
            }

            var mappedParameters = new List<string>();
            if (!method.IsStatic && method is MethodInfo)
                mappedParameters.Add(RilsTypeName(method.DeclaringType!));
            for (int i = 0; i < clrParameters.Length; i++)
            {
                if (i == outParamIndex) continue;
                mappedParameters.Add(RilsParameterType(clrParameters[i].ParameterType, types));
            }

            bool returnOptional;
            string mappedReturn;
            if (outParamIndex >= 0 && outElementType != null)
            {
                returnOptional = true;
                mappedReturn = FormatReturnType(outElementType, types, returnOptional: true);
            }
            else if (method is ConstructorInfo)
            {
                returnOptional = false;
                mappedReturn = RilsTypeName(method.DeclaringType!);
            }
            else
            {
                var nonGenericMethod = (MethodInfo)method;
                returnOptional = !isOperator &&
                    IsNullableHostHandleReturn(nonGenericMethod, nonGenericMethod.ReturnType, types);
                mappedReturn = FormatReturnType(nonGenericMethod.ReturnType, types, returnOptional);
            }

            UnityBindingAccessor accessor = isOperator
                ? UnityBindingAccessor.Operator
                : (method is ConstructorInfo ? UnityBindingAccessor.Constructor : UnityBindingAccessor.Method);
            candidates.Add(Member(assembly, identity, rilsName,
                string.Join(",", mappedParameters), mappedReturn, method,
                accessor, types[method.DeclaringType!], returnOptional, outParamIndex));
        }

        private static bool TryAddGenericCallable(
            string assembly,
            MethodInfo method,
            string identity,
            string rilsName,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            List<UnityBindingMember> candidates)
        {
            if (!method.IsGenericMethodDefinition) return false;
            Type[] genericArgs = method.GetGenericArguments();
            if (genericArgs.Length == 0 || genericArgs.Length > 8) return false;

            var genericArgNames = new Dictionary<Type, string>(genericArgs.Length);
            var usedNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < genericArgs.Length; i++)
            {
                string tpName = string.IsNullOrWhiteSpace(genericArgs[i].Name)
                    ? (i == 0 ? "T" : $"T{i}")
                    : genericArgs[i].Name;
                if (!IsValidIdentifier(tpName) || !usedNames.Add(tpName)) return false;
                genericArgNames[genericArgs[i]] = tpName;
            }

            ParameterInfo[] parameters = method.GetParameters();
            bool hasTypeParamInArgs = false;
            bool hasNonRawTypeErasedParam = false;
            int outParamIndex = -1;
            Type? outElementType = null;
            bool canTryOutOption = method.ReturnType == typeof(bool);

            for (int i = 0; i < parameters.Length; i++)
            {
                ParameterInfo parameter = parameters[i];
                if (parameter.ParameterType.IsByRef || parameter.IsOut || parameter.IsRetval)
                {
                    if (canTryOutOption && outParamIndex < 0 && parameter.IsOut && parameter.ParameterType.IsByRef)
                    {
                        Type? elem = parameter.ParameterType.GetElementType();
                        if (elem != null && (genericArgNames.ContainsKey(elem) ||
                            (!elem.ContainsGenericParameters && IsTransportable(elem, types, allowVoid: false, out _))))
                        {
                            outParamIndex = i;
                            outElementType = elem;
                            continue;
                        }
                    }
                    return false;
                }
                if (genericArgNames.ContainsKey(parameter.ParameterType))
                {
                    hasTypeParamInArgs = true;
                    continue;
                }
                if (parameter.ParameterType.ContainsGenericParameters)
                    return false;
                if (!IsTransportable(parameter.ParameterType, types, allowVoid: false, out _))
                    return false;
                if (parameter.ParameterType == typeof(string) || parameter.ParameterType.IsEnum)
                    hasNonRawTypeErasedParam = true;
            }

            bool returnIsTypeParam;
            Type effectiveReturnType;
            if (outParamIndex >= 0 && outElementType != null)
            {
                effectiveReturnType = outElementType;
                returnIsTypeParam = genericArgNames.ContainsKey(outElementType);
            }
            else
            {
                effectiveReturnType = method.ReturnType;
                returnIsTypeParam = genericArgNames.ContainsKey(method.ReturnType);
                if (!returnIsTypeParam)
                {
                    if (method.ReturnType.ContainsGenericParameters)
                        return false;
                    if (!IsTransportable(method.ReturnType, types, allowVoid: true, out _))
                        return false;
                }
            }

            // Check if a raw-safe System.Type companion overload exists (for TypeErased fast path).
            MethodInfo? companion = null;
            int typeArgIndex = -1;
            Type? companionBoundHintType = null;
            bool hasCompanion;
            if (outParamIndex >= 0)
            {
                ParameterInfo[] inputParams = parameters.Where((_, idx) => idx != outParamIndex).ToArray();
                hasCompanion = genericArgs.Length == 1
                               && returnIsTypeParam
                               && !hasTypeParamInArgs
                               && !hasNonRawTypeErasedParam
                               && TryFindOutCompanionTypeMethod(
                                   method, inputParams, out companion, out typeArgIndex, out companionBoundHintType);
                if (!hasCompanion && genericArgs.Length == 1 && returnIsTypeParam && !hasTypeParamInArgs)
                {
                    TryFindOutCompanionTypeMethod(method, inputParams, out _, out _, out companionBoundHintType);
                }
            }
            else
            {
                hasCompanion = genericArgs.Length == 1
                               && returnIsTypeParam
                               && !hasTypeParamInArgs
                               && !hasNonRawTypeErasedParam
                               && TryFindCompanionTypeMethod(method, parameters, out companion, out typeArgIndex);
                if (companion != null)
                {
                    companionBoundHintType = companion.ReturnType;
                }
                else if (genericArgs.Length == 1 && returnIsTypeParam && !hasTypeParamInArgs &&
                         TryFindCompanionTypeMethod(method, parameters, out MethodInfo? hintMethod, out _))
                {
                    companionBoundHintType = hintMethod!.ReturnType;
                }
            }

            var typeParamReports = new List<UnityBindingGenericParamReport>(genericArgs.Length);
            for (int i = 0; i < genericArgs.Length; i++)
            {
                Type tp = genericArgs[i];
                if (!TryClassifyGenericTypeParam(
                        tp,
                        genericArgNames[tp],
                        i == 0 ? companionBoundHintType : null,
                        types,
                        out UnityBindingGenericParamReport? tpReport))
                {
                    return false;
                }
                typeParamReports.Add(tpReport!);
            }

            bool canTypeErase = hasCompanion
                                && typeParamReports.Count == 1
                                && typeParamReports[0].constraint == "HostHandle";
            RilsHostGenericDispatchMode dispatchMode = canTypeErase
                ? RilsHostGenericDispatchMode.TypeErased
                : RilsHostGenericDispatchMode.Monomorphized;

            bool returnOptional;
            string mappedReturn;
            if (outParamIndex >= 0)
            {
                returnOptional = true;
                if (returnIsTypeParam)
                {
                    string outTpName = genericArgNames[effectiveReturnType];
                    UnityBindingGenericParamReport outTpReport = typeParamReports
                        .First(p => string.Equals(p.name, outTpName, StringComparison.Ordinal));
                    if (outTpReport.constraint != "HostHandle" && outTpReport.constraint != "InlineValue")
                    {
                        return false;
                    }
                    mappedReturn = $"Option<{outTpName}>";
                }
                else
                {
                    mappedReturn = FormatReturnType(effectiveReturnType, types, returnOptional: true);
                }
            }
            else if (returnIsTypeParam)
            {
                string returnTpName = genericArgNames[method.ReturnType];
                UnityBindingGenericParamReport returnTpReport = typeParamReports
                    .First(p => string.Equals(p.name, returnTpName, StringComparison.Ordinal));
                returnOptional = returnTpReport.constraint == "HostHandle";
                mappedReturn = returnOptional ? $"Option<{returnTpName}>" : returnTpName;
            }
            else
            {
                returnOptional = IsNullableHostHandleReturn(method, method.ReturnType, types);
                mappedReturn = FormatReturnType(method.ReturnType, types, returnOptional);
            }

            var mappedParameters = new List<string>();
            if (!method.IsStatic)
                mappedParameters.Add(RilsTypeName(method.DeclaringType!));
            for (int i = 0; i < parameters.Length; i++)
            {
                if (i == outParamIndex) continue;
                ParameterInfo p = parameters[i];
                mappedParameters.Add(genericArgNames.TryGetValue(p.ParameterType, out string? tpName)
                    ? tpName
                    : RilsParameterType(p.ParameterType, types));
            }

            var memberReport = new UnityBindingMemberReport
            {
                assembly = assembly,
                managedMember = identity,
                rilsMember = rilsName,
                genericTypeParamName = typeParamReports.Count == 1 ? typeParamReports[0].name : string.Empty,
                genericTypeParamBase = typeParamReports.Count == 1 ? typeParamReports[0].baseType : string.Empty,
                genericTypeParams = typeParamReports,
                genericDispatchMode = dispatchMode == RilsHostGenericDispatchMode.TypeErased
                    ? "type_erased"
                    : "monomorphized",
                mappedParameters = string.Join(",", mappedParameters),
                mappedReturn = mappedReturn,
            };

            candidates.Add(new UnityBindingMember(
                memberReport,
                method,
                UnityBindingAccessor.Method,
                types[method.DeclaringType!],
                companionTypeMethod: canTypeErase ? companion : null,
                companionTypeArgIndex: canTypeErase ? typeArgIndex : -1,
                returnOptional: returnOptional,
                genericDispatchMode: dispatchMode,
                outParamIndex: outParamIndex));
            return true;
        }

        private static bool TryClassifyGenericTypeParam(
            Type typeParam,
            string rilsParamName,
            Type? companionBoundHintType,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            out UnityBindingGenericParamReport? report)
        {
            report = null;
            GenericParameterAttributes attrs = typeParam.GenericParameterAttributes;
            Type[] constraints = typeParam.GetGenericParameterConstraints();
            Type? unityBaseConstraint = null;

            foreach (Type constraint in constraints)
            {
                if (constraint.IsInterface)
                {
                    return false;
                }
                if (constraint == typeof(ValueType))
                {
                    continue;
                }
                if (typeof(UnityObject).IsAssignableFrom(constraint))
                {
                    if (!types.TryGetValue(constraint, out UnityBindingTypeReport? baseReport)
                        || baseReport.transport != "HostHandle")
                    {
                        return false;
                    }
                    unityBaseConstraint = constraint;
                    continue;
                }
                // Unsupported managed class constraint (cannot be verified in Rils).
                return false;
            }

            if (unityBaseConstraint != null)
            {
                if ((attrs & GenericParameterAttributes.DefaultConstructorConstraint) != 0)
                {
                    return false;
                }
                report = new UnityBindingGenericParamReport
                {
                    name = rilsParamName,
                    baseType = types[unityBaseConstraint].rilsType,
                    constraint = "HostHandle",
                };
                return true;
            }

            if ((attrs & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0)
            {
                report = new UnityBindingGenericParamReport
                {
                    name = rilsParamName,
                    baseType = string.Empty,
                    constraint = "InlineValue",
                };
                return true;
            }

            if ((attrs & GenericParameterAttributes.DefaultConstructorConstraint) != 0)
            {
                return false;
            }

            if (companionBoundHintType != null
                && typeof(UnityObject).IsAssignableFrom(companionBoundHintType)
                && types.TryGetValue(companionBoundHintType, out UnityBindingTypeReport? companionBase)
                && companionBase.transport == "HostHandle")
            {
                report = new UnityBindingGenericParamReport
                {
                    name = rilsParamName,
                    baseType = companionBase.rilsType,
                    constraint = "HostHandle",
                };
                return true;
            }

            if ((attrs & GenericParameterAttributes.ReferenceTypeConstraint) != 0)
            {
                if (types.TryGetValue(typeof(UnityObject), out UnityBindingTypeReport? unityObjectReport)
                    && unityObjectReport.transport == "HostHandle")
                {
                    report = new UnityBindingGenericParamReport
                    {
                        name = rilsParamName,
                        baseType = unityObjectReport.rilsType,
                        constraint = "HostHandle",
                    };
                    return true;
                }
                return false;
            }

            // Unconstrained generic type parameter -> Portable constraint.
            report = new UnityBindingGenericParamReport
            {
                name = rilsParamName,
                baseType = string.Empty,
                constraint = "Portable",
            };
            return true;
        }

        private static bool TryFindOutCompanionTypeMethod(
            MethodInfo genericMethod,
            ParameterInfo[] genericInputParams,
            out MethodInfo? companion,
            out int typeArgIndex,
            out Type? outUnityBaseType)
        {
            companion = null;
            typeArgIndex = -1;
            outUnityBaseType = null;
            Type declaring = genericMethod.DeclaringType!;
            BindingFlags flags = BindingFlags.Public | BindingFlags.DeclaredOnly |
                                 (genericMethod.IsStatic ? BindingFlags.Static : BindingFlags.Instance);
            foreach (MethodInfo candidate in declaring.GetMethods(flags))
            {
                if (candidate.ContainsGenericParameters || candidate.Name != genericMethod.Name) continue;
                if (candidate.ReturnType != typeof(bool)) continue;
                if (candidate.GetCustomAttribute<ObsoleteAttribute>() != null) continue;
                ParameterInfo[] candParams = candidate.GetParameters();
                if (candParams.Length != genericInputParams.Length + 2) continue;

                int candOutIdx = -1;
                bool validOutShape = true;
                for (int i = 0; i < candParams.Length; i++)
                {
                    if (candParams[i].IsOut && candParams[i].ParameterType.IsByRef)
                    {
                        if (candOutIdx >= 0) { validOutShape = false; break; }
                        candOutIdx = i;
                    }
                    else if (candParams[i].ParameterType.IsByRef)
                    {
                        validOutShape = false;
                        break;
                    }
                }
                if (!validOutShape || candOutIdx < 0) continue;
                Type? elemType = candParams[candOutIdx].ParameterType.GetElementType();
                if (elemType == null || !typeof(UnityObject).IsAssignableFrom(elemType)) continue;

                // Collect non-out companion parameters and check for `System.Type` at start or end.
                var nonOutParams = new List<ParameterInfo>(candParams.Length - 1);
                var nonOutOrigIndices = new List<int>(candParams.Length - 1);
                for (int i = 0; i < candParams.Length; i++)
                {
                    if (i == candOutIdx) continue;
                    nonOutParams.Add(candParams[i]);
                    nonOutOrigIndices.Add(i);
                }

                if (nonOutParams[0].ParameterType == typeof(Type) &&
                    ParametersMatch(nonOutParams.ToArray(), 1, genericInputParams))
                {
                    companion = candidate;
                    typeArgIndex = nonOutOrigIndices[0];
                    outUnityBaseType = elemType;
                    return true;
                }
                if (nonOutParams[nonOutParams.Count - 1].ParameterType == typeof(Type) &&
                    ParametersMatch(nonOutParams.ToArray(), 0, genericInputParams))
                {
                    companion = candidate;
                    typeArgIndex = nonOutOrigIndices[nonOutParams.Count - 1];
                    outUnityBaseType = elemType;
                    return true;
                }
            }
            return false;
        }

        private static bool TryFindCompanionTypeMethod(
            MethodInfo genericMethod,
            ParameterInfo[] genericParams,
            out MethodInfo? companion,
            out int typeArgIndex)
        {
            companion = null;
            typeArgIndex = -1;
            Type declaring = genericMethod.DeclaringType!;
            BindingFlags flags = BindingFlags.Public | BindingFlags.DeclaredOnly |
                                 (genericMethod.IsStatic ? BindingFlags.Static : BindingFlags.Instance);
            foreach (MethodInfo candidate in declaring.GetMethods(flags))
            {
                if (candidate.ContainsGenericParameters || candidate.Name != genericMethod.Name) continue;
                if (!typeof(UnityObject).IsAssignableFrom(candidate.ReturnType)) continue;
                if (candidate.GetCustomAttribute<ObsoleteAttribute>() != null) continue;
                ParameterInfo[] candParams = candidate.GetParameters();
                if (candParams.Length != genericParams.Length + 1) continue;

                // Match `Type` at index 0 (e.g. `GetComponent(Type)`, `GetComponentInChildren(Type, bool)`).
                if (candParams[0].ParameterType == typeof(Type) &&
                    ParametersMatch(candParams, 1, genericParams))
                {
                    companion = candidate;
                    typeArgIndex = 0;
                    return true;
                }
                // Match `Type` at the end (e.g. `Resources.Load(string, Type)`).
                if (candParams[candParams.Length - 1].ParameterType == typeof(Type) &&
                    ParametersMatch(candParams, 0, genericParams))
                {
                    companion = candidate;
                    typeArgIndex = candParams.Length - 1;
                    return true;
                }
            }
            return false;
        }

        private static bool ParametersMatch(
            ParameterInfo[] candidateParams,
            int offset,
            ParameterInfo[] genericParams)
        {
            for (int index = 0; index < genericParams.Length; index++)
            {
                if (candidateParams[offset + index].ParameterType != genericParams[index].ParameterType)
                    return false;
            }
            return true;
        }

        private static bool IsNullableHostHandleReturn(
            MemberInfo member,
            Type returnType,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            if (IsGuaranteedNonNullUnityReturn(member)) return false;
            return types.TryGetValue(returnType, out UnityBindingTypeReport? report)
                && report.transport == "HostHandle";
        }

        private static bool IsGuaranteedNonNullUnityReturn(MemberInfo member)
        {
            if (member is ConstructorInfo) return true;
            if (member is PropertyInfo property)
            {
                Type? declaring = property.DeclaringType;
                if (declaring == typeof(GameObject))
                    return property.Name == "transform" || property.Name == "gameObject";
                if (declaring == typeof(Component))
                    return property.Name == "transform" || property.Name == "gameObject";
                if (declaring == typeof(Transform))
                    return property.Name == "root";
            }
            return false;
        }

        private static string FormatReturnType(
            Type returnType,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            bool returnOptional)
        {
            string baseName = RilsReturnType(returnType, types);
            return returnOptional ? $"Option<{baseName}>" : baseName;
        }

        private static bool IsTransportable(
            Type type,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            bool allowVoid,
            out string reason)
        {
            if (allowVoid && type == typeof(void))
            {
                reason = string.Empty;
                return true;
            }
            if (IsPortableCallableScalar(type))
            {
                reason = string.Empty;
                return true;
            }
            if (types.TryGetValue(type, out UnityBindingTypeReport? mapped))
            {
                if (mapped.transport == "StaticModule")
                {
                    reason = $"type '{TypeIdentity(type)}' is a static API container and cannot be transported as a value";
                    return false;
                }
                reason = string.Empty;
                return true;
            }
            reason = $"type '{TypeIdentity(type)}' has no supported host transport";
            return false;
        }

        private static bool IsPortableCallableScalar(Type type) =>
            type == typeof(bool) || type == typeof(sbyte) || type == typeof(short) ||
            type == typeof(int) || type == typeof(long) || type == typeof(byte) ||
            type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong) ||
            type == typeof(float) || type == typeof(double) || type == typeof(char) ||
            type == typeof(string);

        private static bool SkipObsolete(
            string assembly,
            MemberInfo member,
            UnityBindingReport report)
        {
            ObsoleteAttribute? obsolete = member.GetCustomAttribute<ObsoleteAttribute>();
            if (obsolete == null) return false;
            string reason = "obsolete Unity API";
            if (!string.IsNullOrWhiteSpace(obsolete.Message)) reason += ": " + obsolete.Message;
            report.skippedMembers.Add(Skip(assembly, MemberIdentity(member), reason));
            return true;
        }

        private static bool SkipSyntheticMember(
            string assembly,
            MemberInfo member,
            bool checkIdentifier,
            UnityBindingReport report)
        {
            if (IsCompilerGenerated(member))
            {
                report.skippedMembers.Add(Skip(assembly, MemberIdentity(member), "compiler-generated member"));
                return true;
            }
            if (checkIdentifier && !IsValidIdentifier(member.Name))
            {
                report.skippedMembers.Add(Skip(
                    assembly,
                    MemberIdentity(member),
                    $"member name '{member.Name}' is not a valid C#/Rils identifier"));
                return true;
            }
            return false;
        }

        private static IReadOnlyList<UnityBindingMember> ResolveOverloads(
            IEnumerable<UnityBindingMember> candidates,
            UnityBindingReport report)
        {
            var selected = new List<UnityBindingMember>();
            foreach (IGrouping<string, UnityBindingMember> group in
                     candidates.GroupBy(candidate => candidate.Report.rilsMember, StringComparer.Ordinal))
            {
                foreach (IGrouping<string, UnityBindingMember> signatureGroup in group
                             .GroupBy(candidate => OverloadGroupKey(candidate.Report), StringComparer.Ordinal))
                {
                    List<UnityBindingMember> members = signatureGroup
                        .OrderBy(candidate => candidate.Report.managedMember, StringComparer.Ordinal)
                        .ToList();
                    if (members.Count == 1)
                    {
                        report.generatedMembers.Add(members[0].Report);
                        selected.Add(members[0]);
                        continue;
                    }
                    UnityBindingMember? preferred = PreferredEquivalentMember(members);
                    if (preferred != null)
                    {
                        report.generatedMembers.Add(preferred.Report);
                        selected.Add(preferred);
                        foreach (UnityBindingMember shadowed in members.Where(member => member != preferred))
                        {
                            report.skippedMembers.Add(Skip(
                                shadowed.Report.assembly,
                                shadowed.Report.managedMember,
                                $"mapped signature is provided by preferred member '{preferred.Report.managedMember}'"));
                        }
                        continue;
                    }
                    report.conflicts.Add(new UnityBindingConflictReport
                    {
                        rilsMember = group.Key,
                        mappedParameters = signatureGroup.Key,
                        managedMembers = members.Select(member => member.Report.managedMember).ToList(),
                    });
                }
            }
            selected.Sort((left, right) =>
            {
                int name = string.CompareOrdinal(left.Report.rilsMember, right.Report.rilsMember);
                return name != 0 ? name : string.CompareOrdinal(
                    OverloadGroupKey(left.Report), OverloadGroupKey(right.Report));
            });
            return selected.AsReadOnly();
        }

        private static string OverloadGroupKey(UnityBindingMemberReport report)
        {
            int tpCount = report.genericTypeParams.Count > 0
                ? report.genericTypeParams.Count
                : (string.IsNullOrEmpty(report.genericTypeParamName) ? 0 : 1);
            if (tpCount == 0)
            {
                return report.mappedParameters;
            }
            string[] parts = UnityBindingManifestEmitter.SplitParameters(report.mappedParameters);
            for (int i = 0; i < parts.Length; i++)
            {
                for (int tpIdx = 0; tpIdx < report.genericTypeParams.Count; tpIdx++)
                {
                    if (string.Equals(parts[i], report.genericTypeParams[tpIdx].name, StringComparison.Ordinal))
                    {
                        parts[i] = $"#{tpIdx}";
                        break;
                    }
                }
            }
            return $"<{tpCount}>\0" + string.Join(",", parts);
        }

        private static UnityBindingMember? PreferredEquivalentMember(
            IReadOnlyList<UnityBindingMember> members)
        {
            UnityBindingMember[] nonUnit = members
                .Where(member => member.Report.mappedReturn != "()")
                .ToArray();
            if (nonUnit.Length == 1) return nonUnit[0];
            if (members.Count == 2)
            {
                UnityBindingMember? outMember = members.FirstOrDefault(m => m.OutParamIndex >= 0);
                UnityBindingMember? plainBool = members.FirstOrDefault(
                    m => m.OutParamIndex < 0 && m.Report.mappedReturn == "bool");
                if (outMember != null && plainBool != null) return outMember;
            }
            if (members.Select(member => member.Report.mappedReturn)
                .Distinct(StringComparer.Ordinal).Count() != 1) return null;

            int bestRank = members.Min(EquivalentMemberRank);
            UnityBindingMember[] preferred = members
                .Where(member => EquivalentMemberRank(member) == bestRank)
                .ToArray();
            return preferred.Length == 1 ? preferred[0] : null;
        }

        private static int EquivalentMemberRank(UnityBindingMember member)
        {
            bool isStatic = member.Member switch
            {
                MethodBase method => method.IsStatic,
                FieldInfo field => field.IsStatic,
                PropertyInfo property => (property.GetMethod ?? property.SetMethod)!.IsStatic,
                Type => false,
                _ => true,
            };
            bool isGet = member.Accessor == UnityBindingAccessor.PropertyGet ||
                         member.Accessor == UnityBindingAccessor.FieldGet;
            bool isSet = member.Accessor == UnityBindingAccessor.PropertySet ||
                         member.Accessor == UnityBindingAccessor.FieldSet;
            if (!isStatic && isGet) return 0;
            if (!isStatic && !isSet) return 1;
            if (!isStatic) return 2;
            if (isGet) return 3;
            if (!isSet) return 4;
            return 5;
        }

        private static string RilsParameterType(
            Type type, IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            if (type == typeof(string)) return "&str";
            return RilsReturnType(type, types);
        }

        private static string RilsReturnType(
            Type type, IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            if (type == typeof(void)) return "()";
            if (type == typeof(string)) return "string";
            string? scalar = RilsScalarType(type);
            if (scalar != null) return scalar;
            return types.TryGetValue(type, out UnityBindingTypeReport? report)
                ? report.rilsType
                : RilsTypeName(type);
        }

        internal static string? RilsScalarType(Type type)
        {
            if (type == typeof(bool)) return "bool";
            if (type == typeof(sbyte)) return "i8";
            if (type == typeof(short)) return "i16";
            if (type == typeof(int)) return "i32";
            if (type == typeof(long)) return "i64";
            if (type == typeof(byte)) return "u8";
            if (type == typeof(ushort)) return "u16";
            if (type == typeof(uint)) return "u32";
            if (type == typeof(ulong)) return "u64";
            if (type == typeof(float)) return "f32";
            if (type == typeof(double)) return "f64";
            if (type == typeof(char)) return "char";
            return null;
        }

        private static string Parameters(params string[] parameters) =>
            string.Join(",", parameters.Where(parameter => !string.IsNullOrEmpty(parameter)));

        private static bool IsByRefLike(Type type) => type.CustomAttributes.Any(attribute =>
            string.Equals(
                attribute.AttributeType.FullName,
                "System.Runtime.CompilerServices.IsByRefLikeAttribute",
                StringComparison.Ordinal));

        private static string RilsTypeName(Type type)
        {
            var modules = (type.Namespace ?? string.Empty)
                .Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(SnakeCase)
                .ToList();
            var declaring = new Stack<Type>();
            for (Type? current = type.DeclaringType; current != null; current = current.DeclaringType)
                declaring.Push(current);
            modules.AddRange(declaring.Select(owner => SnakeCase(owner.Name)));
            string module = string.Join("::", modules);
            return string.IsNullOrEmpty(module) ? type.Name : module + "::" + type.Name;
        }

        private static (ulong Low, ulong High) EnumRawBits(object value, Type underlying)
        {
            if (underlying == typeof(sbyte)) return (unchecked((byte)(sbyte)value), 0);
            if (underlying == typeof(short)) return (unchecked((ushort)(short)value), 0);
            if (underlying == typeof(int)) return (unchecked((uint)(int)value), 0);
            if (underlying == typeof(long)) return (unchecked((ulong)(long)value), 0);
            if (underlying == typeof(byte)) return ((byte)value, 0);
            if (underlying == typeof(ushort)) return ((ushort)value, 0);
            if (underlying == typeof(uint)) return ((uint)value, 0);
            if (underlying == typeof(ulong)) return ((ulong)value, 0);
            throw new NotSupportedException($"Unsupported enum underlying type '{underlying}'.");
        }

        private static string RilsModuleName(Type type)
        {
            string module = string.Join("::", (type.Namespace ?? string.Empty)
                .Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(SnakeCase));
            string name = SnakeCase(type.Name);
            return string.IsNullOrEmpty(module) ? name : module + "::" + name;
        }

        private static string SnakeCase(string value)
        {
            var output = new System.Text.StringBuilder(value.Length + 8);
            for (int index = 0; index < value.Length; index++)
            {
                char current = value[index];
                bool boundary = index > 0 && char.IsUpper(current) &&
                    (char.IsLower(value[index - 1]) ||
                     index + 1 < value.Length && char.IsLower(value[index + 1]));
                if (boundary) output.Append('_');
                output.Append(char.ToLowerInvariant(current));
            }
            return output.ToString();
        }

        private static string TypeIdentity(Type type) => type.FullName ?? type.Name;

        private static string MemberIdentity(MemberInfo member)
        {
            if (member is MethodBase method)
            {
                string genericSuffix = method.IsGenericMethodDefinition
                    ? "<" + string.Join(",", method.GetGenericArguments().Select(arg => arg.Name)) + ">"
                    : string.Empty;
                return $"{TypeIdentity(method.DeclaringType!)}.{method.Name}{genericSuffix}(" +
                       string.Join(",", method.GetParameters().Select(parameter =>
                           TypeIdentity(parameter.ParameterType))) + ")";
            }
            return $"{TypeIdentity(member.DeclaringType!)}.{member.Name}";
        }

        private static UnityBindingSkipReport Skip(string assembly, string name, string reason) =>
            new UnityBindingSkipReport { assembly = assembly, managedName = name, reason = reason };

        private static UnityBindingMember Member(
            string assembly, string managed, string rils, string parameters, string returnType,
            MemberInfo member, UnityBindingAccessor accessor, UnityBindingTypeReport owner,
            bool returnOptional = false, int outParamIndex = -1) =>
            new UnityBindingMember(
                new UnityBindingMemberReport
                {
                    assembly = assembly,
                    managedMember = managed,
                    rilsMember = rils,
                    mappedParameters = parameters,
                    mappedReturn = returnType,
                },
                member,
                accessor,
                owner,
                returnOptional: returnOptional,
                outParamIndex: outParamIndex);

        private static void SortReport(UnityBindingReport report)
        {
            report.generatedTypes.Sort((left, right) =>
                string.CompareOrdinal(left.managedType, right.managedType));
            report.skippedTypes.Sort((left, right) =>
                string.CompareOrdinal(left.managedName, right.managedName));
            report.generatedMembers.Sort((left, right) =>
            {
                int name = string.CompareOrdinal(left.rilsMember, right.rilsMember);
                return name != 0
                    ? name
                    : string.CompareOrdinal(OverloadGroupKey(left), OverloadGroupKey(right));
            });
            report.skippedMembers.Sort((left, right) =>
                string.CompareOrdinal(left.managedName, right.managedName));
            report.conflicts.Sort((left, right) =>
                string.CompareOrdinal(left.rilsMember, right.rilsMember));
        }
    }
}
