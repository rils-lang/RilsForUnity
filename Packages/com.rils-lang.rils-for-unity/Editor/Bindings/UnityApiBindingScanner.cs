using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
                    enumUnderlying = RilsTransportType(underlying,
                        new Dictionary<Type, UnityBindingTypeReport>()),
                    enumFlags = type.IsDefined(typeof(FlagsAttribute), inherit: false),
                    enumVariants = type.GetFields(BindingFlags.Public | BindingFlags.Static)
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
                string member = owner.rilsType + "::" + SnakeCase(field.Name);
                if (!IsTransportable(field.FieldType, types, allowVoid: false, out string reason))
                {
                    report.skippedMembers.Add(Skip(assembly, MemberIdentity(field), reason));
                    continue;
                }
                string receiver = field.IsStatic ? string.Empty : owner.rilsType;
                candidates.Add(Member(assembly, MemberIdentity(field), member,
                    Parameters(receiver), RilsTransportType(field.FieldType, types),
                    field, UnityBindingAccessor.FieldGet, owner));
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
                            Parameters(receiver, RilsTransportType(field.FieldType, types)), "()",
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
                    candidates.Add(Member(assembly, MemberIdentity(property) + " [get]",
                        owner.rilsType + "::" + SnakeCase(property.Name), Parameters(receiver),
                        RilsTransportType(property.PropertyType, types), property,
                        UnityBindingAccessor.PropertyGet, owner));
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
                            Parameters(receiver, RilsTransportType(property.PropertyType, types)), "()",
                            property, UnityBindingAccessor.PropertySet, owner));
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
                if (method.IsSpecialName) continue;
                if (SkipObsolete(assembly, method, report)) continue;
                AddCallable(assembly, method, owner.rilsType + "::" + SnakeCase(method.Name),
                    types, candidates, report);
            }
        }

        private static void AddCallable(
            string assembly,
            MethodBase method,
            string rilsName,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            List<UnityBindingMember> candidates,
            UnityBindingReport report)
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
            foreach (ParameterInfo parameter in method.GetParameters())
            {
                if (parameter.ParameterType.IsByRef || parameter.IsOut || parameter.IsRetval)
                {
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
            mappedParameters.AddRange(method.GetParameters()
                .Select(parameter => RilsTransportType(parameter.ParameterType, types)));
            string mappedReturn = method is ConstructorInfo
                ? RilsTypeName(method.DeclaringType!)
                : RilsTransportType(((MethodInfo)method).ReturnType, types);
            candidates.Add(Member(assembly, identity, rilsName,
                string.Join(",", mappedParameters), mappedReturn, method,
                method is ConstructorInfo ? UnityBindingAccessor.Constructor : UnityBindingAccessor.Method,
                types[method.DeclaringType!]));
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
            if (genericArgs.Length != 1) return false;
            Type tp = genericArgs[0];
            if (method.ReturnType != tp) return false;

            ParameterInfo[] parameters = method.GetParameters();
            foreach (ParameterInfo parameter in parameters)
            {
                if (parameter.ParameterType.IsByRef || parameter.IsOut || parameter.IsRetval)
                    return false;
                if (parameter.ParameterType == typeof(string) || parameter.ParameterType.IsEnum)
                    return false;
                if (!IsTransportable(parameter.ParameterType, types, allowVoid: false, out _))
                    return false;
            }

            if (!TryFindCompanionTypeMethod(method, parameters, out MethodInfo? companion, out int typeArgIndex))
                return false;

            Type? baseConstraint = ResolveGenericHostBaseType(tp, companion!, types);
            if (baseConstraint == null || !types.TryGetValue(baseConstraint, out UnityBindingTypeReport? baseReport) ||
                baseReport.transport != "HostHandle")
            {
                return false;
            }

            bool returnOptional = IsOptionalGenericLookup(method.Name);
            string tpName = string.IsNullOrWhiteSpace(tp.Name) ? "T" : tp.Name;
            var mappedParameters = new List<string>();
            if (!method.IsStatic)
                mappedParameters.Add(RilsTypeName(method.DeclaringType!));
            mappedParameters.AddRange(parameters.Select(p => RilsTransportType(p.ParameterType, types)));
            string mappedReturn = returnOptional ? $"Option<{tpName}>" : tpName;

            candidates.Add(new UnityBindingMember(
                new UnityBindingMemberReport
                {
                    assembly = assembly,
                    managedMember = identity,
                    rilsMember = rilsName,
                    genericTypeParamName = tpName,
                    genericTypeParamBase = baseReport.rilsType,
                    mappedParameters = string.Join(",", mappedParameters),
                    mappedReturn = mappedReturn,
                },
                method,
                UnityBindingAccessor.Method,
                types[method.DeclaringType!],
                companionTypeMethod: companion,
                companionTypeArgIndex: typeArgIndex,
                returnOptional: returnOptional));
            return true;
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

        private static Type? ResolveGenericHostBaseType(
            Type typeParam,
            MethodInfo companion,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            foreach (Type constraint in typeParam.GetGenericParameterConstraints())
            {
                if (typeof(UnityObject).IsAssignableFrom(constraint) && types.ContainsKey(constraint))
                    return constraint;
            }
            if (typeof(UnityObject).IsAssignableFrom(companion.ReturnType) && types.ContainsKey(companion.ReturnType))
                return companion.ReturnType;
            return null;
        }

        private static bool IsOptionalGenericLookup(string methodName) =>
            methodName.StartsWith("Get", StringComparison.Ordinal) ||
            methodName.StartsWith("Find", StringComparison.Ordinal) ||
            methodName.StartsWith("Load", StringComparison.Ordinal) ||
            methodName.StartsWith("Try", StringComparison.Ordinal);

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

        private static string OverloadGroupKey(UnityBindingMemberReport report) =>
            string.IsNullOrEmpty(report.genericTypeParamName)
                ? report.mappedParameters
                : "<1>\0" + report.mappedParameters;

        private static UnityBindingMember? PreferredEquivalentMember(
            IReadOnlyList<UnityBindingMember> members)
        {
            UnityBindingMember[] nonUnit = members
                .Where(member => member.Report.mappedReturn != "()")
                .ToArray();
            if (nonUnit.Length == 1) return nonUnit[0];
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

        private static string RilsTransportType(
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
            MemberInfo member, UnityBindingAccessor accessor, UnityBindingTypeReport owner) =>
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
                owner);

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
