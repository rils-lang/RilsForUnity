#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Rils.CSharp;

namespace Rils.Unity.Editor
{
    internal static class UnityBindingManifestEmitter
    {
        internal static IReadOnlyDictionary<string, byte[]> Emit(UnityBindingScan scan)
        {
            var output = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            RilsHostTypeDescriptor[] types = scan.Types
                .Where(pair => pair.Value.transport != "StaticModule")
                .OrderBy(pair => InheritanceDepth(pair.Key))
                .ThenBy(pair => pair.Value.rilsType, StringComparer.Ordinal)
                .Select(pair => TypeDescriptor(pair.Value))
                .ToArray();

            foreach (IGrouping<string, UnityBindingMember> assembly in scan.Members
                         .GroupBy(member => member.Report.assembly, StringComparer.Ordinal)
                         .OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                RilsHostFunctionDescriptor[] functions = assembly
                    .Select(member => FunctionDescriptor(member, scan.Types))
                    .ToArray();
                output[SafeFileName(assembly.Key) + ".rilshm"] =
                    RilsHostManifestBuilder.Build(types, functions);
            }
            return output;
        }

        internal static RilsHostTypeDescriptor TypeDescriptor(UnityBindingTypeReport type)
        {
            if (type.transport == "HostHandle")
            {
                return new RilsHostTypeDescriptor(
                    type.rilsType,
                    string.IsNullOrEmpty(type.baseRilsType) ? null : type.baseRilsType);
            }
            if (type.transport == "Enum")
            {
                return RilsHostTypeDescriptor.Enum(
                    type.rilsType,
                    ValueTag(type.enumUnderlying),
                    type.enumFlags,
                    type.enumVariants.Select(variant => new RilsHostEnumVariantDescriptor(
                        variant.rilsName,
                        variant.rawLow,
                        variant.rawHigh)).ToArray());
            }
            if (type.transport != "InlineValue")
                throw new InvalidOperationException($"'{type.managedType}' is not a manifest value type.");
            return RilsHostTypeDescriptor.InlineValue(
                type.rilsType,
                RilsHostValueLayout.FromFields(ParseLayout(type.layout)));
        }

        internal static RilsHostFunctionDescriptor FunctionDescriptor(
            UnityBindingMember member,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types)
        {
            string canonical = member.Report.assembly + ":" + member.Report.managedMember;
            string? typeParamName = string.IsNullOrEmpty(member.Report.genericTypeParamName)
                ? null
                : member.Report.genericTypeParamName;
            RilsHostTypeParameter[]? typeParameters = typeParamName == null
                ? null
                : new[]
                {
                    new RilsHostTypeParameter(
                        typeParamName,
                        string.IsNullOrEmpty(member.Report.genericTypeParamBase)
                            ? null
                            : member.Report.genericTypeParamBase)
                };
            return new RilsHostFunctionDescriptor(
                RilsHostStableId.FromCanonicalName(canonical),
                member.Report.rilsMember,
                "unity.generated." + SafeFileName(member.Report.assembly).ToLowerInvariant(),
                Parameter(member.Report.mappedReturn, types, typeParamName),
                SplitParameters(member.Report.mappedParameters)
                    .Select(type => Parameter(type, types, typeParamName))
                    .ToArray(),
                receiver: Receiver(member),
                managedMemberName: canonical,
                typeParameters: typeParameters);
        }

        internal static RilsHostParameter Parameter(
            string name,
            IReadOnlyDictionary<Type, UnityBindingTypeReport> types,
            string? typeParamName = null)
        {
            if (name.StartsWith("Option<", StringComparison.Ordinal) && name.EndsWith(">", StringComparison.Ordinal))
            {
                string inner = name.Substring("Option<".Length, name.Length - "Option<".Length - 1).Trim();
                if (typeParamName != null && string.Equals(inner, typeParamName, StringComparison.Ordinal))
                    return RilsHostParameter.OptionalTypeParameter(typeParamName);
                return RilsHostParameter.OptionalNamedHandle(inner);
            }
            if (typeParamName != null && string.Equals(name, typeParamName, StringComparison.Ordinal))
                return RilsHostParameter.TypeParameter(typeParamName);
            switch (name)
            {
                case "()": return new RilsHostParameter(RilsValueTag.Unit);
                case "bool": return new RilsHostParameter(RilsValueTag.Bool);
                case "i8": return new RilsHostParameter(RilsValueTag.I8);
                case "i16": return new RilsHostParameter(RilsValueTag.I16);
                case "i32": return new RilsHostParameter(RilsValueTag.I32);
                case "i64": return new RilsHostParameter(RilsValueTag.I64);
                case "u8": return new RilsHostParameter(RilsValueTag.U8);
                case "u16": return new RilsHostParameter(RilsValueTag.U16);
                case "u32": return new RilsHostParameter(RilsValueTag.U32);
                case "u64": return new RilsHostParameter(RilsValueTag.U64);
                case "f32": return new RilsHostParameter(RilsValueTag.F32);
                case "f64": return new RilsHostParameter(RilsValueTag.F64);
                case "char": return new RilsHostParameter(RilsValueTag.Char);
                case "string": return new RilsHostParameter(RilsValueTag.String);
            }
            UnityBindingTypeReport? type = types.Values.FirstOrDefault(candidate =>
                string.Equals(candidate.rilsType, name, StringComparison.Ordinal));
            if (type == null)
                throw new InvalidOperationException($"Mapped type '{name}' has no generated declaration.");
            if (type.transport == "InlineValue") return RilsHostParameter.NamedValue(name);
            if (type.transport == "Enum")
                return RilsHostParameter.NamedEnum(name, ValueTag(type.enumUnderlying));
            return RilsHostParameter.NamedHandle(name);
        }

        internal static RilsValueTag ValueTag(string name) => name switch
        {
            "i8" => RilsValueTag.I8,
            "i16" => RilsValueTag.I16,
            "i32" => RilsValueTag.I32,
            "i64" => RilsValueTag.I64,
            "u8" => RilsValueTag.U8,
            "u16" => RilsValueTag.U16,
            "u32" => RilsValueTag.U32,
            "u64" => RilsValueTag.U64,
            _ => throw new InvalidOperationException($"Unsupported integer transport '{name}'."),
        };

        internal static string[] SplitParameters(string parameters) =>
            string.IsNullOrEmpty(parameters)
                ? Array.Empty<string>()
                : parameters.Split(',');

        internal static RilsHostReceiver Receiver(UnityBindingMember member)
        {
            bool isStatic;
            switch (member.Member)
            {
                case System.Reflection.MethodBase method: isStatic = method.IsStatic; break;
                case System.Reflection.FieldInfo field: isStatic = field.IsStatic; break;
                case System.Reflection.PropertyInfo property:
                    isStatic = (property.GetMethod ?? property.SetMethod)!.IsStatic;
                    break;
                default: throw new InvalidOperationException("Unsupported generated member kind.");
            }
            if (isStatic || member.Accessor == UnityBindingAccessor.Constructor)
                return RilsHostReceiver.None;
            return member.Accessor == UnityBindingAccessor.FieldSet ||
                   member.Accessor == UnityBindingAccessor.PropertySet
                ? RilsHostReceiver.RefMutSelf
                : RilsHostReceiver.RefSelf;
        }

        internal static string SafeFileName(string value)
        {
            var result = new System.Text.StringBuilder(value.Length);
            foreach (char character in value)
                result.Append(char.IsLetterOrDigit(character) || character == '_' || character == '-'
                    ? character
                    : '_');
            return result.ToString();
        }

        internal static int InheritanceDepth(Type type)
        {
            int depth = 0;
            for (Type? current = type.BaseType; current != null; current = current.BaseType)
                depth++;
            return depth;
        }

        private static RilsHostValueFieldType[] ParseLayout(string layout)
        {
            const string prefix = "fields(";
            if (!layout.StartsWith(prefix, StringComparison.Ordinal) ||
                !layout.EndsWith(")", StringComparison.Ordinal))
                throw new InvalidOperationException($"Unsupported inline layout '{layout}'.");
            string body = layout.Substring(prefix.Length, layout.Length - prefix.Length - 1);
            return body.Split(',').Select(field =>
            {
                if (!Enum.TryParse(field, ignoreCase: true, out RilsHostValueFieldType parsed))
                    throw new InvalidOperationException($"Unsupported inline field '{field}'.");
                return parsed;
            }).ToArray();
        }
    }
}
