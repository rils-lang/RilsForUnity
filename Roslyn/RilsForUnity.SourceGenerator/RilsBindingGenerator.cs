using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RilsForUnity.SourceGenerator
{
    [Generator(LanguageNames.CSharp)]
    public sealed class RilsBindingGenerator : IIncrementalGenerator
    {
        private const string ModuleAttribute = "RilsForUnity.RilsModuleAttribute";
        private const string ExportAttribute = "RilsForUnity.RilsExportAttribute";

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            IncrementalValuesProvider<ModuleCandidate> modules = context.SyntaxProvider
                .ForAttributeWithMetadataName(
                    ModuleAttribute,
                    static (node, _) => node is ClassDeclarationSyntax,
                    static (attributeContext, cancellationToken) =>
                        CreateModule(attributeContext, cancellationToken));

            IncrementalValueProvider<(Compilation Left, ImmutableArray<ModuleCandidate> Right)> input =
                context.CompilationProvider.Combine(modules.Collect());
            context.RegisterSourceOutput(input, static (productionContext, value) =>
                Execute(productionContext, value.Left, value.Right));
        }

        private static ModuleCandidate CreateModule(
            GeneratorAttributeSyntaxContext context,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var type = (INamedTypeSymbol)context.TargetSymbol;
            AttributeData attribute = context.Attributes[0];
            Location location = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation()
                                ?? type.Locations.FirstOrDefault()
                                ?? Location.None;
            string moduleName = attribute.ConstructorArguments.Length == 1
                ? attribute.ConstructorArguments[0].Value as string ?? string.Empty
                : string.Empty;
            var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();

            string reason = string.Empty;
            if (!type.IsStatic || type.TypeKind != TypeKind.Class)
                reason = "the attribute target must be a static class";
            else if (type.IsGenericType)
                reason = "generic static classes are not supported";
            else if (!IsPath(moduleName))
                reason = "the module name must be a non-empty 'name::nested_name' path";
            if (reason.Length != 0)
            {
                diagnostics.Add(Diagnostic.Create(
                    Diagnostics.InvalidModule,
                    location,
                    type.ToDisplayString(),
                    moduleName,
                    reason));
            }
            return new ModuleCandidate(type, moduleName, location, diagnostics.ToImmutable());
        }

        private static void Execute(
            SourceProductionContext context,
            Compilation compilation,
            ImmutableArray<ModuleCandidate> modules)
        {
            foreach (Diagnostic diagnostic in modules.SelectMany(module => module.Diagnostics))
                context.ReportDiagnostic(diagnostic);

            string assemblyName = compilation.AssemblyName ?? "Assembly-CSharp";
            var bindings = new List<MethodBinding>();
            var signatures = new Dictionary<string, MethodBinding>(StringComparer.Ordinal);
            foreach (ModuleCandidate module in modules
                         .Where(candidate => candidate.Diagnostics.IsEmpty)
                         .GroupBy(candidate => candidate.Type, SymbolEqualityComparer.Default)
                         .Select(group => group.First())
                         .OrderBy(candidate => candidate.ModuleName, StringComparer.Ordinal)
                         .ThenBy(candidate => candidate.Type.ToDisplayString(), StringComparer.Ordinal))
            {
                CollectMethods(context, assemblyName, module, bindings, signatures);
            }

            if (bindings.Count == 0) return;
            bindings.Sort((left, right) => string.Compare(
                left.CanonicalName, right.CanonicalName, StringComparison.Ordinal));
            context.AddSource(
                "RilsProjectLocalBindings.g.cs",
                SourceEmitter.Emit(assemblyName, bindings));
        }

        private static void CollectMethods(
            SourceProductionContext context,
            string assemblyName,
            ModuleCandidate module,
            List<MethodBinding> output,
            Dictionary<string, MethodBinding> signatures)
        {
            foreach (IMethodSymbol method in module.Type.GetMembers().OfType<IMethodSymbol>()
                         .Where(HasExportAttribute)
                         .OrderBy(candidate => candidate.ToDisplayString(), StringComparer.Ordinal))
            {
                Location location = ExportLocation(method);
                if (!ValidateMethod(method, out string reason))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        Diagnostics.InvalidExport, location, method.ToDisplayString(), reason));
                    continue;
                }

                string exportName = ExportName(method);
                if (!IsIdentifier(exportName))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        Diagnostics.InvalidExport,
                        location,
                        method.ToDisplayString(),
                        "the exported name must be a Rils identifier"));
                    continue;
                }

                if (!TryMap(method.ReturnType, out MappedType returnType))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        Diagnostics.UnsupportedType,
                        location,
                        method.ToDisplayString(),
                        "return",
                        method.ReturnType.ToDisplayString()));
                    continue;
                }

                var parameterTypes = ImmutableArray.CreateBuilder<MappedType>(method.Parameters.Length);
                bool unsupported = false;
                foreach (IParameterSymbol parameter in method.Parameters)
                {
                    if (parameter.RefKind != RefKind.None)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            Diagnostics.InvalidExport,
                            location,
                            method.ToDisplayString(),
                            $"parameter '{parameter.Name}' uses ref/out/in transport"));
                        unsupported = true;
                        break;
                    }
                    if (!TryMap(parameter.Type, out MappedType mapped) || mapped.IsVoid)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            Diagnostics.UnsupportedType,
                            location,
                            method.ToDisplayString(),
                            $"parameter '{parameter.Name}'",
                            parameter.Type.ToDisplayString()));
                        unsupported = true;
                        break;
                    }
                    parameterTypes.Add(mapped);
                }
                if (unsupported) continue;

                string signature = module.ModuleName + "::" + exportName + "(" +
                                   string.Join(",", parameterTypes.Select(type => type.Tag)) + ")";
                string canonicalName = assemblyName + ":" +
                                       method.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                var binding = new MethodBinding(
                    method,
                    module.ModuleName,
                    exportName,
                    canonicalName,
                    returnType,
                    parameterTypes.ToImmutable());
                if (signatures.ContainsKey(signature))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        Diagnostics.DuplicateSignature,
                        location,
                        method.ToDisplayString(),
                        signature));
                    continue;
                }
                signatures.Add(signature, binding);
                output.Add(binding);
            }
        }

        private static bool ValidateMethod(IMethodSymbol method, out string reason)
        {
            if (method.MethodKind != MethodKind.Ordinary)
                reason = "only ordinary methods are supported";
            else if (!method.IsStatic)
                reason = "the first prototype supports static methods only";
            else if (method.DeclaredAccessibility != Accessibility.Public)
                reason = "the exported method must be public";
            else if (method.IsGenericMethod)
                reason = "generic methods are not supported";
            else
            {
                reason = string.Empty;
                return true;
            }
            return false;
        }

        private static bool HasExportAttribute(IMethodSymbol method) =>
            method.GetAttributes().Any(attribute =>
                attribute.AttributeClass?.ToDisplayString() == ExportAttribute);

        private static string ExportName(IMethodSymbol method)
        {
            AttributeData attribute = method.GetAttributes().First(candidate =>
                candidate.AttributeClass?.ToDisplayString() == ExportAttribute);
            if (attribute.ConstructorArguments.Length == 1)
            {
                return attribute.ConstructorArguments[0].Value as string ?? string.Empty;
            }
            return ToSnakeCase(method.Name);
        }

        private static Location ExportLocation(IMethodSymbol method)
        {
            AttributeData? attribute = method.GetAttributes().FirstOrDefault(candidate =>
                candidate.AttributeClass?.ToDisplayString() == ExportAttribute);
            return attribute?.ApplicationSyntaxReference?.GetSyntax().GetLocation()
                   ?? method.Locations.FirstOrDefault()
                   ?? Location.None;
        }

        private static bool TryMap(ITypeSymbol type, out MappedType mapped)
        {
            switch (type.SpecialType)
            {
                case SpecialType.System_Void: mapped = new MappedType("Unit", string.Empty, true); return true;
                case SpecialType.System_Boolean: mapped = new MappedType("Bool", "AsBool"); return true;
                case SpecialType.System_SByte: mapped = new MappedType("I8", "AsI8"); return true;
                case SpecialType.System_Int16: mapped = new MappedType("I16", "AsI16"); return true;
                case SpecialType.System_Int32: mapped = new MappedType("I32", "AsI32"); return true;
                case SpecialType.System_Int64: mapped = new MappedType("I64", "AsI64"); return true;
                case SpecialType.System_Byte: mapped = new MappedType("U8", "AsU8"); return true;
                case SpecialType.System_UInt16: mapped = new MappedType("U16", "AsU16"); return true;
                case SpecialType.System_UInt32: mapped = new MappedType("U32", "AsU32"); return true;
                case SpecialType.System_UInt64: mapped = new MappedType("U64", "AsU64"); return true;
                case SpecialType.System_Single: mapped = new MappedType("F32", "AsF32"); return true;
                case SpecialType.System_Double: mapped = new MappedType("F64", "AsF64"); return true;
                default: mapped = default; return false;
            }
        }

        private static bool IsPath(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string[] segments = value.Split(new[] { "::" }, StringSplitOptions.None);
            return segments.Length != 0 && segments.All(IsIdentifier);
        }

        private static bool IsIdentifier(string value)
        {
            if (string.IsNullOrEmpty(value) || !(value[0] == '_' || char.IsLetter(value[0]))) return false;
            for (int index = 1; index < value.Length; index++)
            {
                if (!(value[index] == '_' || char.IsLetterOrDigit(value[index]))) return false;
            }
            return true;
        }

        private static string ToSnakeCase(string value)
        {
            var output = new System.Text.StringBuilder(value.Length + 4);
            for (int index = 0; index < value.Length; index++)
            {
                char current = value[index];
                if (index != 0 && char.IsUpper(current) &&
                    (char.IsLower(value[index - 1]) ||
                     index + 1 < value.Length && char.IsLower(value[index + 1])))
                {
                    output.Append('_');
                }
                output.Append(char.ToLowerInvariant(current));
            }
            return output.ToString();
        }
    }
}
