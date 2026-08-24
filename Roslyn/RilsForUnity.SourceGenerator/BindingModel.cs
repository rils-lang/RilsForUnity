using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace RilsForUnity.SourceGenerator
{
    internal sealed class ModuleCandidate
    {
        internal ModuleCandidate(
            INamedTypeSymbol type,
            string moduleName,
            Location location,
            ImmutableArray<Diagnostic> diagnostics)
        {
            Type = type;
            ModuleName = moduleName;
            Location = location;
            Diagnostics = diagnostics;
        }

        internal INamedTypeSymbol Type { get; }
        internal string ModuleName { get; }
        internal Location Location { get; }
        internal ImmutableArray<Diagnostic> Diagnostics { get; }
    }

    internal sealed class MethodBinding
    {
        internal MethodBinding(
            IMethodSymbol method,
            string moduleName,
            string exportName,
            string canonicalName,
            MappedType returnType,
            ImmutableArray<MappedType> parameterTypes)
        {
            Method = method;
            ModuleName = moduleName;
            ExportName = exportName;
            CanonicalName = canonicalName;
            ReturnType = returnType;
            ParameterTypes = parameterTypes;
        }

        internal IMethodSymbol Method { get; }
        internal string ModuleName { get; }
        internal string ExportName { get; }
        internal string RilsName => ModuleName + "::" + ExportName;
        internal string CanonicalName { get; }
        internal MappedType ReturnType { get; }
        internal ImmutableArray<MappedType> ParameterTypes { get; }
    }

    internal readonly struct MappedType
    {
        internal MappedType(string tag, string readMethod, bool isVoid = false)
        {
            Tag = tag;
            ReadMethod = readMethod;
            IsVoid = isVoid;
        }

        internal string Tag { get; }
        internal string ReadMethod { get; }
        internal bool IsVoid { get; }
    }
}
