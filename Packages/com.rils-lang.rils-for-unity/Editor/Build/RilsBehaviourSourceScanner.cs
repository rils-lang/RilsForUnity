#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Rils.Unity.Editor
{
    internal sealed class RilsBehaviourScannedEntry
    {
        internal string EntryId { get; }
        internal RilsLifecycleFlags LifecycleFlags { get; }
        internal IReadOnlyList<RilsSerializedFieldSchema> SerializedFields { get; }
        internal IReadOnlyList<RilsSerializedStructSchema> NestedStructs { get; }
        internal IReadOnlyList<RilsSerializedEnumSchema> NestedEnums { get; }
        internal IReadOnlyList<string> MissingDefaultTypes { get; }

        internal RilsBehaviourScannedEntry(
            string entryId,
            RilsLifecycleFlags lifecycleFlags,
            IReadOnlyList<RilsSerializedFieldSchema> serializedFields,
            IReadOnlyList<RilsSerializedStructSchema> nestedStructs,
            IReadOnlyList<RilsSerializedEnumSchema> nestedEnums,
            IReadOnlyList<string>? missingDefaultTypes = null)
        {
            EntryId = entryId;
            LifecycleFlags = lifecycleFlags;
            SerializedFields = serializedFields;
            NestedStructs = nestedStructs;
            NestedEnums = nestedEnums;
            MissingDefaultTypes = missingDefaultTypes ?? Array.Empty<string>();
        }
    }

    internal sealed class RilsScannedEventType
    {
        internal string QualifiedName { get; }
        internal string CrateName { get; }
        internal string ShortName { get; }
        internal bool IsEnum { get; }
        internal bool HasDefault { get; }
        internal RilsSerializedStructSchema? StructSchema { get; }
        internal RilsSerializedEnumSchema? EnumSchema { get; }

        internal RilsScannedEventType(
            string qualifiedName,
            string crateName,
            string shortName,
            bool isEnum,
            bool hasDefault,
            RilsSerializedStructSchema? structSchema,
            RilsSerializedEnumSchema? enumSchema)
        {
            QualifiedName = qualifiedName;
            CrateName = crateName;
            ShortName = shortName;
            IsEnum = isEnum;
            HasDefault = hasDefault;
            StructSchema = structSchema;
            EnumSchema = enumSchema;
        }
    }

    internal sealed class RilsEventScanResult
    {
        internal IReadOnlyList<RilsScannedEventType> Events { get; }
        internal IReadOnlyDictionary<string, RilsSerializedStructSchema> HelperStructs { get; }
        internal IReadOnlyDictionary<string, RilsSerializedEnumSchema> HelperEnums { get; }

        internal RilsEventScanResult(
            IReadOnlyList<RilsScannedEventType> events,
            IReadOnlyDictionary<string, RilsSerializedStructSchema> helperStructs,
            IReadOnlyDictionary<string, RilsSerializedEnumSchema> helperEnums)
        {
            Events = events;
            HelperStructs = helperStructs;
            HelperEnums = helperEnums;
        }
    }

    /// Fast, zero-VM source scanner used during Unity asset import to discover `RilsBehaviour`
    /// implementations, optional `RilsPhysicsBehaviour` implementations, and serde-style
    /// `#[unity(...)]` container & field attributes across the crate and its dependency crates,
    /// including nested `#[unity(serializable)]` structs, unit & complex enums, `Vec<T>`,
    /// `HashSet<T>`, and `HashMap<K, V>`.
    internal static class RilsBehaviourSourceScanner
    {
        private sealed class RawStructDef
        {
            internal string QualifiedName = string.Empty;
            internal string ShortName = string.Empty;
            internal string ModulePrefix = string.Empty;
            internal bool IsSerializable;
            internal bool IsEvent;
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

        private sealed class RawEnumVariantDef
        {
            internal string Name = string.Empty;
            internal RilsEnumVariantKind Kind;
            internal List<RawFieldDef> PayloadFields = new List<RawFieldDef>();
        }

        private sealed class RawEnumDef
        {
            internal string QualifiedName = string.Empty;
            internal string ShortName = string.Empty;
            internal string ModulePrefix = string.Empty;
            internal bool IsSerializable;
            internal bool IsEvent;
            internal bool HasDefault;
            internal List<RawEnumVariantDef> Variants = new List<RawEnumVariantDef>();
            internal Dictionary<string, string> Imports = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private sealed class ParsedStructFact
        {
            internal readonly string ShortName;
            internal readonly bool IsSerializable;
            internal readonly bool IsEvent;
            internal readonly bool SkipAll;
            internal readonly bool HasLocalDefault;
            internal readonly List<RawFieldDef> Fields;

            internal ParsedStructFact(
                string shortName,
                bool isSerializable,
                bool isEvent,
                bool skipAll,
                bool hasLocalDefault,
                List<RawFieldDef> fields)
            {
                ShortName = shortName;
                IsSerializable = isSerializable;
                IsEvent = isEvent;
                SkipAll = skipAll;
                HasLocalDefault = hasLocalDefault;
                Fields = fields;
            }
        }

        private sealed class ParsedEnumFact
        {
            internal readonly string ShortName;
            internal readonly bool IsSerializable;
            internal readonly bool IsEvent;
            internal readonly bool HasLocalDefault;
            internal readonly List<RawEnumVariantDef> Variants;

            internal ParsedEnumFact(
                string shortName,
                bool isSerializable,
                bool isEvent,
                bool hasLocalDefault,
                List<RawEnumVariantDef> variants)
            {
                ShortName = shortName;
                IsSerializable = isSerializable;
                IsEvent = isEvent;
                HasLocalDefault = hasLocalDefault;
                Variants = variants;
            }
        }

        private sealed class CachedFileFacts
        {
            internal readonly long FileLength;
            internal readonly long LastWriteTimeUtcTicks;
            internal readonly string[] ChildModNames;
            internal readonly string[] BehaviourTargets;
            internal readonly string[] PhysicsTargets;
            internal readonly string[] DefaultTargets;
            internal readonly Dictionary<string, string> Imports;
            internal readonly List<ParsedStructFact> Structs;
            internal readonly List<ParsedEnumFact> Enums;

            internal CachedFileFacts(
                long fileLength,
                long lastWriteTimeUtcTicks,
                string[] childModNames,
                string[] behaviourTargets,
                string[] physicsTargets,
                string[] defaultTargets,
                Dictionary<string, string> imports,
                List<ParsedStructFact> structs,
                List<ParsedEnumFact> enums)
            {
                FileLength = fileLength;
                LastWriteTimeUtcTicks = lastWriteTimeUtcTicks;
                ChildModNames = childModNames;
                BehaviourTargets = behaviourTargets;
                PhysicsTargets = physicsTargets;
                DefaultTargets = defaultTargets;
                Imports = imports;
                Structs = structs;
                Enums = enums;
            }
        }

        private static readonly ConcurrentDictionary<string, CachedFileFacts> FileScanCache =
            new ConcurrentDictionary<string, CachedFileFacts>(StringComparer.OrdinalIgnoreCase);
        private static long _fileScanCacheHits;
        private static long _fileScanCacheMisses;

        internal static long FileScanCacheHits => Interlocked.Read(ref _fileScanCacheHits);
        internal static long FileScanCacheMisses => Interlocked.Read(ref _fileScanCacheMisses);

        internal static void ClearScanCache()
        {
            FileScanCache.Clear();
            Interlocked.Exchange(ref _fileScanCacheHits, 0);
            Interlocked.Exchange(ref _fileScanCacheMisses, 0);
            RilsProjectManifest.ClearManifestCache();
        }

        private sealed class ScanWorld
        {
            internal readonly Dictionary<string, RilsLifecycleFlags> Entries =
                new Dictionary<string, RilsLifecycleFlags>(StringComparer.Ordinal);
            internal readonly HashSet<string> PhysicsTargets =
                new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> DefaultTargets =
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

            // Scan this crate's own modules first. Pure library crates with zero `RilsBehaviour`
            // implementations return immediately without traversing any upstream dependency crates,
            // and local crate types naturally take short-name precedence over dependencies.
            ScanFileRecursive(
                Path.GetFullPath(entryFullPath),
                modulePrefix: string.Empty,
                cratePrefix: string.Empty,
                isCrateRoot: true,
                collectEntries: true,
                world);

            if (world.Entries.Count == 0)
            {
                return Array.Empty<RilsBehaviourScannedEntry>();
            }

            if (!string.IsNullOrEmpty(manifestFullPath) && File.Exists(manifestFullPath))
            {
                ScanDependencyCratesRecursive(manifestFullPath!, world);
            }

            return FinalizeEntries(world);
        }

        internal static IReadOnlyList<RilsBehaviourScannedEntry> DiscoverStandaloneScriptMetadata(string sourceFullPath)
        {
            var world = new ScanWorld();
            CachedFileFacts? facts = GetOrScanFileFacts(sourceFullPath);
            if (facts != null)
            {
                ApplyFileFactsToWorld(facts, string.Empty, string.Empty, collectEntries: true, world);
            }
            return FinalizeEntries(world);
        }

        private static void ScanDependencyCratesRecursive(string manifestFullPath, ScanWorld world)
        {
            manifestFullPath = Path.GetFullPath(manifestFullPath);
            if (!world.VisitedManifests.Add(manifestFullPath))
            {
                return;
            }

            RilsProjectManifest? manifest;
            try
            {
                manifest = RilsProjectManifest.TryLoadReadOnlyCached(manifestFullPath, out _);
            }
            catch
            {
                return;
            }
            if (manifest == null)
            {
                return;
            }

            string crateDir = Path.GetDirectoryName(manifestFullPath) ?? string.Empty;
            foreach (RilsDependencySpec dep in manifest.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep.Path)) continue;
                string depManifestPath = Path.GetFullPath(
                    Path.Combine(crateDir, dep.Path, RilsProjectManifest.FileName));
                if (world.VisitedManifests.Contains(depManifestPath)) continue;

                try
                {
                    RilsProjectManifest? depManifest = RilsProjectManifest.TryLoadReadOnlyCached(
                        depManifestPath,
                        out string? depEntry);
                    if (depManifest == null
                        || string.Equals(depManifest.Name, "rils_for_unity", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (!string.IsNullOrEmpty(depEntry))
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

        /// Scans all `#[unity(event)]` structs and enums (plus their transitively referenced
        /// helper structs and enums) across the specified crate manifests and their dependencies.
        internal static RilsEventScanResult ScanEventTypes(IEnumerable<string> manifestFullPaths)
        {
            var world = new ScanWorld();
            foreach (string rawPath in manifestFullPaths)
            {
                if (string.IsNullOrEmpty(rawPath)) continue;
                string fullManifest = Path.GetFullPath(rawPath);
                if (!world.VisitedManifests.Add(fullManifest)) continue;

                try
                {
                    RilsProjectManifest? manifest = RilsProjectManifest.TryLoadReadOnlyCached(
                        fullManifest,
                        out string? entryFull);
                    if (manifest == null
                        || string.Equals(manifest.Name, "rils_for_unity", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (!string.IsNullOrEmpty(entryFull))
                    {
                        ScanFileRecursive(
                            Path.GetFullPath(entryFull!),
                            modulePrefix: string.Empty,
                            cratePrefix: manifest.Name,
                            isCrateRoot: true,
                            collectEntries: false,
                            world);
                    }
                    ScanDependencyCratesRecursive(fullManifest, world);
                }
                catch
                {
                    // Skip malformed manifests during scanning.
                }
            }

            foreach (RawStructDef def in world.StructsByQualified.Values)
            {
                if (!def.HasDefault
                    && (world.DefaultTargets.Contains(def.QualifiedName)
                        || world.DefaultTargets.Contains(def.ShortName)))
                {
                    def.HasDefault = true;
                }
            }
            foreach (RawEnumDef def in world.EnumsByQualified.Values)
            {
                if (!def.HasDefault
                    && (world.DefaultTargets.Contains(def.QualifiedName)
                        || world.DefaultTargets.Contains(def.ShortName)))
                {
                    def.HasDefault = true;
                }
            }

            var events = new List<RilsScannedEventType>();
            var visitedStructs = new HashSet<string>(StringComparer.Ordinal);
            var visitedEnums = new HashSet<string>(StringComparer.Ordinal);
            var helperStructsList = new List<RilsSerializedStructSchema>();
            var helperEnumsList = new List<RilsSerializedEnumSchema>();
            var missingDefaults = new List<string>();
            var seenMissingDefaults = new HashSet<string>(StringComparer.Ordinal);

            foreach (RawStructDef def in world.StructsByQualified.Values)
            {
                if (!def.IsEvent) continue;
                visitedStructs.Add(def.QualifiedName);
                List<RilsSerializedFieldSchema> fields = BuildFieldsAndCollectGraph(
                    def.Fields,
                    skipAll: false,
                    def.ModulePrefix,
                    def.Imports,
                    forceIncludeAll: true,
                    world,
                    visitedStructs,
                    visitedEnums,
                    helperStructsList,
                    helperEnumsList,
                    missingDefaults,
                    seenMissingDefaults,
                    allowAnyUserType: true);
                var structSchema = new RilsSerializedStructSchema
                {
                    TypeName = def.QualifiedName,
                    ShortName = def.ShortName,
                    HasDefault = def.HasDefault,
                    SkipAll = false,
                    Fields = fields.ToArray(),
                };
                events.Add(new RilsScannedEventType(
                    def.QualifiedName,
                    ExtractCratePrefix(def.QualifiedName),
                    def.ShortName,
                    isEnum: false,
                    def.HasDefault,
                    structSchema,
                    null));
            }

            foreach (RawEnumDef def in world.EnumsByQualified.Values)
            {
                if (!def.IsEvent) continue;
                visitedEnums.Add(def.QualifiedName);
                var variantSchemas = new RilsSerializedEnumVariantSchema[def.Variants.Count];
                var variantNames = new string[def.Variants.Count];
                var variantIsUnit = new bool[def.Variants.Count];
                for (int v = 0; v < def.Variants.Count; v++)
                {
                    RawEnumVariantDef rawVar = def.Variants[v];
                    variantNames[v] = rawVar.Name;
                    variantIsUnit[v] = rawVar.Kind == RilsEnumVariantKind.Unit;
                    List<RilsSerializedFieldSchema> payloadSchemas = rawVar.PayloadFields.Count > 0
                        ? BuildFieldsAndCollectGraph(
                            rawVar.PayloadFields,
                            skipAll: false,
                            def.ModulePrefix,
                            def.Imports,
                            forceIncludeAll: true,
                            world,
                            visitedStructs,
                            visitedEnums,
                            helperStructsList,
                            helperEnumsList,
                            missingDefaults,
                            seenMissingDefaults,
                            allowAnyUserType: true)
                        : new List<RilsSerializedFieldSchema>();
                    variantSchemas[v] = new RilsSerializedEnumVariantSchema
                    {
                        Name = rawVar.Name,
                        Kind = rawVar.Kind,
                        PayloadFields = payloadSchemas.ToArray(),
                    };
                }
                var enumSchema = new RilsSerializedEnumSchema
                {
                    TypeName = def.QualifiedName,
                    ShortName = def.ShortName,
                    IsSerializable = true,
                    VariantNames = variantNames,
                    VariantIsUnit = variantIsUnit,
                    Variants = variantSchemas,
                };
                events.Add(new RilsScannedEventType(
                    def.QualifiedName,
                    ExtractCratePrefix(def.QualifiedName),
                    def.ShortName,
                    isEnum: true,
                    def.HasDefault,
                    null,
                    enumSchema));
            }

            events.Sort((a, b) => string.CompareOrdinal(a.QualifiedName, b.QualifiedName));

            var helperStructs = new Dictionary<string, RilsSerializedStructSchema>(StringComparer.Ordinal);
            foreach (RilsSerializedStructSchema s in helperStructsList)
            {
                if (!helperStructs.ContainsKey(s.TypeName)) helperStructs[s.TypeName] = s;
            }
            var helperEnums = new Dictionary<string, RilsSerializedEnumSchema>(StringComparer.Ordinal);
            foreach (RilsSerializedEnumSchema e in helperEnumsList)
            {
                if (!helperEnums.ContainsKey(e.TypeName)) helperEnums[e.TypeName] = e;
            }

            return new RilsEventScanResult(events, helperStructs, helperEnums);
        }

        private static string ExtractCratePrefix(string qualifiedName)
        {
            int sep = qualifiedName.IndexOf("::", StringComparison.Ordinal);
            return sep > 0 ? qualifiedName.Substring(0, sep) : "global";
        }

        private static IReadOnlyList<RilsBehaviourScannedEntry> FinalizeEntries(ScanWorld world)
        {
            // Propagate cross-module `impl Default for T` discovered anywhere in the scanned world.
            foreach (RawStructDef def in world.StructsByQualified.Values)
            {
                if (!def.HasDefault
                    && (world.DefaultTargets.Contains(def.QualifiedName)
                        || world.DefaultTargets.Contains(def.ShortName)))
                {
                    def.HasDefault = true;
                }
            }
            foreach (RawEnumDef def in world.EnumsByQualified.Values)
            {
                if (!def.HasDefault
                    && (world.DefaultTargets.Contains(def.QualifiedName)
                        || world.DefaultTargets.Contains(def.ShortName)))
                {
                    def.HasDefault = true;
                }
            }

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
                var missingDefaults = new List<string>();
                var seenMissingDefaults = new HashSet<string>(StringComparer.Ordinal);

                IReadOnlyList<RilsSerializedFieldSchema> rootFields = Array.Empty<RilsSerializedFieldSchema>();
                if (world.StructsByQualified.TryGetValue(entryId, out RawStructDef? rootDef))
                {
                    if (rootDef.IsSerializable && !rootDef.HasDefault && seenMissingDefaults.Add(rootDef.QualifiedName))
                    {
                        missingDefaults.Add(rootDef.QualifiedName);
                    }
                    visitedStructs.Add(rootDef.QualifiedName);
                    rootFields = BuildFieldsAndCollectGraph(
                        rootDef.Fields,
                        rootDef.SkipAll,
                        rootDef.ModulePrefix,
                        rootDef.Imports,
                        forceIncludeAll: false,
                        world,
                        visitedStructs,
                        visitedEnums,
                        nestedStructs,
                        nestedEnums,
                        missingDefaults,
                        seenMissingDefaults);
                }

                list.Add(new RilsBehaviourScannedEntry(
                    entryId,
                    flags,
                    rootFields,
                    nestedStructs,
                    nestedEnums,
                    missingDefaults));
            }
            list.Sort((a, b) => string.CompareOrdinal(a.EntryId, b.EntryId));
            return list;
        }

        private static List<RilsSerializedFieldSchema> BuildFieldsAndCollectGraph(
            List<RawFieldDef> rawFields,
            bool skipAll,
            string modulePrefix,
            Dictionary<string, string> imports,
            bool forceIncludeAll,
            ScanWorld world,
            HashSet<string> visitedStructs,
            HashSet<string> visitedEnums,
            List<RilsSerializedStructSchema> nestedStructs,
            List<RilsSerializedEnumSchema> nestedEnums,
            List<string> missingDefaults,
            HashSet<string> seenMissingDefaults,
            bool allowAnyUserType = false)
        {
            var result = new List<RilsSerializedFieldSchema>();
            for (int i = 0; i < rawFields.Count; i++)
            {
                RawFieldDef raw = rawFields[i];
                if (!allowAnyUserType && raw.Skip) continue;

                if (!forceIncludeAll)
                {
                    bool defaultExpose = !skipAll && raw.IsPublic;
                    bool serialized = defaultExpose || raw.ForceSerialize;
                    if (!serialized) continue;
                }

                string normalized = NormalizeTypeWhitespace(raw.RawType);
                RilsCollectionKind colKind = RilsCollectionKind.None;
                string keyRilsType = string.Empty;
                string keyInnerType = string.Empty;
                RilsSerializedFieldKind keyKind = RilsSerializedFieldKind.Unsupported;
                bool keyIsOption = false;
                string valRaw;

                if (TryUnwrapGeneric2(normalized, "HashMap", out string rawKey, out string rawVal))
                {
                    colKind = RilsCollectionKind.HashMap;
                    keyRilsType = rawKey;
                    ClassifyAndCollectLeaf(
                        rawKey,
                        modulePrefix,
                        imports,
                        world,
                        visitedStructs,
                        visitedEnums,
                        nestedStructs,
                        nestedEnums,
                        missingDefaults,
                        seenMissingDefaults,
                        out keyIsOption,
                        out keyInnerType,
                        out keyKind,
                        allowAnyUserType);
                    valRaw = rawVal;
                }
                else if (TryUnwrapGeneric(normalized, "HashSet", out string setItem))
                {
                    colKind = RilsCollectionKind.HashSet;
                    valRaw = setItem;
                }
                else if (TryUnwrapGeneric(normalized, "Vec", out string vecItem))
                {
                    colKind = RilsCollectionKind.Vec;
                    valRaw = vecItem;
                }
                else
                {
                    valRaw = normalized;
                }

                ClassifyAndCollectLeaf(
                    valRaw,
                    modulePrefix,
                    imports,
                    world,
                    visitedStructs,
                    visitedEnums,
                    nestedStructs,
                    nestedEnums,
                    missingDefaults,
                    seenMissingDefaults,
                    out bool isOption,
                    out string canonicalInner,
                    out RilsSerializedFieldKind kind,
                    allowAnyUserType);

                bool isRequiredRef = colKind == RilsCollectionKind.None
                    && !isOption
                    && kind == RilsSerializedFieldKind.UnityObject;

                result.Add(new RilsSerializedFieldSchema
                {
                    FieldIndex = raw.FieldIndex,
                    Name = raw.Name,
                    DisplayName = raw.DisplayName,
                    RilsType = normalized,
                    InnerTypeName = canonicalInner,
                    Kind = kind,
                    IsOption = isOption,
                    IsVec = colKind == RilsCollectionKind.Vec,
                    CollectionKind = colKind,
                    KeyRilsType = keyRilsType,
                    KeyInnerTypeName = keyInnerType,
                    KeyKind = keyKind,
                    KeyIsOption = keyIsOption,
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
            }
            return result;
        }

        private static void ClassifyAndCollectLeaf(
            string rawLeafOrOption,
            string modulePrefix,
            Dictionary<string, string> imports,
            ScanWorld world,
            HashSet<string> visitedStructs,
            HashSet<string> visitedEnums,
            List<RilsSerializedStructSchema> nestedStructs,
            List<RilsSerializedEnumSchema> nestedEnums,
            List<string> missingDefaults,
            HashSet<string> seenMissingDefaults,
            out bool isOption,
            out string canonicalInner,
            out RilsSerializedFieldKind kind,
            bool allowAnyUserType = false)
        {
            isOption = TryUnwrapGeneric(rawLeafOrOption, "Option", out string innerRaw);
            string leafRaw = isOption ? innerRaw : rawLeafOrOption;
            string resolvedLeaf = ResolveImportedType(leafRaw, modulePrefix, imports, world);

            RawStructDef? targetStruct = ResolveStruct(resolvedLeaf, modulePrefix, imports, world);
            RawEnumDef? targetEnum = targetStruct == null
                ? ResolveEnum(resolvedLeaf, modulePrefix, imports, world)
                : null;

            if (!allowAnyUserType && targetStruct != null && targetStruct.IsSerializable && !targetStruct.HasDefault)
            {
                if (seenMissingDefaults.Add(targetStruct.QualifiedName))
                {
                    missingDefaults.Add(targetStruct.QualifiedName);
                }
            }
            if (!allowAnyUserType && targetEnum != null && targetEnum.IsSerializable && !targetEnum.HasDefault)
            {
                if (seenMissingDefaults.Add(targetEnum.QualifiedName))
                {
                    missingDefaults.Add(targetEnum.QualifiedName);
                }
            }

            bool serializableStruct = targetStruct != null
                && (allowAnyUserType || (targetStruct.IsSerializable && targetStruct.HasDefault));
            bool serializableEnum = targetEnum != null
                && (allowAnyUserType || IsEnumSerializable(targetEnum));

            kind = RilsSerializedFieldSchema.ClassifyLeafType(
                resolvedLeaf,
                isSerializableStruct: _ => serializableStruct,
                isSerializableEnum: _ => serializableEnum);

            canonicalInner = kind switch
            {
                RilsSerializedFieldKind.UserStruct when targetStruct != null => targetStruct.QualifiedName,
                RilsSerializedFieldKind.UserEnum when targetEnum != null => targetEnum.QualifiedName,
                _ => resolvedLeaf,
            };

            if (kind == RilsSerializedFieldKind.UserStruct
                && targetStruct != null
                && visitedStructs.Add(targetStruct.QualifiedName))
            {
                List<RilsSerializedFieldSchema> childFields = BuildFieldsAndCollectGraph(
                    targetStruct.Fields,
                    allowAnyUserType ? false : targetStruct.SkipAll,
                    targetStruct.ModulePrefix,
                    targetStruct.Imports,
                    forceIncludeAll: allowAnyUserType,
                    world,
                    visitedStructs,
                    visitedEnums,
                    nestedStructs,
                    nestedEnums,
                    missingDefaults,
                    seenMissingDefaults,
                    allowAnyUserType);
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
                var variantSchemas = new RilsSerializedEnumVariantSchema[targetEnum.Variants.Count];
                var variantNames = new string[targetEnum.Variants.Count];
                var variantIsUnit = new bool[targetEnum.Variants.Count];

                for (int v = 0; v < targetEnum.Variants.Count; v++)
                {
                    RawEnumVariantDef rawVar = targetEnum.Variants[v];
                    variantNames[v] = rawVar.Name;
                    variantIsUnit[v] = rawVar.Kind == RilsEnumVariantKind.Unit;
                    List<RilsSerializedFieldSchema> payloadSchemas = rawVar.PayloadFields.Count > 0
                        ? BuildFieldsAndCollectGraph(
                            rawVar.PayloadFields,
                            skipAll: false,
                            targetEnum.ModulePrefix,
                            targetEnum.Imports,
                            forceIncludeAll: true,
                            world,
                            visitedStructs,
                            visitedEnums,
                            nestedStructs,
                            nestedEnums,
                            missingDefaults,
                            seenMissingDefaults,
                            allowAnyUserType)
                        : new List<RilsSerializedFieldSchema>();
                    variantSchemas[v] = new RilsSerializedEnumVariantSchema
                    {
                        Name = rawVar.Name,
                        Kind = rawVar.Kind,
                        PayloadFields = payloadSchemas.ToArray(),
                    };
                }

                nestedEnums.Add(new RilsSerializedEnumSchema
                {
                    TypeName = targetEnum.QualifiedName,
                    ShortName = targetEnum.ShortName,
                    IsSerializable = targetEnum.IsSerializable,
                    VariantNames = variantNames,
                    VariantIsUnit = variantIsUnit,
                    Variants = variantSchemas,
                });
            }
        }

        /// Unit-only enums are always Inspector-selectable; complex enums with payloads require `#[unity(serializable)]`.
        private static bool IsEnumSerializable(RawEnumDef def)
        {
            if (def.Variants.Count == 0) return false;
            if (def.IsSerializable) return def.HasDefault;
            for (int i = 0; i < def.Variants.Count; i++)
            {
                if (def.Variants[i].Kind != RilsEnumVariantKind.Unit) return false;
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

        private static CachedFileFacts? GetOrScanFileFacts(string sourcePath)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                return null;
            }
            string canonical = Path.GetFullPath(sourcePath);
            var info = new FileInfo(canonical);
            if (!info.Exists)
            {
                FileScanCache.TryRemove(canonical, out _);
                return null;
            }

            long length = info.Length;
            long mtimeTicks = info.LastWriteTimeUtc.Ticks;
            if (FileScanCache.TryGetValue(canonical, out CachedFileFacts? cached)
                && cached.FileLength == length
                && cached.LastWriteTimeUtcTicks == mtimeTicks)
            {
                Interlocked.Increment(ref _fileScanCacheHits);
                return cached;
            }

            Interlocked.Increment(ref _fileScanCacheMisses);
            string rawSource = File.ReadAllText(canonical, Encoding.UTF8);
            CachedFileFacts facts = ParseFileFacts(rawSource, length, mtimeTicks);
            FileScanCache[canonical] = facts;
            return facts;
        }

        private static CachedFileFacts ParseFileFacts(string rawSource, long fileLength, long lastWriteTimeUtcTicks)
        {
            string stripped = StripCommentsAndStrings(rawSource);

            MatchCollection modMatches = ModuleDeclaration.Matches(stripped);
            var childMods = modMatches.Count > 0 ? new string[modMatches.Count] : Array.Empty<string>();
            for (int i = 0; i < modMatches.Count; i++)
            {
                childMods[i] = modMatches[i].Groups[1].Value;
            }

            MatchCollection behMatches = BehaviourImplDeclaration.Matches(stripped);
            var behaviourTargets = behMatches.Count > 0 ? new string[behMatches.Count] : Array.Empty<string>();
            for (int i = 0; i < behMatches.Count; i++)
            {
                behaviourTargets[i] = behMatches[i].Groups[1].Value;
            }

            MatchCollection physMatches = PhysicsImplDeclaration.Matches(stripped);
            var physicsTargets = physMatches.Count > 0 ? new string[physMatches.Count] : Array.Empty<string>();
            for (int i = 0; i < physMatches.Count; i++)
            {
                physicsTargets[i] = physMatches[i].Groups[1].Value;
            }

            MatchCollection defMatches = DefaultImplDeclaration.Matches(stripped);
            var defaultTargets = defMatches.Count > 0 ? new string[defMatches.Count] : Array.Empty<string>();
            var explicitDefaults = defMatches.Count > 0
                ? new HashSet<string>(StringComparer.Ordinal)
                : null;
            for (int i = 0; i < defMatches.Count; i++)
            {
                string targetName = defMatches[i].Groups[1].Value;
                defaultTargets[i] = targetName;
                explicitDefaults!.Add(targetName);
            }

            Dictionary<string, string> imports = ParseTypeImports(stripped);
            var structs = new List<ParsedStructFact>();
            var enums = new List<ParsedEnumFact>();

            bool hasStructOrEnum = StructDeclaration.IsMatch(stripped) || EnumDeclaration.IsMatch(stripped);
            if (hasStructOrEnum)
            {
                string commentsOnly = StripCommentsPreservingStrings(rawSource);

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
                        out bool isEvent,
                        out bool skipAll,
                        out bool hasDerivedDefault);

                    string body = commentsOnly.Substring(openBrace + 1, closeBrace - openBrace - 1);
                    List<RawFieldDef> fields = ParseRawStructFields(body);

                    structs.Add(new ParsedStructFact(
                        structName,
                        isSerializable,
                        isEvent,
                        skipAll,
                        hasLocalDefault: hasDerivedDefault || (explicitDefaults != null && explicitDefaults.Contains(structName)),
                        fields));
                }

                foreach (Match match in EnumDeclaration.Matches(commentsOnly))
                {
                    string enumName = match.Groups[1].Value;
                    int openBrace = match.Index + match.Length - 1;
                    int closeBrace = FindMatchingBrace(commentsOnly, openBrace);
                    if (closeBrace < 0) continue;

                    List<ParsedAttribute> containerAttrs = ExtractLeadingAttributes(commentsOnly, match.Index);
                    ParseContainerAttributes(
                        containerAttrs,
                        out bool isSerializable,
                        out bool isEvent,
                        out _,
                        out bool hasDerivedDefault);

                    string body = commentsOnly.Substring(openBrace + 1, closeBrace - openBrace - 1);
                    List<RawEnumVariantDef>? variants = ParseRawEnumVariants(body);
                    if (variants == null || variants.Count == 0) continue;

                    enums.Add(new ParsedEnumFact(
                        enumName,
                        isSerializable,
                        isEvent,
                        hasLocalDefault: hasDerivedDefault || (explicitDefaults != null && explicitDefaults.Contains(enumName)),
                        variants));
                }
            }

            return new CachedFileFacts(
                fileLength,
                lastWriteTimeUtcTicks,
                childMods,
                behaviourTargets,
                physicsTargets,
                defaultTargets,
                imports,
                structs,
                enums);
        }

        private static void ApplyFileFactsToWorld(
            CachedFileFacts facts,
            string modulePrefix,
            string cratePrefix,
            bool collectEntries,
            ScanWorld world)
        {
            string Qualify(string shortName)
            {
                string modQualified = string.IsNullOrEmpty(modulePrefix)
                    ? shortName
                    : modulePrefix + "::" + shortName;
                return string.IsNullOrEmpty(cratePrefix)
                    ? modQualified
                    : cratePrefix + "::" + modQualified;
            }

            string fullModulePrefix = string.IsNullOrEmpty(cratePrefix)
                ? modulePrefix
                : (string.IsNullOrEmpty(modulePrefix) ? cratePrefix : cratePrefix + "::" + modulePrefix);

            if (collectEntries)
            {
                for (int i = 0; i < facts.BehaviourTargets.Length; i++)
                {
                    string qualified = Qualify(facts.BehaviourTargets[i]);
                    if (!world.Entries.ContainsKey(qualified))
                    {
                        world.Entries[qualified] = RilsLifecycleFlags.All;
                    }
                }

                for (int i = 0; i < facts.PhysicsTargets.Length; i++)
                {
                    world.PhysicsTargets.Add(Qualify(facts.PhysicsTargets[i]));
                }
            }

            for (int i = 0; i < facts.DefaultTargets.Length; i++)
            {
                string targetName = facts.DefaultTargets[i];
                world.DefaultTargets.Add(Qualify(targetName));
                world.DefaultTargets.Add(targetName);
            }

            for (int i = 0; i < facts.Structs.Count; i++)
            {
                ParsedStructFact s = facts.Structs[i];
                string qualified = Qualify(s.ShortName);
                var def = new RawStructDef
                {
                    QualifiedName = qualified,
                    ShortName = s.ShortName,
                    ModulePrefix = fullModulePrefix,
                    IsSerializable = s.IsSerializable,
                    IsEvent = s.IsEvent,
                    SkipAll = s.SkipAll,
                    HasDefault = s.HasLocalDefault,
                    Fields = s.Fields,
                    Imports = facts.Imports,
                };
                world.StructsByQualified[qualified] = def;
                if (!world.StructsByShort.ContainsKey(s.ShortName))
                {
                    world.StructsByShort[s.ShortName] = def;
                }
            }

            for (int i = 0; i < facts.Enums.Count; i++)
            {
                ParsedEnumFact e = facts.Enums[i];
                string qualified = Qualify(e.ShortName);
                var def = new RawEnumDef
                {
                    QualifiedName = qualified,
                    ShortName = e.ShortName,
                    ModulePrefix = fullModulePrefix,
                    IsSerializable = e.IsSerializable,
                    IsEvent = e.IsEvent,
                    HasDefault = e.HasLocalDefault,
                    Variants = e.Variants,
                    Imports = facts.Imports,
                };
                world.EnumsByQualified[qualified] = def;
                if (!world.EnumsByShort.ContainsKey(e.ShortName))
                {
                    world.EnumsByShort[e.ShortName] = def;
                }
            }
        }

        private static void ScanFileRecursive(
            string sourcePath,
            string modulePrefix,
            string cratePrefix,
            bool isCrateRoot,
            bool collectEntries,
            ScanWorld world,
            CachedFileFacts? preloadedFacts = null)
        {
            sourcePath = Path.GetFullPath(sourcePath);
            if (!world.VisitedFiles.Add(sourcePath))
            {
                return;
            }

            CachedFileFacts? facts = preloadedFacts ?? GetOrScanFileFacts(sourcePath);
            if (facts == null)
            {
                return;
            }

            ApplyFileFactsToWorld(facts, modulePrefix, cratePrefix, collectEntries, world);

            if (facts.ChildModNames.Length == 0)
            {
                return;
            }

            string directory = Path.GetDirectoryName(sourcePath) ?? string.Empty;
            string fileName = Path.GetFileName(sourcePath);
            bool usesSameDirectory = isCrateRoot
                || string.Equals(fileName, "mod.rils", StringComparison.OrdinalIgnoreCase);
            string childDirectory = usesSameDirectory
                ? directory
                : Path.Combine(directory, Path.GetFileNameWithoutExtension(sourcePath));

            for (int i = 0; i < facts.ChildModNames.Length; i++)
            {
                string modName = facts.ChildModNames[i];
                string siblingFile = Path.Combine(childDirectory, modName + ".rils");
                string childPath = siblingFile;
                CachedFileFacts? childFacts = GetOrScanFileFacts(siblingFile);
                if (childFacts == null)
                {
                    string nestedModFile = Path.Combine(childDirectory, modName, "mod.rils");
                    childFacts = GetOrScanFileFacts(nestedModFile);
                    if (childFacts == null)
                    {
                        continue;
                    }
                    childPath = nestedModFile;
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
                    world,
                    preloadedFacts: childFacts);
            }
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
            out bool isEvent,
            out bool skipAll,
            out bool hasDerivedDefault)
        {
            isSerializable = false;
            isEvent = false;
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
                    else if (trimmed == "event") isEvent = true;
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

        private static List<RawEnumVariantDef>? ParseRawEnumVariants(string body)
        {
            List<string> chunks = SplitTopLevel(body, ',');
            var variants = new List<RawEnumVariantDef>();

            for (int i = 0; i < chunks.Count; i++)
            {
                string chunk = chunks[i].Trim();
                if (string.IsNullOrEmpty(chunk)) continue;
                ExtractAttributesFromSegment(chunk, out string decl);
                if (string.IsNullOrEmpty(decl)) continue;

                int openParen = decl.IndexOf('(');
                int openBrace = decl.IndexOf('{');
                int eq = FindTopLevelChar(decl, '=');

                if (openParen > 0 && (openBrace < 0 || openParen < openBrace) && (eq < 0 || openParen < eq))
                {
                    string variantName = decl.Substring(0, openParen).Trim();
                    int closeParen = FindMatchingCloseParen(decl, openParen);
                    if (!IsValidIdentifier(variantName) || closeParen < 0) continue;

                    string inner = decl.Substring(openParen + 1, closeParen - openParen - 1).Trim();
                    List<string> typeChunks = SplitTopLevel(inner, ',');
                    var payloadFields = new List<RawFieldDef>();
                    int idx = 0;
                    for (int t = 0; t < typeChunks.Count; t++)
                    {
                        string tChunk = typeChunks[t].Trim();
                        if (string.IsNullOrEmpty(tChunk)) continue;
                        List<ParsedAttribute> fAttrs = ExtractAttributesFromSegment(tChunk, out string typeText);
                        if (string.IsNullOrEmpty(typeText)) continue;
                        var rf = new RawFieldDef
                        {
                            FieldIndex = idx,
                            Name = idx.ToString(CultureInfo.InvariantCulture),
                            DisplayName = typeChunks.Count == 1 ? "Value" : $"Item {idx}",
                            RawType = typeText,
                            IsPublic = true,
                        };
                        ApplyFieldAttributes(fAttrs, rf);
                        payloadFields.Add(rf);
                        idx++;
                    }
                    variants.Add(new RawEnumVariantDef
                    {
                        Name = variantName,
                        Kind = RilsEnumVariantKind.Tuple,
                        PayloadFields = payloadFields,
                    });
                    continue;
                }

                if (openBrace > 0 && (eq < 0 || openBrace < eq))
                {
                    string variantName = decl.Substring(0, openBrace).Trim();
                    int closeBrace = FindMatchingBrace(decl, openBrace);
                    if (!IsValidIdentifier(variantName) || closeBrace < 0) continue;

                    string inner = decl.Substring(openBrace + 1, closeBrace - openBrace - 1);
                    List<RawFieldDef> recordFields = ParseRawStructFields(inner);
                    for (int f = 0; f < recordFields.Count; f++)
                    {
                        recordFields[f].IsPublic = true;
                    }
                    variants.Add(new RawEnumVariantDef
                    {
                        Name = variantName,
                        Kind = RilsEnumVariantKind.Record,
                        PayloadFields = recordFields,
                    });
                    continue;
                }

                int nameEnd = eq >= 0 ? eq : decl.Length;
                string unitName = decl.Substring(0, nameEnd).Trim();
                if (!IsValidIdentifier(unitName)) continue;
                variants.Add(new RawEnumVariantDef
                {
                    Name = unitName,
                    Kind = RilsEnumVariantKind.Unit,
                });
            }

            return variants.Count > 0 ? variants : null;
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
            string[] prefixes =
            {
                wrapper + "<",
                "std::collections::" + wrapper + "<",
                "std::" + wrapper.ToLowerInvariant() + "::" + wrapper + "<",
                "core::" + wrapper.ToLowerInvariant() + "::" + wrapper + "<",
            };
            if (typeName.EndsWith(">", StringComparison.Ordinal))
            {
                for (int i = 0; i < prefixes.Length; i++)
                {
                    if (typeName.StartsWith(prefixes[i], StringComparison.Ordinal))
                    {
                        inner = typeName.Substring(prefixes[i].Length, typeName.Length - prefixes[i].Length - 1).Trim();
                        return true;
                    }
                }
            }
            inner = typeName;
            return false;
        }

        private static bool TryUnwrapGeneric2(string typeName, string wrapper, out string arg0, out string arg1)
        {
            if (TryUnwrapGeneric(typeName, wrapper, out string inside))
            {
                List<string> parts = SplitTopLevel(inside, ',');
                if (parts.Count == 2)
                {
                    arg0 = parts[0].Trim();
                    arg1 = parts[1].Trim();
                    return !string.IsNullOrEmpty(arg0) && !string.IsNullOrEmpty(arg1);
                }
            }
            arg0 = string.Empty;
            arg1 = string.Empty;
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
