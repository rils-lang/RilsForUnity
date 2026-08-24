using Microsoft.CodeAnalysis;

namespace RilsForUnity.SourceGenerator
{
    internal static class Diagnostics
    {
        private const string Category = "Rils bindings";

        internal static readonly DiagnosticDescriptor InvalidModule = new DiagnosticDescriptor(
            "RILSUNITY001",
            "Invalid Rils module",
            "Type '{0}' cannot define Rils module '{1}': {2}",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor InvalidExport = new DiagnosticDescriptor(
            "RILSUNITY002",
            "Invalid Rils export",
            "Method '{0}' cannot be exported to Rils: {1}",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor UnsupportedType = new DiagnosticDescriptor(
            "RILSUNITY003",
            "Unsupported Rils binding type",
            "Method '{0}' uses unsupported {1} type '{2}'",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor DuplicateSignature = new DiagnosticDescriptor(
            "RILSUNITY004",
            "Duplicate mapped Rils signature",
            "Method '{0}' maps to duplicate Rils signature '{1}'",
            Category,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);
    }
}
