using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RilsForUnity.SourceGenerator;

internal static class Program
{
    private static int Main()
    {
        try
        {
            GeneratesStaticModuleBindings();
            MapsPrimitiveScalarParameters();
            ReportsUnsupportedTypes();
            ReportsInvalidExplicitNames();
            Console.WriteLine("RilsForUnity.SourceGenerator tests passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void GeneratesStaticModuleBindings()
    {
        const string source = RuntimeStubs + """
            namespace Game
            {
                [RilsForUnity.RilsModule("game::math")]
                public static class LocalMath
                {
                    [RilsForUnity.RilsExport]
                    public static int Add(int left, int right) => left + right;

                    [RilsForUnity.RilsExport("set_ready")]
                    public static void SetReady(bool ready) { }
                }
            }
            """;
        GeneratorRun run = Run(source);
        AssertNoErrors(run);
        string generated = string.Join("\n", run.Result.GeneratedTrees.Select(tree => tree.GetText().ToString()));
        Require(generated.Contains("\"game::math::add\"", StringComparison.Ordinal),
            "The generated module did not contain game::math::add.");
        Require(generated.Contains("global::Game.LocalMath.@Add(arguments[0].AsI32(), arguments[1].AsI32())",
                StringComparison.Ordinal),
            "The generated handler did not directly invoke LocalMath.Add.");
        Require(generated.Contains("InstallWithManifest", StringComparison.Ordinal),
            "The generated provider did not expose an automatic manifest.");
    }

    private static void MapsPrimitiveScalarParameters()
    {
        const string source = RuntimeStubs + """
            [RilsForUnity.RilsModule("scalar_matrix")]
            public static class ScalarMatrix
            {
                [RilsForUnity.RilsExport]
                public static void Accept(
                    bool boolean, sbyte i8, short i16, int i32, long i64,
                    byte u8, ushort u16, uint u32, ulong u64, float f32, double f64) { }
            }
            """;
        GeneratorRun run = Run(source);
        AssertNoErrors(run);
        string generated = string.Join("\n", run.Result.GeneratedTrees.Select(tree => tree.GetText().ToString()));
        string[] readers =
        {
            "AsBool()", "AsI8()", "AsI16()", "AsI32()", "AsI64()",
            "AsU8()", "AsU16()", "AsU32()", "AsU64()", "AsF32()", "AsF64()",
        };
        foreach (string reader in readers)
            Require(generated.Contains(reader, StringComparison.Ordinal), $"Missing scalar reader {reader}.");
    }

    private static void ReportsUnsupportedTypes()
    {
        const string source = RuntimeStubs + """
            [RilsForUnity.RilsModule("game::text")]
            public static class TextApi
            {
                [RilsForUnity.RilsExport]
                public static string Echo(string value) => value;
            }
            """;
        GeneratorRun run = Run(source);
        Require(run.Result.Diagnostics.Any(diagnostic => diagnostic.Id == "RILSUNITY003"),
            "Unsupported string transport did not produce RILSUNITY003.");
    }

    private static void ReportsInvalidExplicitNames()
    {
        const string source = RuntimeStubs + """
            [RilsForUnity.RilsModule("game::invalid")]
            public static class InvalidApi
            {
                [RilsForUnity.RilsExport("")]
                public static int Value() => 1;
            }
            """;
        GeneratorRun run = Run(source);
        Require(run.Result.Diagnostics.Any(diagnostic => diagnostic.Id == "RILSUNITY002"),
            "An empty explicit export name did not produce RILSUNITY002.");
    }

    private static GeneratorRun Run(string source)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.CSharp9);
        SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions);
        var compilation = CSharpCompilation.Create(
            "Game.Bindings",
            new[] { syntaxTree },
            PlatformReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            new[] { new RilsBindingGenerator().AsSourceGenerator() },
            parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out Compilation outputCompilation,
            out ImmutableArray<Diagnostic> driverDiagnostics);
        return new GeneratorRun(driver.GetRunResult(), outputCompilation, driverDiagnostics);
    }

    private static IEnumerable<MetadataReference> PlatformReferences()
    {
        string trustedAssemblies = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
                                   ?? throw new InvalidOperationException("Platform assemblies are unavailable.");
        return trustedAssemblies.Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
    }

    private static void AssertNoErrors(GeneratorRun run)
    {
        Diagnostic[] errors = run.DriverDiagnostics
            .Concat(run.Result.Diagnostics)
            .Concat(run.OutputCompilation.GetDiagnostics())
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        if (errors.Length != 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class GeneratorRun
    {
        internal GeneratorRun(
            GeneratorDriverRunResult result,
            Compilation outputCompilation,
            ImmutableArray<Diagnostic> driverDiagnostics)
        {
            Result = result;
            OutputCompilation = outputCompilation;
            DriverDiagnostics = driverDiagnostics;
        }

        internal GeneratorDriverRunResult Result { get; }
        internal Compilation OutputCompilation { get; }
        internal ImmutableArray<Diagnostic> DriverDiagnostics { get; }
    }

    private const string RuntimeStubs = @"
#nullable enable
namespace UnityEditor
{
    public sealed class InitializeOnLoadMethodAttribute : System.Attribute { }
}
namespace UnityEngine
{
    public enum RuntimeInitializeLoadType { BeforeSceneLoad }
    public sealed class RuntimeInitializeOnLoadMethodAttribute : System.Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
    }
}
namespace RilsForUnity
{
    [System.AttributeUsage(System.AttributeTargets.Class)]
    public sealed class RilsModuleAttribute : System.Attribute
    {
        public RilsModuleAttribute(string name) { }
    }
    [System.AttributeUsage(System.AttributeTargets.Method)]
    public sealed class RilsExportAttribute : System.Attribute
    {
        public RilsExportAttribute() { }
        public RilsExportAttribute(string name) { }
    }
    public sealed class UnityObjectHandleTable { }
    [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class RilsGeneratedBindingProviderAttribute : System.Attribute
    {
        public RilsGeneratedBindingProviderAttribute(System.Type providerType) { }
    }
    public interface IRilsGeneratedBindingProvider
    {
        void Install();
    }
    public static class UnityGeneratedBindingRegistry
    {
        public static void InstallWithManifest(
            string id,
            System.Action<Rils.CSharp.RilsHostRegistry, UnityObjectHandleTable> register,
            System.Action<Rils.CSharp.RilsHostRegistry> allow,
            System.Func<byte[]> manifest) { }
    }
}
namespace Rils.CSharp
{
    public enum RilsValueTag { Unit, Bool, I8, I16, I32, I64, U8, U16, U32, U64, F32, F64 }
    public enum RilsHostReceiver { None }
    public sealed class RilsHostParameter
    {
        public RilsHostParameter(RilsValueTag tag) { }
    }
    public sealed class RilsHostTypeDescriptor { }
    public sealed class RilsHostFunctionDescriptor
    {
        public RilsHostFunctionDescriptor(
            ulong id, string name, string capability, RilsHostParameter result,
            System.Collections.Generic.IReadOnlyList<RilsHostParameter> parameters,
            RilsHostReceiver receiver = RilsHostReceiver.None,
            string? managedMemberName = null) { }
    }
    public static class RilsHostStableId
    {
        public static ulong FromCanonicalName(string name) => 1;
    }
    public static class RilsHostManifestBuilder
    {
        public static byte[] Build(
            System.Collections.Generic.IReadOnlyList<RilsHostTypeDescriptor> types,
            System.Collections.Generic.IReadOnlyList<RilsHostFunctionDescriptor> functions) => new byte[0];
    }
    public delegate RilsValue RilsSpanHostHandler(System.ReadOnlySpan<RilsValue> arguments);
    public sealed class RilsHostFunction
    {
        public RilsHostFunction(RilsHostFunctionDescriptor descriptor, System.Func<RilsValue[], RilsValue> handler) { }
        public static RilsHostFunction FromSpan(RilsHostFunctionDescriptor descriptor, RilsSpanHostHandler handler) => new RilsHostFunction(descriptor, _ => default);
    }
    public sealed class RilsHostRegistry
    {
        public void Register(RilsHostFunction function) { }
        public void AllowCapability(string capability) { }
    }
    public readonly struct RilsValue
    {
        public static RilsValue Unit => default;
        public static RilsValue From(bool value) => default;
        public static RilsValue From(sbyte value) => default;
        public static RilsValue From(short value) => default;
        public static RilsValue From(int value) => default;
        public static RilsValue From(long value) => default;
        public static RilsValue From(byte value) => default;
        public static RilsValue From(ushort value) => default;
        public static RilsValue From(uint value) => default;
        public static RilsValue From(ulong value) => default;
        public static RilsValue From(float value) => default;
        public static RilsValue From(double value) => default;
        public bool AsBool() => default;
        public sbyte AsI8() => default;
        public short AsI16() => default;
        public int AsI32() => default;
        public long AsI64() => default;
        public byte AsU8() => default;
        public ushort AsU16() => default;
        public uint AsU32() => default;
        public ulong AsU64() => default;
        public float AsF32() => default;
        public double AsF64() => default;
    }
}";
}
