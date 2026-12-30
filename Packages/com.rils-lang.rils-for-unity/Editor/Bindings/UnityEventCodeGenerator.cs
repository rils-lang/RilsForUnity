#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Scans `#[unity(event)]` structs and enums across project Rils crates and emits
    /// strongly-typed C# structs/enums with zero-reflection `IRilsEventCodec<T>` codecs
    /// into `Assets/RilsGenerated/Events/`.
    internal static class UnityEventCodeGenerator
    {
        private const string OutputRelativeDir = "Assets/RilsGenerated/Events";
        private const string AsmdefFileName = "RilsGeneratedEvents.asmdef";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private const string AsmdefJson = @"{
    ""name"": ""RilsGeneratedEvents"",
    ""rootNamespace"": ""Rils.Events"",
    ""references"": [""Rils.CSharp"", ""RilsForUnity.Runtime"", ""UnityEngine.UI""],
    ""autoReferenced"": true,
    ""noEngineReferences"": false
}
";

        [MenuItem("Rils/Generate Event Types", priority = 42)]
        private static void GenerateFromMenu()
        {
            try
            {
                int count = GenerateAll(refreshAssetDatabase: true);
                Debug.Log($"[RilsEvents] Generated C# event types for {count} #[unity(event)] declaration(s).");
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        internal static int GenerateAll(bool refreshAssetDatabase)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string outputDir = Path.Combine(projectRoot, OutputRelativeDir);

            List<string> manifests = DiscoverProjectManifests(projectRoot);
            RilsEventScanResult scan = RilsBehaviourSourceScanner.ScanEventTypes(manifests);
            IReadOnlyDictionary<string, string> files = EmitFiles(scan);

            SynchronizeDirectory(outputDir, files, scan.Events.Count > 0);
            if (refreshAssetDatabase)
            {
                AssetDatabase.Refresh();
            }
            return scan.Events.Count;
        }

        internal static IReadOnlyDictionary<string, string> EmitFiles(RilsEventScanResult scan)
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            if (scan.Events.Count == 0)
            {
                return files;
            }

            files[AsmdefFileName] = AsmdefJson;

            // Group all events and helper types by crate name -> one clean `.g.cs` per crate.
            var crateNames = new SortedSet<string>(StringComparer.Ordinal);
            var eventsByCrate = new Dictionary<string, List<RilsScannedEventType>>(StringComparer.Ordinal);
            var helperStructsByCrate = new Dictionary<string, List<RilsSerializedStructSchema>>(StringComparer.Ordinal);
            var helperEnumsByCrate = new Dictionary<string, List<RilsSerializedEnumSchema>>(StringComparer.Ordinal);
            var eventQualifiedSet = new HashSet<string>(StringComparer.Ordinal);

            foreach (RilsScannedEventType ev in scan.Events)
            {
                eventQualifiedSet.Add(ev.QualifiedName);
                crateNames.Add(ev.CrateName);
                if (!eventsByCrate.TryGetValue(ev.CrateName, out List<RilsScannedEventType>? list))
                {
                    list = new List<RilsScannedEventType>();
                    eventsByCrate[ev.CrateName] = list;
                }
                list.Add(ev);
            }

            foreach (RilsSerializedStructSchema st in scan.HelperStructs.Values)
            {
                if (eventQualifiedSet.Contains(st.TypeName)) continue;
                string crate = ExtractCrate(st.TypeName);
                crateNames.Add(crate);
                if (!helperStructsByCrate.TryGetValue(crate, out List<RilsSerializedStructSchema>? list))
                {
                    list = new List<RilsSerializedStructSchema>();
                    helperStructsByCrate[crate] = list;
                }
                list.Add(st);
            }

            foreach (RilsSerializedEnumSchema en in scan.HelperEnums.Values)
            {
                if (eventQualifiedSet.Contains(en.TypeName)) continue;
                string crate = ExtractCrate(en.TypeName);
                crateNames.Add(crate);
                if (!helperEnumsByCrate.TryGetValue(crate, out List<RilsSerializedEnumSchema>? list))
                {
                    list = new List<RilsSerializedEnumSchema>();
                    helperEnumsByCrate[crate] = list;
                }
                list.Add(en);
            }

            // Build global C# qualified type name lookup for all emitted types.
            var csTypeNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var isUnitEnumType = new HashSet<string>(StringComparer.Ordinal);

            foreach (RilsScannedEventType ev in scan.Events)
            {
                string ns = CrateNamespace(ev.CrateName);
                csTypeNames[ev.QualifiedName] = $"global::{ns}.{ToPascalIdentifier(ev.ShortName)}";
            }
            foreach (RilsSerializedStructSchema st in scan.HelperStructs.Values)
            {
                if (!csTypeNames.ContainsKey(st.TypeName))
                {
                    string ns = CrateNamespace(ExtractCrate(st.TypeName));
                    csTypeNames[st.TypeName] = $"global::{ns}.{ToPascalIdentifier(st.ShortName)}";
                }
            }
            foreach (RilsSerializedEnumSchema en in scan.HelperEnums.Values)
            {
                if (!csTypeNames.ContainsKey(en.TypeName))
                {
                    string ns = CrateNamespace(ExtractCrate(en.TypeName));
                    csTypeNames[en.TypeName] = $"global::{ns}.{ToPascalIdentifier(en.ShortName)}";
                }
                if (!eventQualifiedSet.Contains(en.TypeName) && en.IsAllUnit)
                {
                    isUnitEnumType.Add(en.TypeName);
                }
            }

            foreach (string crate in crateNames)
            {
                var sb = new StringBuilder(2048);
                string ns = CrateNamespace(crate);
                sb.AppendLine("// <auto-generated />");
                sb.AppendLine("#nullable enable");
                sb.AppendLine("using System;");
                sb.AppendLine("using System.Collections.Generic;");
                sb.AppendLine("using Rils.CSharp;");
                sb.AppendLine("using Rils.Unity;");
                sb.AppendLine("using RilsForUnity;");
                sb.AppendLine("using UnityEngine;");
                sb.AppendLine();
                sb.Append("namespace ").AppendLine(ns);
                sb.AppendLine("{");

                if (helperEnumsByCrate.TryGetValue(crate, out List<RilsSerializedEnumSchema>? hEnums))
                {
                    hEnums.Sort((a, b) => string.CompareOrdinal(a.TypeName, b.TypeName));
                    foreach (RilsSerializedEnumSchema en in hEnums)
                    {
                        if (en.IsAllUnit)
                        {
                            EmitUnitEnum(sb, en);
                        }
                        else
                        {
                            EmitTaggedEnumStruct(sb, en, isRootEvent: false, csTypeNames, isUnitEnumType);
                        }
                        sb.AppendLine();
                    }
                }

                if (helperStructsByCrate.TryGetValue(crate, out List<RilsSerializedStructSchema>? hStructs))
                {
                    hStructs.Sort((a, b) => string.CompareOrdinal(a.TypeName, b.TypeName));
                    foreach (RilsSerializedStructSchema st in hStructs)
                    {
                        EmitStruct(sb, st, isRootEvent: false, csTypeNames, isUnitEnumType);
                        sb.AppendLine();
                    }
                }

                if (eventsByCrate.TryGetValue(crate, out List<RilsScannedEventType>? evs))
                {
                    evs.Sort((a, b) => string.CompareOrdinal(a.QualifiedName, b.QualifiedName));
                    foreach (RilsScannedEventType ev in evs)
                    {
                        if (ev.IsEnum && ev.EnumSchema != null)
                        {
                            EmitTaggedEnumStruct(sb, ev.EnumSchema, isRootEvent: true, csTypeNames, isUnitEnumType);
                        }
                        else if (ev.StructSchema != null)
                        {
                            EmitStruct(sb, ev.StructSchema, isRootEvent: true, csTypeNames, isUnitEnumType);
                        }
                        sb.AppendLine();
                    }

                    // Emit static auto-registration bootstrapper for all events in this crate.
                    sb.AppendLine("    internal static class __RilsEventRegistration");
                    sb.AppendLine("    {");
                    sb.AppendLine("#if UNITY_EDITOR");
                    sb.AppendLine("        [UnityEditor.InitializeOnLoadMethod]");
                    sb.AppendLine("        private static void RegisterEditor() => RegisterAll();");
                    sb.AppendLine("#endif");
                    sb.AppendLine("        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]");
                    sb.AppendLine("        private static void RegisterRuntime() => RegisterAll();");
                    sb.AppendLine();
                    sb.AppendLine("        private static void RegisterAll()");
                    sb.AppendLine("        {");
                    foreach (RilsScannedEventType ev in evs)
                    {
                        string csName = ToPascalIdentifier(ev.ShortName);
                        sb.Append("            RilsEventCodecRegistry.Register(new ").Append(csName).AppendLine(".__Codec());");
                    }
                    sb.AppendLine("        }");
                    sb.AppendLine("    }");
                }

                sb.AppendLine("}");
                string fileName = ToPascalIdentifier(crate) + "Events.g.cs";
                files[fileName] = sb.ToString();
            }

            return files;
        }

        private static void EmitUnitEnum(StringBuilder sb, RilsSerializedEnumSchema en)
        {
            string csName = ToPascalIdentifier(en.ShortName);
            sb.Append("    public enum ").Append(csName).AppendLine(" : uint");
            sb.AppendLine("    {");
            for (int i = 0; i < en.VariantNames.Length; i++)
            {
                sb.Append("        ").Append(EscapeIdentifier(en.VariantNames[i])).Append(" = ").Append(i).AppendLine(",");
            }
            sb.AppendLine("    }");
        }

        private static void EmitStruct(
            StringBuilder sb,
            RilsSerializedStructSchema st,
            bool isRootEvent,
            Dictionary<string, string> csTypeNames,
            HashSet<string> isUnitEnumType)
        {
            string csName = ToPascalIdentifier(st.ShortName);
            sb.Append("    public struct ").Append(csName);
            if (isRootEvent) sb.Append(" : IRilsEvent");
            sb.AppendLine();
            sb.AppendLine("    {");
            if (isRootEvent)
            {
                sb.Append("        public const string TypeName = ").Append(Quote(st.TypeName)).AppendLine(";");
                sb.AppendLine("        public string RilsTypeName => TypeName;");
                sb.AppendLine();
            }

            foreach (RilsSerializedFieldSchema f in st.Fields)
            {
                string fType = MapFieldCSharpType(f, csTypeNames);
                string fName = ToPascalIdentifier(f.Name);
                sb.Append("        public ").Append(fType).Append(' ').Append(fName).AppendLine(";");
            }

            sb.AppendLine();
            sb.Append("        internal static ").Append(csName).AppendLine(
                " ReadAt(RilsInstance instance, ulong payloadHandle, RilsPathSegment[] prefix, UnityObjectHandleTable handles)");
            sb.AppendLine("        {");
            sb.Append("            var result = new ").Append(csName).AppendLine("();");
            foreach (RilsSerializedFieldSchema f in st.Fields)
            {
                string fName = ToPascalIdentifier(f.Name);
                string pathExpr = $"RilsEventCodecHelpers.CombinePath(prefix, RilsPathSegment.Field({f.FieldIndex}u))";
                EmitReadField(sb, "            ", $"result.{fName}", f, pathExpr, csTypeNames, isUnitEnumType);
            }
            sb.AppendLine("            return result;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.Append("        internal static void WriteAt(in ").Append(csName).AppendLine(
                " value, RilsPathSegment[] prefix, List<RilsFieldPathOverride> overrides, UnityObjectHandleTable handles)");
            sb.AppendLine("        {");
            foreach (RilsSerializedFieldSchema f in st.Fields)
            {
                string fName = ToPascalIdentifier(f.Name);
                string pathExpr = $"RilsEventCodecHelpers.CombinePath(prefix, RilsPathSegment.Field({f.FieldIndex}u))";
                EmitWriteField(sb, "            ", $"value.{fName}", f, pathExpr, csTypeNames, isUnitEnumType);
            }
            sb.AppendLine("        }");

            if (isRootEvent)
            {
                EmitCodecNestedClass(sb, csName, st.TypeName);
            }
            sb.AppendLine("    }");
        }

        private static void EmitTaggedEnumStruct(
            StringBuilder sb,
            RilsSerializedEnumSchema en,
            bool isRootEvent,
            Dictionary<string, string> csTypeNames,
            HashSet<string> isUnitEnumType)
        {
            string csName = ToPascalIdentifier(en.ShortName);
            sb.Append("    public struct ").Append(csName);
            if (isRootEvent) sb.Append(" : IRilsEvent");
            sb.AppendLine();
            sb.AppendLine("    {");
            if (isRootEvent)
            {
                sb.Append("        public const string TypeName = ").Append(Quote(en.TypeName)).AppendLine(";");
                sb.AppendLine("        public string RilsTypeName => TypeName;");
                sb.AppendLine();
            }

            sb.AppendLine("        public enum Kind : uint");
            sb.AppendLine("        {");
            for (int v = 0; v < en.Variants.Length; v++)
            {
                sb.Append("            ").Append(EscapeIdentifier(en.Variants[v].Name)).Append(" = ").Append(v).AppendLine(",");
            }
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        public Kind Variant;");

            for (int v = 0; v < en.Variants.Length; v++)
            {
                RilsSerializedEnumVariantSchema variant = en.Variants[v];
                foreach (RilsSerializedFieldSchema f in variant.PayloadFields)
                {
                    string fType = MapFieldCSharpType(f, csTypeNames);
                    string fName = VariantPayloadFieldName(variant.Name, f);
                    sb.Append("        public ").Append(fType).Append(' ').Append(fName).AppendLine(";");
                }
            }

            // Static factory methods for every variant.
            sb.AppendLine();
            for (int v = 0; v < en.Variants.Length; v++)
            {
                RilsSerializedEnumVariantSchema variant = en.Variants[v];
                string methodName = EscapeIdentifier(variant.Name);
                sb.Append("        public static ").Append(csName).Append(' ').Append(methodName).Append('(');
                for (int i = 0; i < variant.PayloadFields.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    RilsSerializedFieldSchema f = variant.PayloadFields[i];
                    sb.Append(MapFieldCSharpType(f, csTypeNames)).Append(' ').Append(EscapeParamName(f, i));
                }
                sb.AppendLine(")");
                sb.Append("            => new ").Append(csName).Append(" { Variant = Kind.").Append(EscapeIdentifier(variant.Name));
                for (int i = 0; i < variant.PayloadFields.Length; i++)
                {
                    RilsSerializedFieldSchema f = variant.PayloadFields[i];
                    sb.Append(", ").Append(VariantPayloadFieldName(variant.Name, f)).Append(" = ").Append(EscapeParamName(f, i));
                }
                sb.AppendLine(" };");
            }

            // ReadAt
            sb.AppendLine();
            sb.Append("        internal static ").Append(csName).AppendLine(
                " ReadAt(RilsInstance instance, ulong payloadHandle, RilsPathSegment[] prefix, UnityObjectHandleTable handles)");
            sb.AppendLine("        {");
            sb.Append("            var result = new ").Append(csName).AppendLine("();");
            sb.AppendLine("            result.Variant = (Kind)RilsEventCodecHelpers.ReadEnumTag(instance, payloadHandle, prefix);");
            sb.AppendLine("            switch (result.Variant)");
            sb.AppendLine("            {");
            for (int v = 0; v < en.Variants.Length; v++)
            {
                RilsSerializedEnumVariantSchema variant = en.Variants[v];
                if (variant.PayloadFields.Length == 0) continue;
                sb.Append("                case Kind.").Append(EscapeIdentifier(variant.Name)).AppendLine(":");
                foreach (RilsSerializedFieldSchema f in variant.PayloadFields)
                {
                    string fName = VariantPayloadFieldName(variant.Name, f);
                    string pathExpr = $"RilsEventCodecHelpers.CombinePath(prefix, RilsPathSegment.Field({f.FieldIndex}u))";
                    EmitReadField(sb, "                    ", $"result.{fName}", f, pathExpr, csTypeNames, isUnitEnumType);
                }
                sb.AppendLine("                    break;");
            }
            sb.AppendLine("            }");
            sb.AppendLine("            return result;");
            sb.AppendLine("        }");

            // WriteAt
            sb.AppendLine();
            sb.Append("        internal static void WriteAt(in ").Append(csName).AppendLine(
                " value, RilsPathSegment[] prefix, List<RilsFieldPathOverride> overrides, UnityObjectHandleTable handles, bool isOption = false)");
            sb.AppendLine("        {");
            sb.AppendLine("            overrides.Add(isOption ? RilsFieldPathOverride.OptionSomeEnum(prefix, (uint)value.Variant) : RilsFieldPathOverride.Enum(prefix, (uint)value.Variant));");
            sb.AppendLine("            switch (value.Variant)");
            sb.AppendLine("            {");
            for (int v = 0; v < en.Variants.Length; v++)
            {
                RilsSerializedEnumVariantSchema variant = en.Variants[v];
                if (variant.PayloadFields.Length == 0) continue;
                sb.Append("                case Kind.").Append(EscapeIdentifier(variant.Name)).AppendLine(":");
                foreach (RilsSerializedFieldSchema f in variant.PayloadFields)
                {
                    string fName = VariantPayloadFieldName(variant.Name, f);
                    string pathExpr = $"RilsEventCodecHelpers.CombinePath(prefix, RilsPathSegment.Field({f.FieldIndex}u))";
                    EmitWriteField(sb, "                    ", $"value.{fName}", f, pathExpr, csTypeNames, isUnitEnumType);
                }
                sb.AppendLine("                    break;");
            }
            sb.AppendLine("            }");
            sb.AppendLine("        }");

            if (isRootEvent)
            {
                EmitCodecNestedClass(sb, csName, en.TypeName);
            }
            sb.AppendLine("    }");
        }

        private static void EmitCodecNestedClass(StringBuilder sb, string csName, string rilsTypeName)
        {
            sb.AppendLine();
            sb.Append("        internal sealed class __Codec : IRilsEventCodec<").Append(csName).AppendLine(">");
            sb.AppendLine("        {");
            sb.Append("            public string RilsTypeName => ").Append(Quote(rilsTypeName)).AppendLine(";");
            sb.Append("            public ").Append(csName).AppendLine(
                " ReadFrom(RilsInstance instance, ulong payloadHandle, UnityObjectHandleTable handles)");
            sb.Append("                => ").Append(csName).AppendLine(".ReadAt(instance, payloadHandle, Array.Empty<RilsPathSegment>(), handles);");
            sb.Append("            public ulong WriteTo(RilsInstance instance, in ").Append(csName).AppendLine(
                " value, UnityObjectHandleTable handles)");
            sb.AppendLine("            {");
            sb.AppendLine("                var overrides = new List<RilsFieldPathOverride>(8);");
            sb.Append("                ").Append(csName).AppendLine(".WriteAt(in value, Array.Empty<RilsPathSegment>(), overrides, handles);");
            sb.Append("                return instance.CreateRawValueWithPathOverrides(").Append(Quote(rilsTypeName)).AppendLine(", overrides);");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
        }

        private static void EmitReadField(
            StringBuilder sb,
            string indent,
            string targetExpr,
            RilsSerializedFieldSchema f,
            string pathExpr,
            Dictionary<string, string> csTypeNames,
            HashSet<string> isUnitEnumType)
        {
            RilsCollectionKind col = f.EffectiveCollectionKind;
            if (col == RilsCollectionKind.Vec || col == RilsCollectionKind.HashSet)
            {
                string elemType = MapSingleValueCSharpType(f.Kind, f.InnerTypeName, f.IsOption, csTypeNames);
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    var __colPath = ").Append(pathExpr).AppendLine(";");
                sb.Append(indent).AppendLine("    int __len = RilsEventCodecHelpers.ReadCollectionLength(instance, payloadHandle, __colPath);");
                sb.Append(indent).Append("    var __list = new List<").Append(elemType).AppendLine(">(__len);");
                sb.Append(indent).AppendLine("    for (int __i = 0; __i < __len; __i++)");
                sb.Append(indent).AppendLine("    {");
                sb.Append(indent).Append("        ").Append(elemType).AppendLine(" __item = default!;");
                EmitReadSingleValue(
                    sb,
                    indent + "        ",
                    "__item",
                    f.Kind,
                    f.InnerTypeName,
                    f.IsOption,
                    "RilsEventCodecHelpers.CombinePath(__colPath, RilsPathSegment.Element((uint)__i))",
                    csTypeNames,
                    isUnitEnumType);
                sb.Append(indent).AppendLine("        __list.Add(__item);");
                sb.Append(indent).AppendLine("    }");
                sb.Append(indent).Append("    ").Append(targetExpr).AppendLine(" = __list;");
                sb.Append(indent).AppendLine("}");
                return;
            }
            if (col == RilsCollectionKind.HashMap)
            {
                string kType = MapSingleValueCSharpType(f.KeyKind, f.KeyInnerTypeName, f.KeyIsOption, csTypeNames);
                string vType = MapSingleValueCSharpType(f.Kind, f.InnerTypeName, f.IsOption, csTypeNames);
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    var __mapPath = ").Append(pathExpr).AppendLine(";");
                sb.Append(indent).AppendLine("    int __len = RilsEventCodecHelpers.ReadCollectionLength(instance, payloadHandle, __mapPath);");
                sb.Append(indent).Append("    var __dict = new Dictionary<").Append(kType).Append(", ").Append(vType).AppendLine(">(__len);");
                sb.Append(indent).AppendLine("    for (int __i = 0; __i < __len; __i++)");
                sb.Append(indent).AppendLine("    {");
                sb.Append(indent).Append("        ").Append(kType).AppendLine(" __k = default!;");
                sb.Append(indent).Append("        ").Append(vType).AppendLine(" __v = default!;");
                EmitReadSingleValue(
                    sb,
                    indent + "        ",
                    "__k",
                    f.KeyKind,
                    f.KeyInnerTypeName,
                    f.KeyIsOption,
                    "RilsEventCodecHelpers.CombinePath(__mapPath, RilsPathSegment.Element((uint)__i), RilsPathSegment.Field(0u))",
                    csTypeNames,
                    isUnitEnumType);
                EmitReadSingleValue(
                    sb,
                    indent + "        ",
                    "__v",
                    f.Kind,
                    f.InnerTypeName,
                    f.IsOption,
                    "RilsEventCodecHelpers.CombinePath(__mapPath, RilsPathSegment.Element((uint)__i), RilsPathSegment.Field(1u))",
                    csTypeNames,
                    isUnitEnumType);
                sb.Append(indent).AppendLine("        __dict[__k] = __v;");
                sb.Append(indent).AppendLine("    }");
                sb.Append(indent).Append("    ").Append(targetExpr).AppendLine(" = __dict;");
                sb.Append(indent).AppendLine("}");
                return;
            }

            EmitReadSingleValue(sb, indent, targetExpr, f.Kind, f.InnerTypeName, f.IsOption, pathExpr, csTypeNames, isUnitEnumType);
        }

        private static void EmitReadSingleValue(
            StringBuilder sb,
            string indent,
            string targetExpr,
            RilsSerializedFieldKind kind,
            string innerType,
            bool isOption,
            string pathExpr,
            Dictionary<string, string> csTypeNames,
            HashSet<string> isUnitEnumType)
        {
            if (kind == RilsSerializedFieldKind.UserStruct && csTypeNames.TryGetValue(innerType, out string? stType))
            {
                if (isOption)
                {
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    var __p = ").Append(pathExpr).AppendLine(";");
                    sb.Append(indent).AppendLine("    instance.GetPathByHandle(payloadHandle, __p, out RilsFieldPathValueKind __ok, out _, out _);");
                    sb.Append(indent).Append("    ").Append(targetExpr).Append(" = __ok == RilsFieldPathValueKind.OptionNone ? null : ")
                        .Append(stType).AppendLine(".ReadAt(instance, payloadHandle, __p, handles);");
                    sb.Append(indent).AppendLine("}");
                }
                else
                {
                    sb.Append(indent).Append(targetExpr).Append(" = ").Append(stType)
                        .Append(".ReadAt(instance, payloadHandle, ").Append(pathExpr).AppendLine(", handles);");
                }
                return;
            }

            if (kind == RilsSerializedFieldKind.UserEnum && csTypeNames.TryGetValue(innerType, out string? enType))
            {
                if (isUnitEnumType.Contains(innerType))
                {
                    if (isOption)
                    {
                        sb.Append(indent).Append(targetExpr)
                            .Append(" = RilsEventCodecHelpers.TryReadOptionEnumTag(instance, payloadHandle, ")
                            .Append(pathExpr).Append(", out uint __tag) ? (").Append(enType).AppendLine(")__tag : null;");
                    }
                    else
                    {
                        sb.Append(indent).Append(targetExpr).Append(" = (").Append(enType)
                            .Append(")RilsEventCodecHelpers.ReadEnumTag(instance, payloadHandle, ")
                            .Append(pathExpr).AppendLine(");");
                    }
                }
                else
                {
                    if (isOption)
                    {
                        sb.Append(indent).AppendLine("{");
                        sb.Append(indent).Append("    var __p = ").Append(pathExpr).AppendLine(";");
                        sb.Append(indent).Append("    ").Append(targetExpr)
                            .Append(" = RilsEventCodecHelpers.TryReadOptionEnumTag(instance, payloadHandle, __p, out _) ? ")
                            .Append(enType).AppendLine(".ReadAt(instance, payloadHandle, __p, handles) : null;");
                        sb.Append(indent).AppendLine("}");
                    }
                    else
                    {
                        sb.Append(indent).Append(targetExpr).Append(" = ").Append(enType)
                            .Append(".ReadAt(instance, payloadHandle, ").Append(pathExpr).AppendLine(", handles);");
                    }
                }
                return;
            }

            string unpackExpr = UnpackLeafExpr(kind, innerType, "__val");
            if (isOption)
            {
                sb.Append(indent).Append(targetExpr)
                    .Append(" = RilsEventCodecHelpers.TryReadOptionLeaf(instance, payloadHandle, ")
                    .Append(pathExpr).Append(", out RilsValue __val) ? ").Append(unpackExpr).AppendLine(" : null;");
            }
            else
            {
                sb.Append(indent).Append("{ var __val = RilsEventCodecHelpers.ReadLeaf(instance, payloadHandle, ")
                    .Append(pathExpr).Append("); ").Append(targetExpr).Append(" = ").Append(unpackExpr).AppendLine("; }");
            }
        }

        private static void EmitWriteField(
            StringBuilder sb,
            string indent,
            string sourceExpr,
            RilsSerializedFieldSchema f,
            string pathExpr,
            Dictionary<string, string> csTypeNames,
            HashSet<string> isUnitEnumType)
        {
            RilsCollectionKind col = f.EffectiveCollectionKind;
            if (col == RilsCollectionKind.Vec || col == RilsCollectionKind.HashSet)
            {
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    var __colPath = ").Append(pathExpr).AppendLine(";");
                sb.Append(indent).Append("    var __list = ").Append(sourceExpr).AppendLine(";");
                sb.Append(indent).AppendLine("    int __len = __list != null ? __list.Count : 0;");
                sb.Append(indent).AppendLine("    overrides.Add(RilsFieldPathOverride.VecLength(__colPath, __len));");
                sb.Append(indent).AppendLine("    for (int __i = 0; __i < __len; __i++)");
                sb.Append(indent).AppendLine("    {");
                EmitWriteSingleValue(
                    sb,
                    indent + "        ",
                    "__list![__i]",
                    f.Kind,
                    f.InnerTypeName,
                    f.IsOption,
                    "RilsEventCodecHelpers.CombinePath(__colPath, RilsPathSegment.Element((uint)__i))",
                    csTypeNames,
                    isUnitEnumType);
                sb.Append(indent).AppendLine("    }");
                sb.Append(indent).AppendLine("}");
                return;
            }
            if (col == RilsCollectionKind.HashMap)
            {
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    var __mapPath = ").Append(pathExpr).AppendLine(";");
                sb.Append(indent).Append("    var __dict = ").Append(sourceExpr).AppendLine(";");
                sb.Append(indent).AppendLine("    int __len = __dict != null ? __dict.Count : 0;");
                sb.Append(indent).AppendLine("    overrides.Add(RilsFieldPathOverride.VecLength(__mapPath, __len));");
                sb.Append(indent).AppendLine("    if (__dict != null)");
                sb.Append(indent).AppendLine("    {");
                sb.Append(indent).AppendLine("        int __i = 0;");
                sb.Append(indent).AppendLine("        foreach (var __kv in __dict)");
                sb.Append(indent).AppendLine("        {");
                EmitWriteSingleValue(
                    sb,
                    indent + "            ",
                    "__kv.Key",
                    f.KeyKind,
                    f.KeyInnerTypeName,
                    f.KeyIsOption,
                    "RilsEventCodecHelpers.CombinePath(__mapPath, RilsPathSegment.Element((uint)__i), RilsPathSegment.Field(0u))",
                    csTypeNames,
                    isUnitEnumType);
                EmitWriteSingleValue(
                    sb,
                    indent + "            ",
                    "__kv.Value",
                    f.Kind,
                    f.InnerTypeName,
                    f.IsOption,
                    "RilsEventCodecHelpers.CombinePath(__mapPath, RilsPathSegment.Element((uint)__i), RilsPathSegment.Field(1u))",
                    csTypeNames,
                    isUnitEnumType);
                sb.Append(indent).AppendLine("            __i++;");
                sb.Append(indent).AppendLine("        }");
                sb.Append(indent).AppendLine("    }");
                sb.Append(indent).AppendLine("}");
                return;
            }

            EmitWriteSingleValue(sb, indent, sourceExpr, f.Kind, f.InnerTypeName, f.IsOption, pathExpr, csTypeNames, isUnitEnumType);
        }

        private static void EmitWriteSingleValue(
            StringBuilder sb,
            string indent,
            string sourceExpr,
            RilsSerializedFieldKind kind,
            string innerType,
            bool isOption,
            string pathExpr,
            Dictionary<string, string> csTypeNames,
            HashSet<string> isUnitEnumType)
        {
            if (kind == RilsSerializedFieldKind.UserStruct && csTypeNames.TryGetValue(innerType, out string? stType))
            {
                if (isOption)
                {
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    var __p = ").Append(pathExpr).AppendLine(";");
                    sb.Append(indent).Append("    if (").Append(sourceExpr).AppendLine(".HasValue)");
                    sb.Append(indent).AppendLine("    {");
                    sb.Append(indent).Append("        var __sv = ").Append(sourceExpr).AppendLine(".Value;");
                    sb.Append(indent).Append("        ").Append(stType).AppendLine(".WriteAt(in __sv, __p, overrides, handles);");
                    sb.Append(indent).AppendLine("    }");
                    sb.Append(indent).AppendLine("    else overrides.Add(RilsFieldPathOverride.OptionNone(__p));");
                    sb.Append(indent).AppendLine("}");
                }
                else
                {
                    sb.Append(indent).Append("{ var __sv = ").Append(sourceExpr).Append("; ")
                        .Append(stType).Append(".WriteAt(in __sv, ").Append(pathExpr).AppendLine(", overrides, handles); }");
                }
                return;
            }

            if (kind == RilsSerializedFieldKind.UserEnum && csTypeNames.TryGetValue(innerType, out string? enType))
            {
                if (isUnitEnumType.Contains(innerType))
                {
                    if (isOption)
                    {
                        sb.Append(indent).Append("if (").Append(sourceExpr).Append(" is ")
                            .Append(enType).Append(" __ev) overrides.Add(RilsFieldPathOverride.OptionSomeEnum(")
                            .Append(pathExpr).AppendLine(", (uint)__ev));");
                        sb.Append(indent).Append("else overrides.Add(RilsFieldPathOverride.OptionNone(").Append(pathExpr).AppendLine("));");
                    }
                    else
                    {
                        sb.Append(indent).Append("overrides.Add(RilsFieldPathOverride.Enum(")
                            .Append(pathExpr).Append(", (uint)").Append(sourceExpr).AppendLine("));");
                    }
                }
                else
                {
                    if (isOption)
                    {
                        sb.Append(indent).AppendLine("{");
                        sb.Append(indent).Append("    var __p = ").Append(pathExpr).AppendLine(";");
                        sb.Append(indent).Append("    if (").Append(sourceExpr).AppendLine(".HasValue)");
                        sb.Append(indent).AppendLine("    {");
                        sb.Append(indent).Append("        var __ev = ").Append(sourceExpr).AppendLine(".Value;");
                        sb.Append(indent).Append("        ").Append(enType).AppendLine(".WriteAt(in __ev, __p, overrides, handles, isOption: true);");
                        sb.Append(indent).AppendLine("    }");
                        sb.Append(indent).AppendLine("    else overrides.Add(RilsFieldPathOverride.OptionNone(__p));");
                        sb.Append(indent).AppendLine("}");
                    }
                    else
                    {
                        sb.Append(indent).Append("{ var __ev = ").Append(sourceExpr).Append("; ")
                            .Append(enType).Append(".WriteAt(in __ev, ").Append(pathExpr).AppendLine(", overrides, handles); }");
                    }
                }
                return;
            }

            bool isRefType = kind == RilsSerializedFieldKind.String || kind == RilsSerializedFieldKind.UnityObject;
            if (isOption)
            {
                if (isRefType)
                {
                    sb.Append(indent).Append("if (").Append(sourceExpr).Append(" != null) overrides.Add(RilsFieldPathOverride.OptionSome(")
                        .Append(pathExpr).Append(", ").Append(PackLeafExpr(kind, innerType, sourceExpr)).AppendLine("));");
                    sb.Append(indent).Append("else overrides.Add(RilsFieldPathOverride.OptionNone(").Append(pathExpr).AppendLine("));");
                }
                else
                {
                    sb.Append(indent).Append("if (").Append(sourceExpr).Append(".HasValue) overrides.Add(RilsFieldPathOverride.OptionSome(")
                        .Append(pathExpr).Append(", ").Append(PackLeafExpr(kind, innerType, sourceExpr + ".Value")).AppendLine("));");
                    sb.Append(indent).Append("else overrides.Add(RilsFieldPathOverride.OptionNone(").Append(pathExpr).AppendLine("));");
                }
            }
            else
            {
                sb.Append(indent).Append("overrides.Add(RilsFieldPathOverride.Leaf(")
                    .Append(pathExpr).Append(", ").Append(PackLeafExpr(kind, innerType, sourceExpr)).AppendLine("));");
            }
        }

        private static string MapFieldCSharpType(RilsSerializedFieldSchema f, Dictionary<string, string> csTypeNames)
        {
            RilsCollectionKind col = f.EffectiveCollectionKind;
            if (col == RilsCollectionKind.Vec || col == RilsCollectionKind.HashSet)
            {
                string elem = MapSingleValueCSharpType(f.Kind, f.InnerTypeName, f.IsOption, csTypeNames);
                return $"List<{elem}>";
            }
            if (col == RilsCollectionKind.HashMap)
            {
                string k = MapSingleValueCSharpType(f.KeyKind, f.KeyInnerTypeName, f.KeyIsOption, csTypeNames);
                string v = MapSingleValueCSharpType(f.Kind, f.InnerTypeName, f.IsOption, csTypeNames);
                return $"Dictionary<{k}, {v}>";
            }
            return MapSingleValueCSharpType(f.Kind, f.InnerTypeName, f.IsOption, csTypeNames);
        }

        private static string MapSingleValueCSharpType(
            RilsSerializedFieldKind kind,
            string innerType,
            bool isOption,
            Dictionary<string, string> csTypeNames)
        {
            string baseType = kind switch
            {
                RilsSerializedFieldKind.Bool => "bool",
                RilsSerializedFieldKind.Int => innerType switch
                {
                    "i8" => "sbyte",
                    "i16" => "short",
                    "u8" => "byte",
                    "u16" => "ushort",
                    "u32" => "uint",
                    _ => "int",
                },
                RilsSerializedFieldKind.Long => innerType switch
                {
                    "u64" or "usize" => "ulong",
                    _ => "long",
                },
                RilsSerializedFieldKind.Float => "float",
                RilsSerializedFieldKind.Double => "double",
                RilsSerializedFieldKind.String => "string",
                RilsSerializedFieldKind.Vector2 => "Vector2",
                RilsSerializedFieldKind.Vector3 => "Vector3",
                RilsSerializedFieldKind.Vector4 => "Vector4",
                RilsSerializedFieldKind.Color => "Color",
                RilsSerializedFieldKind.Quaternion => "Quaternion",
                RilsSerializedFieldKind.UnityObject => ResolveUnityObjectCSharpType(innerType),
                RilsSerializedFieldKind.UserStruct or RilsSerializedFieldKind.UserEnum =>
                    csTypeNames.TryGetValue(innerType, out string? mapped) ? mapped : "object",
                _ => "object",
            };
            return isOption ? baseType + "?" : baseType;
        }

        private static string ResolveUnityObjectCSharpType(string innerType)
        {
            Type? resolved = RilsUnityTypeResolver.ResolveUnityObjectType(innerType);
            if (resolved != null && !string.IsNullOrEmpty(resolved.FullName))
            {
                return "global::" + resolved.FullName.Replace('+', '.');
            }
            return "global::UnityEngine.Object";
        }

        private static string UnpackLeafExpr(RilsSerializedFieldKind kind, string innerType, string varName) => kind switch
        {
            RilsSerializedFieldKind.Bool => $"{varName}.AsBool()",
            RilsSerializedFieldKind.Int => innerType switch
            {
                "i8" => $"{varName}.AsI8()",
                "i16" => $"{varName}.AsI16()",
                "u8" => $"{varName}.AsU8()",
                "u16" => $"{varName}.AsU16()",
                "u32" => $"{varName}.AsU32()",
                _ => $"{varName}.AsI32()",
            },
            RilsSerializedFieldKind.Long => innerType switch
            {
                "u64" => $"{varName}.AsU64()",
                "usize" => $"{varName}.AsUsize().ToUInt64()",
                "isize" => $"{varName}.AsIsize().ToInt64()",
                _ => $"{varName}.AsI64()",
            },
            RilsSerializedFieldKind.Float => $"{varName}.AsF32()",
            RilsSerializedFieldKind.Double => $"{varName}.AsF64()",
            RilsSerializedFieldKind.String => $"{varName}.AsString()",
            RilsSerializedFieldKind.Vector2 => $"RilsEventCodecHelpers.UnpackVector2({varName})",
            RilsSerializedFieldKind.Vector3 => $"RilsEventCodecHelpers.UnpackVector3({varName})",
            RilsSerializedFieldKind.Vector4 => $"RilsEventCodecHelpers.UnpackVector4({varName})",
            RilsSerializedFieldKind.Color => $"RilsEventCodecHelpers.UnpackColor({varName})",
            RilsSerializedFieldKind.Quaternion => $"RilsEventCodecHelpers.UnpackQuaternion({varName})",
            RilsSerializedFieldKind.UnityObject =>
                $"RilsEventCodecHelpers.UnpackObject<{ResolveUnityObjectCSharpType(innerType)}>({varName}, handles)!",
            _ => "default!",
        };

        private static string PackLeafExpr(RilsSerializedFieldKind kind, string innerType, string expr) => kind switch
        {
            RilsSerializedFieldKind.Bool => $"RilsValue.From({expr})",
            RilsSerializedFieldKind.Int => $"RilsValue.From({expr})",
            RilsSerializedFieldKind.Long => innerType switch
            {
                "usize" => $"RilsValue.FromUsize(new UIntPtr({expr}))",
                "isize" => $"RilsValue.FromIsize(new IntPtr({expr}))",
                _ => $"RilsValue.From({expr})",
            },
            RilsSerializedFieldKind.Float => $"RilsValue.From({expr})",
            RilsSerializedFieldKind.Double => $"RilsValue.From({expr})",
            RilsSerializedFieldKind.String => $"RilsValue.From({expr} ?? string.Empty)",
            RilsSerializedFieldKind.Vector2 => $"RilsEventCodecHelpers.PackVector2({expr})",
            RilsSerializedFieldKind.Vector3 => $"RilsEventCodecHelpers.PackVector3({expr})",
            RilsSerializedFieldKind.Vector4 => $"RilsEventCodecHelpers.PackVector4({expr})",
            RilsSerializedFieldKind.Color => $"RilsEventCodecHelpers.PackColor({expr})",
            RilsSerializedFieldKind.Quaternion => $"RilsEventCodecHelpers.PackQuaternion({expr})",
            RilsSerializedFieldKind.UnityObject => $"RilsEventCodecHelpers.PackObject({expr}, handles)",
            _ => "RilsValue.Unit",
        };

        private static string VariantPayloadFieldName(string variantName, RilsSerializedFieldSchema f)
        {
            string suffix = string.IsNullOrEmpty(f.Name) || char.IsDigit(f.Name[0])
                ? "Item" + f.FieldIndex
                : ToPascalIdentifier(f.Name);
            return ToPascalIdentifier(variantName) + "_" + suffix;
        }

        private static string EscapeParamName(RilsSerializedFieldSchema f, int index)
        {
            string raw = string.IsNullOrEmpty(f.Name) || char.IsDigit(f.Name[0])
                ? "item" + index
                : ToCamelIdentifier(f.Name);
            return EscapeIdentifier(raw);
        }

        private static string CrateNamespace(string crateName) =>
            "Rils.Events." + ToPascalIdentifier(crateName);

        private static string ExtractCrate(string qualifiedName)
        {
            int sep = qualifiedName.IndexOf("::", StringComparison.Ordinal);
            return sep > 0 ? qualifiedName.Substring(0, sep) : "global";
        }

        private static string ToPascalIdentifier(string raw)
        {
            var sb = new StringBuilder(raw.Length);
            bool cap = true;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '_' || c == '-' || c == ':' || c == '.')
                {
                    cap = true;
                    continue;
                }
                if (!char.IsLetterOrDigit(c)) continue;
                sb.Append(cap ? char.ToUpperInvariant(c) : c);
                cap = false;
            }
            if (sb.Length == 0) return "Unnamed";
            if (char.IsDigit(sb[0])) sb.Insert(0, '_');
            return EscapeIdentifier(sb.ToString());
        }

        private static string ToCamelIdentifier(string raw)
        {
            string pascal = ToPascalIdentifier(raw).TrimStart('@');
            if (pascal.Length == 0) return "value";
            return char.ToLowerInvariant(pascal[0]) + pascal.Substring(1);
        }

        private static string EscapeIdentifier(string name) => name switch
        {
            "event" or "object" or "string" or "int" or "float" or "double" or "bool" or "ref" or "out"
                or "in" or "params" or "base" or "class" or "struct" or "enum" or "namespace" or "using"
                or "return" or "default" or "switch" or "case" or "break" or "new" or "null" or "true"
                or "false" or "this" or "void" or "public" or "private" or "internal" or "static" => "@" + name,
            _ => name,
        };

        private static string Quote(string value) =>
            "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        private static List<string> DiscoverProjectManifests(string projectRoot)
        {
            var results = new List<string>();
            string assetsDir = Path.Combine(projectRoot, "Assets");
            if (!Directory.Exists(assetsDir)) return results;

            foreach (string path in Directory.EnumerateFiles(assetsDir, RilsProjectManifest.FileName, SearchOption.AllDirectories))
            {
                string rel = path.Substring(projectRoot.Length).Replace('\\', '/');
                if (rel.IndexOf("/RilsGenerated/", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                results.Add(path);
            }
            results.Sort(StringComparer.OrdinalIgnoreCase);
            return results;
        }

        private static void SynchronizeDirectory(
            string outputDir,
            IReadOnlyDictionary<string, string> expectedFiles,
            bool hasAnyEvents)
        {
            if (!hasAnyEvents)
            {
                if (Directory.Exists(outputDir))
                {
                    foreach (string existing in Directory.EnumerateFiles(outputDir, "*.g.cs", SearchOption.TopDirectoryOnly))
                    {
                        File.Delete(existing);
                        string meta = existing + ".meta";
                        if (File.Exists(meta)) File.Delete(meta);
                    }
                }
                return;
            }

            Directory.CreateDirectory(outputDir);
            foreach (KeyValuePair<string, string> pair in expectedFiles)
            {
                string fullPath = Path.Combine(outputDir, pair.Key);
                byte[] bytes = Utf8.GetBytes(pair.Value.Replace("\r\n", "\n"));
                if (!File.Exists(fullPath) || !File.ReadAllBytes(fullPath).SequenceEqual(bytes))
                {
                    File.WriteAllBytes(fullPath, bytes);
                }
            }

            foreach (string existing in Directory.EnumerateFiles(outputDir, "*.g.cs", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(existing);
                if (!expectedFiles.ContainsKey(name))
                {
                    File.Delete(existing);
                    string meta = existing + ".meta";
                    if (File.Exists(meta)) File.Delete(meta);
                }
            }
        }
    }
}
