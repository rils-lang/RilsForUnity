#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Rils.Unity.Editor
{
    internal sealed class RilsBehaviourScannedEntry
    {
        internal string EntryId { get; }
        internal RilsLifecycleFlags LifecycleFlags { get; }
        internal IReadOnlyList<RilsSerializedFieldSchema> SerializedFields { get; }
        internal IReadOnlyList<RilsSerializedStructSchema> NestedStructs { get; }
        internal IReadOnlyList<RilsSerializedEnumSchema> NestedEnums { get; }

        internal RilsBehaviourScannedEntry(
            string entryId,
            RilsLifecycleFlags lifecycleFlags,
            IReadOnlyList<RilsSerializedFieldSchema> serializedFields,
            IReadOnlyList<RilsSerializedStructSchema> nestedStructs,
            IReadOnlyList<RilsSerializedEnumSchema> nestedEnums)
        {
            EntryId = entryId;
            LifecycleFlags = lifecycleFlags;
            SerializedFields = serializedFields;
            NestedStructs = nestedStructs;
            NestedEnums = nestedEnums;
        }
    }

    /// Fast, zero-VM source scanner used during Unity asset import to discover `RilsBehaviour`
    /// implementations, optional `RilsPhysicsBehaviour` implementations, and serde-style
    /// `#[unity(...)]` container & field attributes across the crate and its dependency crates.
    internal static class RilsBehaviourSourceScanner
    {
        private sealed class RawStructDef
        {
            internal string QualifiedName = string.Empty;
            internal string ShortName = string.Empty;
            internal string ModulePrefix = string.Empty;
            internal bool IsSerializable;
            internal bool SkipAll;
            internal bool HasDefault;
            internal List<RawFieldDef> Fields = new List<RawFieldDef>();
            internal Dictionary<string, string> Imports = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private sealed class RawFieldDef
        {
            internal int FieldIndex;
            internal string Name = string.Empty;
            internal string DisplayName = string.Empty;
            internal string RawType = string.Empty;
            internal bool IsPublic;
            internal bool ForceSerialize;
            internal bool Skip;
            internal bool Hide;
            internal bool ReadOnly;
            internal string Header = string.Empty;
            internal string Tooltip = string.Empty;
            internal bool HasRange;
            internal double RangeMin;
            internal double RangeMax;
            internal float Space;
            internal bool Multiline;
            internal bool TextArea;
        }

        private sealed class RawEnumDef
        {
            internal string QualifiedName = string.Empty;
            internal string ShortName = string.Empty;
            internal List<string> VariantNames = new List<string>();
            internal List<bool> VariantIsUnit = new List<bool>();
        }

        private sealed class ScanWorld
        {
            internal readonly Dictionary<string, RilsLifecycleFlags> Entries =
                new Dictionary<string, RilsLifecycleFlags>(StringComparer.Ordinal);
            internal readonly HashSet<string> PhysicsTargets =
                new HashSet<string>(StringComparer.Ordinal);
            internal readonly Dictionary<string, RawStructDef> StructsByQualified =
                new Dictionary<string, RawStructDef>(StringComparer.Ordinal);
            internal readonly Dictionary<string, RawStructDef> StructsByShort =
                new Dictionary<string, RawStructDef>(StringComparer.Ordinal);
            internal readonly Dictionary<string, RawEnumDef> EnumsByQualified =
                new Dictionary<string, RawEnumDef>(StringComparer.Ordinal);
            internal readonly Dictionary<string, RawEnumDef> EnumsByShort =
                new Dictionary<string, RawEnumDef>(StringComparer.Ordinal);
            internal readonly HashSet<string> VisitedFiles =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal readonly HashSet<string> VisitedManifests =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private static readonly Regex ModuleDeclaration = new Regex(
            @"(?m)^\s*(?:pub(?:\s*\([^)]*\))?\s+)?mod\s+([A-Za-z_][A-Za-z0-9_]*)\s*;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex BehaviourImplDeclaration = new Regex(
            @"\bimpl(?:\s*<[^>]*>)?\s+(?:[A-Za-z_][A-Za-z0-9_]*::)*RilsBehaviour\s+for\s+([A-Za-z_][A-Za-z0-9_]*)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex PhysicsImplDeclaration = new Regex(
            @"\bimpl(?:\s*<[^>]*>)?\s+(?:[A-Za-z_][A-Za-z0-9_]*::)*RilsPhysicsBehaviour\s+for\s+([A-Za-z_][A-Za-z0-9_]*)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex DefaultImplDeclaration = new Regex(
            @"\bimpl(?:\s*<[^>]*>)?\s+(?:[A-Za-z_][A-Za-z0-9_]*::)*Default\s+for\s+([A-Za-z_][A-Za-z0-9_]*)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex StructDeclaration = new Regex(
            @"\b(?:pub(?:\s*\([^)]*\))?\s+)?struct\s+([A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^>]*>\s*)?\{",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex EnumDeclaration = new Regex(
            @"\b(?:pub(?:\s*\([^)]*\))?\s+)?enum\s+([A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^>]*>\s*)?\{",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex SimpleUseImport = new Regex(
            @"(?m)^\s*(?:pub\s+)?use\s+([A-Za-z_][A-Za-z0-9_:]*(?:::[A-Za-z_][A-Za-z0-9_]*)+)\s*(?:as\s+([A-Za-z_][A-Za-z0-9_]*))?\s*;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex GroupUseImport = new Regex(
            @"(?m)^\s*(?:pub\s+)?use\s+([A-Za-z_][A-Za-z0-9_:]*)::\{([^}]+)\}\s*;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static string ComputeCrateArtifactKey(string crateName)
        {
            string safe = RilsProjectManifest.SanitizeIdentifier(crateName);
            return safe + ".rilsbc";
        }

        internal static string ComputeScriptArtifactKey(string assetPath)
        {
            string normalized = (assetPath ?? string.Empty).Replace('\\', '/').TrimStart('/');
            var builder = new StringBuilder(normalized.Length + 16);
            builder.Append("scripts/");
            foreach (char ch in normalized)
            {
                builder.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
            }
            builder.Append(".rilsbc");
            return builder.ToString();
        }

        internal static IReadOnlyList<string> DiscoverCrateBehaviourEntries(string entryFullPath)
        {
            IReadOnlyList<RilsBehaviourScannedEntry> scanned = DiscoverCrateBehaviourMetadata(entryFullPath);
            var ids = new string[scanned.Count];
            for (int i = 0; i < scanned.Count; i++) ids[i] = scanned[i].EntryId;
            return ids;
        }

        internal static IReadOnlyList<string> DiscoverStandaloneScriptEntries(string sourceFullPath)
        {
            IReadOnlyList<RilsBehaviourScannedEntry> scanned = DiscoverStandaloneScriptMetadata(sourceFullPath);
            var ids = new string[scanned.Count];
            for (int i = 0; i < scanned.Count; i++) ids[i] = scanned[i].EntryId;
            return ids;
        }

        internal static IReadOnlyList<RilsBehaviourScannedEntry> DiscoverCrateBehaviourMetadata(
            string entryFullPath,
            string? manifestFullPath = null)
        {
            var world = new ScanWorld();

            // Scan dependency crates first (types only — never register their behaviours as entries of this crate).
            if (!string.IsNullOrEmpty(manifestFullPath) && File.Exists(manifestFullPath))
            {
                ScanDependencyCratesRecursive(manifestFullPath!, world);
            }

            // Scan the owning crate itself (recording entries, structs, and enums).
            ScanFileRecursive(
                Path.GetFullPath(entryFullPath),
                modulePrefix: string.Empty,
                cratePrefix: string.Empty,
                isCrateRoot: true,
                collectEntries: true,
                world);

            return FinalizeEntries(world);
        }

        internal static IReadOnlyList<RilsBehaviourScannedEntry> DiscoverStandaloneScriptMetadata(string sourceFullPath)
        {
            var world = new ScanWorld();
            if (File.Exists(sourceFullPath))
            {
                string rawSource = File.ReadAllText(sourceFullPath, Encoding.UTF8);
                ScanSingleSource(rawSource, string.Empty, string.Empty, collectEntries: true, world);
            }
            return FinalizeEntries(world);
        }

        private static void ScanDependencyCratesRecursive(string manifestFullPath, ScanWorld world)
        {
            manifestFullPath = Path.GetFullPath(manifestFullPath);
            if (!world.VisitedManifests.Add(manifestFullPath) || !File.Exists(manifestFullPath))
            {
                return;
            }

            string crateDir = Path.GetDirectoryName(manifestFullPath) ?? string.Empty;
            string folderName = Path.GetFileName(crateDir);
            RilsProjectManifest manifest;
            try
            {
                manifest = RilsProjectManifest.Parse(File.ReadAllText(manifestFullPath), folderName);
            }
            catch
            {
                return;
            }

            foreach (RilsDependencySpec dep in manifest.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep.Path)) continue;
                string depManifestPath = Path.GetFullPath(
                    Path.Combine(crateDir, dep.Path, RilsProjectManifest.FileName));
                if (!File.Exists(depManifestPath)) continue;

                // Skip scanning the core rils_for_unity runtime package (it only defines traits).
                string depFolder = Path.GetFileName(Path.GetDirectoryName(depManifestPath) ?? string.Empty);
                try
                {
                    RilsProjectManifest depManifest = RilsProjectManifest.Parse(
                        File.ReadAllText(depManifestPath),
                        depFolder);
                    if (string.Equals(depManifest.Name, "rils_for_unity", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    string? depEntry = depManifest.ResolveEntryFileFullPath(depManifestPath);
                    if (!string.IsNullOrEmpty(depEntry) && File.Exists(depEntry))
                    {
                        ScanFileRecursive(
                            Path.GetFullPath(depEntry!),
                            modulePrefix: string.Empty,
                            cratePrefix: depManifest.Name,
                            isCrateRoot: true,
                            collectEntries: false,
                            world);
                    }
                    ScanDependencyCratesRecursive(depManifestPath, world);
                }
                catch
                {
                    // Ignore malformed dependency manifests during fast editor scanning.
                }
            }
        }

        private static IReadOnlyList<RilsBehaviourScannedEntry> FinalizeEntries(ScanWorld world)
        {
            var list = new List<RilsBehaviourScannedEntry>(world.Entries.Count);
            foreach (string entryId in world.Entries.Keys)
            {
                RilsLifecycleFlags flags = RilsLifecycleFlags.All;
                if (world.PhysicsTargets.Contains(entryId))
                {
                    flags |= RilsLifecycleFlags.PhysicsEvents;
                }

                var nestedStructs = new List<RilsSerializedStructSchema>();
                var nestedEnums = new List<RilsSerializedEnumSchema>();
                var visitedStructs = new HashSet<string>(StringComparer.Ordinal);
                var visitedEnums = new HashSet<string>(StringComparer.Ordinal);

                IReadOnlyList<RilsSerializedFieldSchema> rootFields = Array.Empty<RilsSerializedFieldSchema>();
                if (world.StructsByQualified.TryGetValue(entryId, out RawStructDef? rootDef))
                {
                    visitedStructs.Add(rootDef.QualifiedName);
                    rootFields = BuildFieldsAndCollectGraph(
                        rootDef,
                        world,
                        visitedStructs,
                        visitedEnums,
                        nestedStructs,
                        nestedEnums);
                }

                list.Add(new RilsBehaviourScannedEntry(
                    entryId,
                    flags,
                    rootFields,
                    nestedStructs,
                    nestedEnums));
            }
            list.Sort((a, b) => string.CompareOrdinal(a.EntryId, b.EntryId));
            return list;
        }

        private static List<RilsSerializedFieldSchema> BuildFieldsAndCollectGraph(
            RawStructDef structDef,
            ScanWorld world,
            HashSet<string> visitedStructs,
            HashSet<string> visitedEnums,
            List<RilsSerializedStructSchema> nestedStructs,
            List<RilsSerializedEnumSchema> nestedEnums)
        {
            var result = new List<RilsSerializedFieldSchema>();
            for (int i = 0; i < structDef.Fields.Count; i++)
            {
                RawFieldDef raw = structDef.Fields[i];
                if (raw.Skip) continue;

                bool defaultExpose = !structDef.SkipAll && raw.IsPublic;
                bool serialized = defaultExpose || raw.ForceSerialize;
                if (!serialized) continue;

                string normalized = NormalizeTypeWhitespace(raw.RawType);
                bool isVec = TryUnwrapGeneric(normalized, "Vec", out string afterVec);
                string afterVecStr = isVec ? afterVec : normalized;
                bool isOption = TryUnwrapGeneric(afterVecStr, "Option", out string innerRaw);
                string leafRaw = isOption ? innerRaw : afterVecStr;

                string resolvedLeaf = ResolveImportedType(leafRaw, structDef.ModulePrefix, structDef.Imports, world);

                RawStructDef? targetStruct = ResolveStruct(resolvedLeaf, structDef.ModulePrefix, structDef.Imports, world);
                RawEnumDef? targetEnum = targetStruct == null
                    ? ResolveEnum(resolvedLeaf, structDef.ModulePrefix, structDef.Imports, world)
                    : null;

                bool serializableStruct = targetStruct != null && targetStruct.IsSerializable;
                bool unitEnum = targetEnum != null && IsAllUnitEnum(targetEnum);

                RilsSerializedFieldKind kind = RilsSerializedFieldSchema.ClassifyLeafType(
                    resolvedLeaf,
                    isSerializableStruct: _ => serializableStruct,
                    isUserEnum: _ => unitEnum);

                string canonicalInner = kind switch
                {
                    RilsSerializedFieldKind.UserStruct when targetStruct != null => targetStruct.QualifiedName,
                    RilsSerializedFieldKind.UserEnum when targetEnum != null => targetEnum.QualifiedName,
                    _ => resolvedLeaf,
                };

                bool isRequiredRef = !isOption && !isVec && kind == RilsSerializedFieldKind.UnityObject;

                result.Add(new RilsSerializedFieldSchema
                {
                    FieldIndex = raw.FieldIndex,
                    Name = raw.Name,
                    DisplayName = raw.DisplayName,
                    RilsType = normalized,
                    InnerTypeName = canonicalInner,
                    Kind = kind,
                    IsOption = isOption,
                    IsVec = isVec,
                    IsRequiredReference = isRequiredRef,
                    IsHidden = raw.Hide,
                    IsReadOnly = raw.ReadOnly,
                    Header = raw.Header,
                    Tooltip = raw.Tooltip,
                    HasRange = raw.HasRange,
                    RangeMin = raw.RangeMin,
                    RangeMax = raw.RangeMax,
                    Space = raw.Space,
                    Multiline = raw.Multiline,
                    TextArea = raw.TextArea,
                });

                if (kind == RilsSerializedFieldKind.UserStruct
                    && targetStruct != null
                    && visitedStructs.Add(targetStruct.QualifiedName))
                {
                    List<RilsSerializedFieldSchema> childFields = BuildFieldsAndCollectGraph(
                        targetStruct,
                        world,
                        visitedStructs,
                        visitedEnums,
                        nestedStructs,
                        nestedEnums);
                    nestedStructs.Add(new RilsSerializedStructSchema
                    {
                        TypeName = targetStruct.QualifiedName,
                        ShortName = targetStruct.ShortName,
                        HasDefault = targetStruct.HasDefault,
                        SkipAll = targetStruct.SkipAll,
                        Fields = childFields.ToArray(),
                    });
                }
                else if (kind == RilsSerializedFieldKind.UserEnum
                    && targetEnum != null
                    && visitedEnums.Add(targetEnum.QualifiedName))
                {
                    nestedEnums.Add(new RilsSerializedEnumSchema
                    {
                        TypeName = targetEnum.QualifiedName,
                        ShortName = targetEnum.ShortName,
                        VariantNames = targetEnum.VariantNames.ToArray(),
                        VariantIsUnit = targetEnum.VariantIsUnit.ToArray(),
                    });
                }
            }
            return result;
        }

        private static bool IsAllUnitEnum(RawEnumDef def)
        {
            if (def.VariantNames.Count == 0) return false;
            for (int i = 0; i < def.VariantIsUnit.Count; i++)
            {
                if (!def.VariantIsUnit[i]) return false;
            }
            return true;
        }

        private static RawStructDef? ResolveStruct(
            string typeName,
            string currentModule,
            Dictionary<string, string> imports,
            ScanWorld world)
        {
            if (world.StructsByQualified.TryGetValue(typeName, out RawStructDef? exact)) return exact;
            if (!string.IsNullOrEmpty(currentModule)
                && world.StructsByQualified.TryGetValue(currentModule + "::" + typeName, out RawStructDef? sibling))
            {
                return sibling;
            }
            if (imports.TryGetValue(typeName, out string? imported))
            {
                if (world.StructsByQualified.TryGetValue(imported, out RawStructDef? impExact)) return impExact;
                if (!string.IsNullOrEmpty(currentModule)
                    && world.StructsByQualified.TryGetValue(currentModule + "::" + imported, out RawStructDef? impMod))
                {
                    return impMod;
                }
            }
            string shortName = ShortName(typeName);
            return world.StructsByShort.TryGetValue(shortName, out RawStructDef? byShort) ? byShort : null;
        }

        private static RawEnumDef? ResolveEnum(
            string typeName,
            string currentModule,
            Dictionary<string, string> imports,
            ScanWorld world)
        {
            if (world.EnumsByQualified.TryGetValue(typeName, out RawEnumDef? exact)) return exact;
            if (!string.IsNullOrEmpty(currentModule)
                && world.EnumsByQualified.TryGetValue(currentModule + "::" + typeName, out RawEnumDef? sibling))
            {
                return sibling;
            }
            if (imports.TryGetValue(typeName, out string? imported))
            {
                if (world.EnumsByQualified.TryGetValue(imported, out RawEnumDef? impExact)) return impExact;
                if (!string.IsNullOrEmpty(currentModule)
                    && world.EnumsByQualified.TryGetValue(currentModule + "::" + imported, out RawEnumDef? impMod))
                {
                    return impMod;
                }
            }
            string shortName = ShortName(typeName);
            return world.EnumsByShort.TryGetValue(shortName, out RawEnumDef? byShort) ? byShort : null;
        }

        private static string ShortName(string typeName)
        {
            int idx = typeName.LastIndexOf("::", StringComparison.Ordinal);
            return idx >= 0 && idx + 2 < typeName.Length ? typeName.Substring(idx + 2) : typeName;
        }

        private static void ScanFileRecursive(
            string sourcePath,
            string modulePrefix,
            string cratePrefix,
            bool isCrateRoot,
            bool collectEntries,
            ScanWorld world)
        {
            sourcePath = Path.GetFullPath(sourcePath);
            if (!world.VisitedFiles.Add(sourcePath) || !File.Exists(sourcePath))
            {
                return;
            }

            string rawSource = File.ReadAllText(sourcePath, Encoding.UTF8);
            string stripped = ScanSingleSource(rawSource, modulePrefix, cratePrefix, collectEntries, world);

            string directory = Path.GetDirectoryName(sourcePath) ?? string.Empty;
            string fileName = Path.GetFileName(sourcePath);
            bool usesSameDirectory = isCrateRoot
                || string.Equals(fileName, "mod.rils", StringComparison.OrdinalIgnoreCase);
            string childDirectory = usesSameDirectory
                ? directory
                : Path.Combine(directory, Path.GetFileNameWithoutExtension(sourcePath));

            foreach (Match match in ModuleDeclaration.Matches(stripped))
            {
                string modName = match.Groups[1].Value;
                string siblingFile = Path.Combine(childDirectory, modName + ".rils");
                string nestedModFile = Path.Combine(childDirectory, modName, "mod.rils");
                string childPath = File.Exists(siblingFile) ? siblingFile : nestedModFile;
                if (!File.Exists(childPath))
                {
                    continue;
                }

                string nextPrefix = string.IsNullOrEmpty(modulePrefix)
                    ? modName
                    : modulePrefix + "::" + modName;
                ScanFileRecursive(
                    childPath,
                    nextPrefix,
                    cratePrefix,
                    isCrateRoot: false,
                    collectEntries,
                    world);
            }
        }

        private static string ScanSingleSource(
            string rawSource,
            string modulePrefix,
            string cratePrefix,
            bool collectEntries,
            ScanWorld world)
        {
            string stripped = StripCommentsAndStrings(rawSource);
            string commentsOnly = StripCommentsPreservingStrings(rawSource);

            string Qualify(string shortName)
            {
                string modQualified = string.IsNullOrEmpty(modulePrefix)
                    ? shortName
                    : modulePrefix + "::" + shortName;
                return string.IsNullOrEmpty(cratePrefix)
                    ? modQualified
                    : cratePrefix + "::" + modQualified;
            }

            if (collectEntries)
            {
                foreach (Match match in BehaviourImplDeclaration.Matches(stripped))
                {
                    string qualified = Qualify(match.Groups[1].Value);
                    if (!world.Entries.ContainsKey(qualified))
                    {
                        world.Entries[qualified] = RilsLifecycleFlags.All;
                    }
                }

                foreach (Match match in PhysicsImplDeclaration.Matches(stripped))
                {
                    world.PhysicsTargets.Add(Qualify(match.Groups[1].Value));
                }
            }

            var explicitDefaults = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match match in DefaultImplDeclaration.Matches(stripped))
            {
                explicitDefaults.Add(match.Groups[1].Value);
            }

            Dictionary<string, string> imports = ParseTypeImports(stripped);

            foreach (Match match in StructDeclaration.Matches(commentsOnly))
            {
                string structName = match.Groups[1].Value;
                int openBrace = match.Index + match.Length - 1;
                int closeBrace = FindMatchingBrace(commentsOnly, openBrace);
                if (closeBrace < 0) continue;

                List<ParsedAttribute> containerAttrs = ExtractLeadingAttributes(commentsOnly, match.Index);
                ParseContainerAttributes(
                    containerAttrs,
                    out bool isSerializable,
                    out bool skipAll,
                    out bool hasDerivedDefault);

                string qualified = Qualify(structName);
                string body = commentsOnly.Substring(openBrace + 1, closeBrace - openBrace - 1);
                List<RawFieldDef> fields = ParseRawStructFields(body);

                var def = new RawStructDef
                {
                    QualifiedName = qualified,
                    ShortName = structName,
                    ModulePrefix = string.IsNullOrEmpty(cratePrefix)
                        ? modulePrefix
                        : (string.IsNullOrEmpty(modulePrefix) ? cratePrefix : cratePrefix + "::" + modulePrefix),
                    IsSerializable = isSerializable,
                    SkipAll = skipAll,
                    HasDefault = hasDerivedDefault || explicitDefaults.Contains(structName),
                    Fields = fields,
                    Imports = imports,
                };
                world.StructsByQualified[qualified] = def;
                if (!world.StructsByShort.ContainsKey(structName))
                {
                    world.StructsByShort[structName] = def;
                }
            }

            foreach (Match match in EnumDeclaration.Matches(commentsOnly))
            {
                string enumName = match.Groups[1].Value;
                int openBrace = match.Index + match.Length - 1;
                int closeBrace = FindMatchingBrace(commentsOnly, openBrace);
                if (closeBrace < 0) continue;

                string body = commentsOnly.Substring(openBrace + 1, closeBrace - openBrace - 1);
                RawEnumDef? parsed = ParseRawEnum(Qualify(enumName), enumName, body);
                if (parsed == null) continue;
                world.EnumsByQualified[parsed.QualifiedName] = parsed;
                if (!world.EnumsByShort.ContainsKey(enumName))
                {
                    world.EnumsByShort[enumName] = parsed;
                }
            }

            return stripped;
        }

        private readonly struct ParsedAttribute
        {
            internal readonly string Path;
            internal readonly string RawArgs;

            internal ParsedAttribute(string path, string rawArgs)
            {
                Path = path;
                RawArgs = rawArgs;
            }
        }

        private static List<ParsedAttribute> ExtractLeadingAttributes(string source, int declStart)
        {
            var attrs = new List<ParsedAttribute>();
            int cursor = declStart;
            while (cursor > 0)
            {
                int i = cursor - 1;
                while (i >= 0 && char.IsWhiteSpace(source[i])) i--;
                if (i < 0 || source[i] != ']') break;

                int openBracket = FindMatchingOpenBracket(source, i);
                if (openBracket <= 0 || source[openBracket - 1] != '#') break;

                string inside = source.Substring(openBracket + 1, i - openBracket - 1).Trim();
                ParseSingleAttributeText(inside, attrs);
                cursor = openBracket - 1;
            }
            attrs.Reverse();
            return attrs;
        }

        private static List<ParsedAttribute> ExtractAttributesFromSegment(string segment, out string remainder)
        {
            var attrs = new List<ParsedAttribute>();
            int pos = 0;
            while (pos < segment.Length)
            {
                while (pos < segment.Length && char.IsWhiteSpace(segment[pos])) pos++;
                if (pos + 1 < segment.Length && segment[pos] == '#' && segment[pos + 1] == '[')
                {
                    int close = FindMatchingCloseBracket(segment, pos + 1);
                    if (close < 0) break;
                    string inside = segment.Substring(pos + 2, close - pos - 2).Trim();
                    ParseSingleAttributeText(inside, attrs);
                    pos = close + 1;
                }
                else
                {
                    break;
                }
            }
            remainder = segment.Substring(pos).Trim();
            return attrs;
        }

        private static void ParseSingleAttributeText(string inside, List<ParsedAttribute> output)
        {
            int paren = inside.IndexOf('(');
            if (paren < 0)
            {
                output.Add(new ParsedAttribute(inside.Trim(), string.Empty));
                return;
            }
            int close = FindMatchingCloseParen(inside, paren);
            if (close < 0)
            {
                output.Add(new ParsedAttribute(inside.Substring(0, paren).Trim(), string.Empty));
                return;
            }
            string path = inside.Substring(0, paren).Trim();
            string args = inside.Substring(paren + 1, close - paren - 1).Trim();
            output.Add(new ParsedAttribute(path, args));
        }

        private static void ParseContainerAttributes(
            List<ParsedAttribute> attrs,
            out bool isSerializable,
            out bool skipAll,
            out bool hasDerivedDefault)
        {
            isSerializable = false;
            skipAll = false;
            hasDerivedDefault = false;

            foreach (ParsedAttribute attr in attrs)
            {
                if (attr.Path == "derive")
                {
                    foreach (string item in SplitTopLevel(attr.RawArgs, ','))
                    {
                        if (item.Trim() == "Default") hasDerivedDefault = true;
                    }
                    continue;
                }

                if (attr.Path != "unity") continue;
                foreach (string item in SplitTopLevel(attr.RawArgs, ','))
                {
                    string trimmed = item.Trim();
                    if (trimmed == "serializable") isSerializable = true;
                    else if (trimmed == "skip_all") skipAll = true;
                }
            }
        }

        private static List<RawFieldDef> ParseRawStructFields(string body)
        {
            var result = new List<RawFieldDef>();
            List<string> chunks = SplitTopLevel(body, ',');
            int fieldIndex = 0;

            for (int i = 0; i < chunks.Count; i++)
            {
                string chunk = chunks[i].Trim();
                if (string.IsNullOrEmpty(chunk)) continue;

                List<ParsedAttribute> attrs = ExtractAttributesFromSegment(chunk, out string decl);
                if (string.IsNullOrEmpty(decl)) continue;

                bool isPublic = false;
                if (decl.StartsWith("pub", StringComparison.Ordinal)
                    && decl.Length > 3
                    && (char.IsWhiteSpace(decl[3]) || decl[3] == '('))
                {
                    int afterPub = 3;
                    while (afterPub < decl.Length && char.IsWhiteSpace(decl[afterPub])) afterPub++;
                    if (afterPub < decl.Length && decl[afterPub] == '(')
                    {
                        int closeParen = FindMatchingCloseParen(decl, afterPub);
                        if (closeParen > afterPub) afterPub = closeParen + 1;
                    }
                    else
                    {
                        isPublic = true;
                    }
                    decl = decl.Substring(afterPub).TrimStart();
                }

                int colon = decl.IndexOf(':');
                if (colon <= 0) continue;

                string fieldName = decl.Substring(0, colon).Trim();
                string rawType = decl.Substring(colon + 1).Trim();
                if (!IsValidIdentifier(fieldName) || string.IsNullOrEmpty(rawType)) continue;

                var rawField = new RawFieldDef
                {
                    FieldIndex = fieldIndex++,
                    Name = fieldName,
                    RawType = rawType,
                    IsPublic = isPublic,
                };

                ApplyFieldAttributes(attrs, rawField);
                result.Add(rawField);
            }

            return result;
        }

        private static void ApplyFieldAttributes(List<ParsedAttribute> attrs, RawFieldDef field)
        {
            foreach (ParsedAttribute attr in attrs)
            {
                if (attr.Path != "unity") continue;
                foreach (string rawItem in SplitTopLevel(attr.RawArgs, ','))
                {
                    string item = rawItem.Trim();
                    if (string.IsNullOrEmpty(item)) continue;

                    // Simple flags
                    switch (item)
                    {
                        case "serialize":
                            field.ForceSerialize = true;
                            continue;
                        case "skip":
                            field.Skip = true;
                            continue;
                        case "hide":
                            field.Hide = true;
                            continue;
                        case "read_only":
                            field.ReadOnly = true;
                            continue;
                        case "space":
                            field.Space = Math.Max(field.Space, 8f);
                            continue;
                        case "multiline":
                            field.Multiline = true;
                            continue;
                        case "text_area":
                            field.TextArea = true;
                            continue;
                    }

                    // Nested list item: e.g. range(0, 100)
                    int openParen = item.IndexOf('(');
                    int eq = FindTopLevelChar(item, '=');
                    if (openParen > 0 && (eq < 0 || openParen < eq))
                    {
                        int closeParen = FindMatchingCloseParen(item, openParen);
                        if (closeParen > openParen)
                        {
                            string listName = item.Substring(0, openParen).Trim();
                            string listArgs = item.Substring(openParen + 1, closeParen - openParen - 1).Trim();
                            if (listName == "range")
                            {
                                List<string> parts = SplitTopLevel(listArgs, ',');
                                if (parts.Count >= 2
                                    && TryParseNumber(parts[0], out double minVal)
                                    && TryParseNumber(parts[1], out double maxVal))
                                {
                                    field.HasRange = true;
                                    field.RangeMin = minVal;
                                    field.RangeMax = maxVal;
                                }
                            }
                        }
                        continue;
                    }

                    // Key = value item: header = "...", tooltip = "...", rename = "...", space = 12
                    if (eq > 0)
                    {
                        string key = item.Substring(0, eq).Trim();
                        string val = item.Substring(eq + 1).Trim();
                        switch (key)
                        {
                            case "header":
                                field.Header = UnquoteString(val);
                                break;
                            case "tooltip":
                                field.Tooltip = UnquoteString(val);
                                break;
                            case "rename":
                                field.DisplayName = UnquoteString(val);
                                break;
                            case "space":
                                if (TryParseNumber(val, out double spacePx) && spacePx >= 0)
                                {
                                    field.Space = (float)spacePx;
                                }
                                break;
                        }
                    }
                }
            }
        }

        private static RawEnumDef? ParseRawEnum(string qualifiedName, string shortName, string body)
        {
            List<string> chunks = SplitTopLevel(body, ',');
            var def = new RawEnumDef
            {
                QualifiedName = qualifiedName,
                ShortName = shortName,
            };
            for (int i = 0; i < chunks.Count; i++)
            {
                string chunk = chunks[i].Trim();
                if (string.IsNullOrEmpty(chunk)) continue;
                ExtractAttributesFromSegment(chunk, out string decl);
                if (string.IsNullOrEmpty(decl)) continue;

                int paren = decl.IndexOf('(');
                int brace = decl.IndexOf('{');
                int eq = decl.IndexOf('=');
                bool isUnit = paren < 0 && brace < 0;

                int nameEnd = decl.Length;
                if (paren >= 0 && paren < nameEnd) nameEnd = paren;
                if (brace >= 0 && brace < nameEnd) nameEnd = brace;
                if (eq >= 0 && eq < nameEnd) nameEnd = eq;

                string variantName = decl.Substring(0, nameEnd).Trim();
                if (!IsValidIdentifier(variantName)) continue;

                def.VariantNames.Add(variantName);
                def.VariantIsUnit.Add(isUnit);
            }
            return def.VariantNames.Count > 0 ? def : null;
        }

        private static Dictionary<string, string> ParseTypeImports(string strippedSource)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match match in SimpleUseImport.Matches(strippedSource))
            {
                string fullPath = match.Groups[1].Value;
                string alias = match.Groups[2].Success && !string.IsNullOrEmpty(match.Groups[2].Value)
                    ? match.Groups[2].Value
                    : ShortName(fullPath);
                if (alias != "*" && !string.IsNullOrEmpty(alias))
                {
                    map[alias] = fullPath;
                }
            }
            foreach (Match match in GroupUseImport.Matches(strippedSource))
            {
                string prefix = match.Groups[1].Value;
                string[] items = match.Groups[2].Value.Split(',');
                for (int i = 0; i < items.Length; i++)
                {
                    string item = items[i].Trim();
                    if (string.IsNullOrEmpty(item) || item == "self" || item == "*") continue;
                    string[] asParts = item.Split(new[] { " as " }, StringSplitOptions.RemoveEmptyEntries);
                    string target = asParts[0].Trim();
                    string alias = asParts.Length > 1 ? asParts[1].Trim() : ShortName(target);
                    if (!string.IsNullOrEmpty(alias))
                    {
                        map[alias] = prefix + "::" + target;
                    }
                }
            }
            return map;
        }

        private static string ResolveImportedType(
            string rawType,
            string currentModule,
            Dictionary<string, string> imports,
            ScanWorld world)
        {
            if (imports.TryGetValue(rawType, out string? mapped))
            {
                return mapped;
            }
            if (!rawType.Contains("::", StringComparison.Ordinal) && !string.IsNullOrEmpty(currentModule))
            {
                string sibling = currentModule + "::" + rawType;
                if (world.StructsByQualified.ContainsKey(sibling) || world.EnumsByQualified.ContainsKey(sibling))
                {
                    return sibling;
                }
            }
            return rawType;
        }

        private static bool TryUnwrapGeneric(string typeName, string wrapper, out string inner)
        {
            string prefix = wrapper + "<";
            string stdPrefix = "std::" + wrapper.ToLowerInvariant() + "::" + wrapper + "<";
            string corePrefix = "core::" + wrapper.ToLowerInvariant() + "::" + wrapper + "<";
            if (typeName.EndsWith(">", StringComparison.Ordinal))
            {
                if (typeName.StartsWith(prefix, StringComparison.Ordinal))
                {
                    inner = typeName.Substring(prefix.Length, typeName.Length - prefix.Length - 1).Trim();
                    return true;
                }
                if (typeName.StartsWith(stdPrefix, StringComparison.Ordinal))
                {
                    inner = typeName.Substring(stdPrefix.Length, typeName.Length - stdPrefix.Length - 1).Trim();
                    return true;
                }
                if (typeName.StartsWith(corePrefix, StringComparison.Ordinal))
                {
                    inner = typeName.Substring(corePrefix.Length, typeName.Length - corePrefix.Length - 1).Trim();
                    return true;
                }
            }
            inner = typeName;
            return false;
        }

        private static string NormalizeTypeWhitespace(string raw)
        {
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (!char.IsWhiteSpace(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool TryParseNumber(string raw, out double value)
        {
            string s = raw.Trim();
            // Strip optional Rils numeric suffix (e.g. 10.0f32, 100usize, 50i32)
            string[] suffixes = { "usize", "isize", "f64", "f32", "u128", "i128", "u64", "i64", "u32", "i32", "u16", "i16", "u8", "i8" };
            for (int i = 0; i < suffixes.Length; i++)
            {
                if (s.EndsWith(suffixes[i], StringComparison.Ordinal))
                {
                    s = s.Substring(0, s.Length - suffixes[i].Length);
                    break;
                }
            }
            s = s.Replace("_", string.Empty);
            return double.TryParse(s, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        private static string UnquoteString(string raw)
        {
            string s = raw.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                return s.Substring(1, s.Length - 2)
                    .Replace("\\\"", "\"")
                    .Replace("\\\\", "\\")
                    .Replace("\\n", "\n")
                    .Replace("\\t", "\t");
            }
            return s;
        }

        private static bool IsValidIdentifier(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (!(char.IsLetter(text[0]) || text[0] == '_')) return false;
            for (int i = 1; i < text.Length; i++)
            {
                if (!(char.IsLetterOrDigit(text[i]) || text[i] == '_')) return false;
            }
            return true;
        }

        private static int FindTopLevelChar(string text, char target)
        {
            int depth = 0;
            bool inString = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < text.Length) i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') { inString = true; continue; }
                if (c is '(' or '[' or '{' or '<') depth++;
                else if (c is ')' or ']' or '}' or '>') depth--;
                else if (c == target && depth == 0) return i;
            }
            return -1;
        }

        private static List<string> SplitTopLevel(string text, char separator)
        {
            var result = new List<string>();
            int start = 0;
            int depth = 0;
            bool inString = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < text.Length) i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') { inString = true; continue; }
                if (c is '(' or '[' or '{' or '<') depth++;
                else if (c is ')' or ']' or '}' or '>') depth--;
                else if (c == separator && depth == 0)
                {
                    result.Add(text.Substring(start, i - start));
                    start = i + 1;
                }
            }
            if (start <= text.Length)
            {
                result.Add(text.Substring(start));
            }
            return result;
        }

        private static int FindMatchingBrace(string text, int openIndex)
        {
            int depth = 0;
            bool inString = false;
            for (int i = openIndex; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < text.Length) i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') { inString = true; continue; }
                if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static int FindMatchingCloseBracket(string text, int openIndex)
        {
            int depth = 0;
            bool inString = false;
            for (int i = openIndex; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < text.Length) i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') { inString = true; continue; }
                if (c == '[') depth++;
                else if (c == ']')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static int FindMatchingOpenBracket(string text, int closeIndex)
        {
            int depth = 0;
            bool inString = false;
            for (int i = closeIndex; i >= 0; i--)
            {
                char c = text[i];
                if (c == '"' && (i == 0 || text[i - 1] != '\\'))
                {
                    inString = !inString;
                    continue;
                }
                if (inString) continue;
                if (c == ']') depth++;
                else if (c == '[')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static int FindMatchingCloseParen(string text, int openIndex)
        {
            int depth = 0;
            bool inString = false;
            for (int i = openIndex; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < text.Length) i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') { inString = true; continue; }
                if (c == '(') depth++;
                else if (c == ')')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static string StripCommentsAndStrings(string source)
        {
            var sb = new StringBuilder(source.Length);
            int i = 0;
            int n = source.Length;
            while (i < n)
            {
                char c = source[i];
                if (c == '/' && i + 1 < n && source[i + 1] == '/')
                {
                    i += 2;
                    while (i < n && source[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && i + 1 < n && source[i + 1] == '*')
                {
                    int depth = 1;
                    i += 2;
                    while (i < n && depth > 0)
                    {
                        if (source[i] == '/' && i + 1 < n && source[i + 1] == '*') { depth++; i += 2; }
                        else if (source[i] == '*' && i + 1 < n && source[i + 1] == '/') { depth--; i += 2; }
                        else
                        {
                            if (source[i] == '\n') sb.Append('\n');
                            i++;
                        }
                    }
                    continue;
                }
                if (c == '"')
                {
                    sb.Append(' ');
                    i++;
                    while (i < n)
                    {
                        if (source[i] == '\\' && i + 1 < n) { i += 2; continue; }
                        if (source[i] == '"') { i++; break; }
                        if (source[i] == '\n') sb.Append('\n');
                        i++;
                    }
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        private static string StripCommentsPreservingStrings(string source)
        {
            var sb = new StringBuilder(source.Length);
            int i = 0;
            int n = source.Length;
            while (i < n)
            {
                char c = source[i];
                if (c == '"')
                {
                    sb.Append(c);
                    i++;
                    while (i < n)
                    {
                        char sc = source[i];
                        sb.Append(sc);
                        if (sc == '\\' && i + 1 < n) { sb.Append(source[i + 1]); i += 2; continue; }
                        i++;
                        if (sc == '"') break;
                    }
                    continue;
                }
                if (c == '/' && i + 1 < n && source[i + 1] == '/')
                {
                    i += 2;
                    while (i < n && source[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && i + 1 < n && source[i + 1] == '*')
                {
                    int depth = 1;
                    i += 2;
                    while (i < n && depth > 0)
                    {
                        if (source[i] == '/' && i + 1 < n && source[i + 1] == '*') { depth++; i += 2; }
                        else if (source[i] == '*' && i + 1 < n && source[i + 1] == '/') { depth--; i += 2; }
                        else
                        {
                            if (source[i] == '\n') sb.Append('\n');
                            i++;
                        }
                    }
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }
    }
}
