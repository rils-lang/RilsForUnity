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

        internal RilsBehaviourScannedEntry(
            string entryId,
            RilsLifecycleFlags lifecycleFlags,
            IReadOnlyList<RilsSerializedFieldSchema> serializedFields)
        {
            EntryId = entryId;
            LifecycleFlags = lifecycleFlags;
            SerializedFields = serializedFields;
        }
    }

    /// Fast, zero-VM source scanner used during Unity asset import to discover `RilsBehaviour`
    /// implementations, optional `RilsPhysicsBehaviour` implementations, and Unity-style
    /// inspector-exposed struct fields (`pub` by default, `#[serialize_field]` for private,
    /// `#[hide_in_inspector]`, `#[header("...")]`, `#[range(min, max)]`, `#[tooltip("...")]`).
    internal static class RilsBehaviourSourceScanner
    {
        private static readonly Regex ModuleDeclaration = new Regex(
            @"(?m)^\s*(?:pub(?:\s*\([^)]*\))?\s+)?mod\s+([A-Za-z_][A-Za-z0-9_]*)\s*;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex BehaviourImplDeclaration = new Regex(
            @"\bimpl(?:\s*<[^>]*>)?\s+(?:[A-Za-z_][A-Za-z0-9_]*::)*RilsBehaviour\s+for\s+([A-Za-z_][A-Za-z0-9_]*)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex PhysicsImplDeclaration = new Regex(
            @"\bimpl(?:\s*<[^>]*>)?\s+(?:[A-Za-z_][A-Za-z0-9_]*::)*RilsPhysicsBehaviour\s+for\s+([A-Za-z_][A-Za-z0-9_]*)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex StructDeclaration = new Regex(
            @"\b(?:pub(?:\s*\([^)]*\))?\s+)?struct\s+([A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^>]*>\s*)?\{",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex SimpleUseImport = new Regex(
            @"(?m)^\s*(?:pub\s+)?use\s+([A-Za-z_][A-Za-z0-9_:]*(?:::[A-Za-z_][A-Za-z0-9_]*)+)\s*(?:as\s+([A-Za-z_][A-Za-z0-9_]*))?\s*;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex GroupUseImport = new Regex(
            @"(?m)^\s*(?:pub\s+)?use\s+([A-Za-z_][A-Za-z0-9_:]*)::\{([^}]+)\}\s*;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex AttributeRegex = new Regex(
            @"#\[\s*([A-Za-z_][A-Za-z0-9_:]*)\s*(?:\(([^)]*)\))?\s*\]",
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

        internal static IReadOnlyList<RilsBehaviourScannedEntry> DiscoverCrateBehaviourMetadata(string entryFullPath)
        {
            var entries = new Dictionary<string, RilsBehaviourScannedEntry>(StringComparer.Ordinal);
            var physicsTargets = new HashSet<string>(StringComparer.Ordinal);
            var structsByQualifiedName = new Dictionary<string, List<RilsSerializedFieldSchema>>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ScanFileRecursive(
                Path.GetFullPath(entryFullPath),
                modulePrefix: string.Empty,
                isCrateRoot: true,
                visited,
                entries,
                physicsTargets,
                structsByQualifiedName);

            return FinalizeEntries(entries, physicsTargets, structsByQualifiedName);
        }

        internal static IReadOnlyList<RilsBehaviourScannedEntry> DiscoverStandaloneScriptMetadata(string sourceFullPath)
        {
            var entries = new Dictionary<string, RilsBehaviourScannedEntry>(StringComparer.Ordinal);
            var physicsTargets = new HashSet<string>(StringComparer.Ordinal);
            var structsByQualifiedName = new Dictionary<string, List<RilsSerializedFieldSchema>>(StringComparer.Ordinal);

            if (File.Exists(sourceFullPath))
            {
                string rawSource = File.ReadAllText(sourceFullPath, Encoding.UTF8);
                ScanSingleSource(rawSource, modulePrefix: string.Empty, entries, physicsTargets, structsByQualifiedName);
            }

            return FinalizeEntries(entries, physicsTargets, structsByQualifiedName);
        }

        private static IReadOnlyList<RilsBehaviourScannedEntry> FinalizeEntries(
            Dictionary<string, RilsBehaviourScannedEntry> entries,
            HashSet<string> physicsTargets,
            Dictionary<string, List<RilsSerializedFieldSchema>> structsByQualifiedName)
        {
            var list = new List<RilsBehaviourScannedEntry>(entries.Count);
            foreach (string entryId in entries.Keys)
            {
                RilsLifecycleFlags flags = RilsLifecycleFlags.All;
                if (physicsTargets.Contains(entryId))
                {
                    flags |= RilsLifecycleFlags.PhysicsEvents;
                }
                IReadOnlyList<RilsSerializedFieldSchema> fields =
                    structsByQualifiedName.TryGetValue(entryId, out List<RilsSerializedFieldSchema>? found)
                        ? found
                        : Array.Empty<RilsSerializedFieldSchema>();
                list.Add(new RilsBehaviourScannedEntry(entryId, flags, fields));
            }
            list.Sort((a, b) => string.CompareOrdinal(a.EntryId, b.EntryId));
            return list;
        }

        private static void ScanFileRecursive(
            string sourcePath,
            string modulePrefix,
            bool isCrateRoot,
            HashSet<string> visited,
            Dictionary<string, RilsBehaviourScannedEntry> entries,
            HashSet<string> physicsTargets,
            Dictionary<string, List<RilsSerializedFieldSchema>> structsByQualifiedName)
        {
            sourcePath = Path.GetFullPath(sourcePath);
            if (!visited.Add(sourcePath) || !File.Exists(sourcePath))
            {
                return;
            }

            string rawSource = File.ReadAllText(sourcePath, Encoding.UTF8);
            string stripped = ScanSingleSource(
                rawSource,
                modulePrefix,
                entries,
                physicsTargets,
                structsByQualifiedName);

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
                    isCrateRoot: false,
                    visited,
                    entries,
                    physicsTargets,
                    structsByQualifiedName);
            }
        }

        private static string ScanSingleSource(
            string rawSource,
            string modulePrefix,
            Dictionary<string, RilsBehaviourScannedEntry> entries,
            HashSet<string> physicsTargets,
            Dictionary<string, List<RilsSerializedFieldSchema>> structsByQualifiedName)
        {
            string stripped = StripCommentsAndStrings(rawSource);
            string commentsOnlyStripped = StripCommentsPreservingStrings(rawSource);

            foreach (Match match in BehaviourImplDeclaration.Matches(stripped))
            {
                string typeName = match.Groups[1].Value;
                string qualified = string.IsNullOrEmpty(modulePrefix)
                    ? typeName
                    : modulePrefix + "::" + typeName;
                if (!entries.ContainsKey(qualified))
                {
                    entries[qualified] = new RilsBehaviourScannedEntry(
                        qualified,
                        RilsLifecycleFlags.All,
                        Array.Empty<RilsSerializedFieldSchema>());
                }
            }

            foreach (Match match in PhysicsImplDeclaration.Matches(stripped))
            {
                string typeName = match.Groups[1].Value;
                string qualified = string.IsNullOrEmpty(modulePrefix)
                    ? typeName
                    : modulePrefix + "::" + typeName;
                physicsTargets.Add(qualified);
            }

            Dictionary<string, string> imports = ParseTypeImports(stripped);
            foreach (Match match in StructDeclaration.Matches(commentsOnlyStripped))
            {
                string structName = match.Groups[1].Value;
                int openBrace = match.Index + match.Length - 1;
                int closeBrace = FindMatchingBrace(commentsOnlyStripped, openBrace);
                if (closeBrace < 0) continue;

                string body = commentsOnlyStripped.Substring(openBrace + 1, closeBrace - openBrace - 1);
                List<RilsSerializedFieldSchema> exposedFields = ParseStructFields(body, imports);
                string qualified = string.IsNullOrEmpty(modulePrefix)
                    ? structName
                    : modulePrefix + "::" + structName;
                structsByQualifiedName[qualified] = exposedFields;
            }

            return stripped;
        }

        private static Dictionary<string, string> ParseTypeImports(string strippedSource)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match match in SimpleUseImport.Matches(strippedSource))
            {
                string fullPath = match.Groups[1].Value;
                string alias = match.Groups[2].Success
                    ? match.Groups[2].Value
                    : fullPath.Substring(fullPath.LastIndexOf("::", StringComparison.Ordinal) + 2);
                map[alias] = fullPath;
            }
            foreach (Match match in GroupUseImport.Matches(strippedSource))
            {
                string prefix = match.Groups[1].Value;
                string group = match.Groups[2].Value;
                foreach (string rawItem in group.Split(','))
                {
                    string item = rawItem.Trim();
                    if (string.IsNullOrEmpty(item) || item == "self" || item == "*") continue;
                    string[] asSplit = item.Split(new[] { " as " }, StringSplitOptions.RemoveEmptyEntries);
                    string target = asSplit[0].Trim();
                    string alias = asSplit.Length > 1 ? asSplit[1].Trim() : target;
                    map[alias] = prefix + "::" + target;
                }
            }
            return map;
        }

        private static List<RilsSerializedFieldSchema> ParseStructFields(
            string body,
            Dictionary<string, string> imports)
        {
            var result = new List<RilsSerializedFieldSchema>();
            List<string> rawEntries = SplitTopLevelCommaEntries(body);
            int fieldIndex = 0;

            foreach (string rawEntry in rawEntries)
            {
                string entry = rawEntry.Trim();
                if (string.IsNullOrEmpty(entry)) continue;

                // Extract all leading `#[...]` attributes on this field.
                bool hasSerializeField = false;
                bool hasHideInInspector = false;
                bool hasRange = false;
                float rangeMin = 0f;
                float rangeMax = 1f;
                string header = string.Empty;
                string tooltip = string.Empty;

                int cursor = 0;
                while (cursor < entry.Length)
                {
                    while (cursor < entry.Length && char.IsWhiteSpace(entry[cursor])) cursor++;
                    if (cursor + 1 >= entry.Length || entry[cursor] != '#' || entry[cursor + 1] != '[')
                    {
                        break;
                    }
                    int attrEnd = FindMatchingBracket(entry, cursor + 1);
                    if (attrEnd < 0) break;

                    string attrSlice = entry.Substring(cursor, attrEnd - cursor + 1);
                    Match attrMatch = AttributeRegex.Match(attrSlice);
                    if (attrMatch.Success)
                    {
                        string attrPath = attrMatch.Groups[1].Value;
                        string attrArgs = attrMatch.Groups[2].Success ? attrMatch.Groups[2].Value : string.Empty;
                        string shortAttr = attrPath.Contains("::")
                            ? attrPath.Substring(attrPath.LastIndexOf("::", StringComparison.Ordinal) + 2)
                            : attrPath;

                        switch (shortAttr)
                        {
                            case "serialize_field":
                            case "serialized_field":
                                hasSerializeField = true;
                                break;
                            case "hide_in_inspector":
                                hasHideInInspector = true;
                                break;
                            case "header":
                                header = UnquoteFirstString(attrArgs);
                                break;
                            case "tooltip":
                                tooltip = UnquoteFirstString(attrArgs);
                                break;
                            case "range":
                                if (TryParseTwoFloats(attrArgs, out float minV, out float maxV))
                                {
                                    hasRange = true;
                                    rangeMin = minV;
                                    rangeMax = maxV;
                                }
                                break;
                        }
                    }

                    cursor = attrEnd + 1;
                }

                string decl = entry.Substring(cursor).Trim();
                if (string.IsNullOrEmpty(decl)) continue;

                bool isPublic = false;
                if (decl.StartsWith("pub", StringComparison.Ordinal) &&
                    decl.Length > 3 &&
                    (char.IsWhiteSpace(decl[3]) || decl[3] == '('))
                {
                    int afterPub = 3;
                    while (afterPub < decl.Length && char.IsWhiteSpace(decl[afterPub])) afterPub++;
                    if (afterPub < decl.Length && decl[afterPub] == '(')
                    {
                        int closeParen = decl.IndexOf(')', afterPub);
                        if (closeParen > afterPub)
                        {
                            // `pub(crate)` / `pub(super)` is non-public outside crate; only bare `pub` is public.
                            decl = decl.Substring(closeParen + 1).TrimStart();
                        }
                    }
                    else
                    {
                        isPublic = true;
                        decl = decl.Substring(afterPub).TrimStart();
                    }
                }

                int colonIdx = decl.IndexOf(':');
                if (colonIdx <= 0)
                {
                    fieldIndex++;
                    continue;
                }

                string fieldName = decl.Substring(0, colonIdx).Trim();
                string rawType = decl.Substring(colonIdx + 1).Trim();
                string resolvedType = ResolveTypeAliases(rawType, imports);

                bool isExposed = (isPublic || hasSerializeField) && !hasHideInInspector;
                if (isExposed)
                {
                    RilsSerializedFieldSchema.ClassifyType(
                        resolvedType,
                        out bool isOption,
                        out string innerType,
                        out RilsSerializedFieldKind kind);
                    result.Add(new RilsSerializedFieldSchema
                    {
                        FieldIndex = fieldIndex,
                        Name = fieldName,
                        RilsType = resolvedType,
                        InnerTypeName = innerType,
                        Kind = kind,
                        IsOption = isOption,
                        IsPublic = isPublic,
                        HasRange = hasRange,
                        RangeMin = rangeMin,
                        RangeMax = rangeMax,
                        Header = header,
                        Tooltip = tooltip,
                    });
                }

                fieldIndex++;
            }

            return result;
        }

        private static string ResolveTypeAliases(string rawType, Dictionary<string, string> imports)
        {
            string trimmed = rawType.Trim();
            if (trimmed.StartsWith("Option<", StringComparison.Ordinal) && trimmed.EndsWith(">", StringComparison.Ordinal))
            {
                string inner = trimmed.Substring(7, trimmed.Length - 8).Trim();
                return "Option<" + ResolveSimpleType(inner, imports) + ">";
            }
            return ResolveSimpleType(trimmed, imports);
        }

        private static string ResolveSimpleType(string typeName, Dictionary<string, string> imports)
        {
            if (imports.TryGetValue(typeName, out string? mapped))
            {
                return mapped;
            }
            return typeName;
        }

        private static List<string> SplitTopLevelCommaEntries(string body)
        {
            var parts = new List<string>();
            int start = 0;
            int paren = 0;
            int bracket = 0;
            int angle = 0;
            int brace = 0;
            bool inString = false;

            for (int i = 0; i < body.Length; i++)
            {
                char c = body[i];
                if (inString)
                {
                    if (c == '\\' && i + 1 < body.Length)
                    {
                        i++;
                    }
                    else if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }
                switch (c)
                {
                    case '"': inString = true; break;
                    case '(': paren++; break;
                    case ')': if (paren > 0) paren--; break;
                    case '[': bracket++; break;
                    case ']': if (bracket > 0) bracket--; break;
                    case '<': angle++; break;
                    case '>': if (angle > 0) angle--; break;
                    case '{': brace++; break;
                    case '}': if (brace > 0) brace--; break;
                    case ',' when paren == 0 && bracket == 0 && angle == 0 && brace == 0:
                        parts.Add(body.Substring(start, i - start));
                        start = i + 1;
                        break;
                }
            }
            if (start < body.Length)
            {
                parts.Add(body.Substring(start));
            }
            return parts;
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
                if (c == '"') inString = true;
                else if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static int FindMatchingBracket(string text, int openIndex)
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
                if (c == '"') inString = true;
                else if (c == '[') depth++;
                else if (c == ']')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static string UnquoteFirstString(string args)
        {
            int firstQuote = args.IndexOf('"');
            if (firstQuote < 0) return args.Trim();
            var sb = new StringBuilder();
            for (int i = firstQuote + 1; i < args.Length; i++)
            {
                char c = args[i];
                if (c == '\\' && i + 1 < args.Length)
                {
                    char next = args[++i];
                    sb.Append(next switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        '"' => '"',
                        '\\' => '\\',
                        _ => next,
                    });
                }
                else if (c == '"')
                {
                    break;
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static bool TryParseTwoFloats(string args, out float minV, out float maxV)
        {
            minV = 0f;
            maxV = 1f;
            string[] parts = args.Split(',');
            if (parts.Length < 2) return false;
            string a = StripNumericSuffix(parts[0].Trim());
            string b = StripNumericSuffix(parts[1].Trim());
            int eqA = a.IndexOf('=');
            if (eqA >= 0) a = a.Substring(eqA + 1).Trim();
            int eqB = b.IndexOf('=');
            if (eqB >= 0) b = b.Substring(eqB + 1).Trim();
            return float.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out minV)
                && float.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out maxV);
        }

        private static string StripNumericSuffix(string token)
        {
            if (token.EndsWith("f32", StringComparison.Ordinal) || token.EndsWith("f64", StringComparison.Ordinal))
            {
                return token.Substring(0, token.Length - 3);
            }
            if (token.EndsWith("i32", StringComparison.Ordinal) || token.EndsWith("i64", StringComparison.Ordinal))
            {
                return token.Substring(0, token.Length - 3);
            }
            return token;
        }

        private static string StripCommentsPreservingStrings(string source)
        {
            var sb = new StringBuilder(source.Length);
            int length = source.Length;
            int i = 0;
            while (i < length)
            {
                char c = source[i];
                char next = i + 1 < length ? source[i + 1] : '\0';

                if (c == '/' && next == '/')
                {
                    i += 2;
                    while (i < length && source[i] != '\n') i++;
                    continue;
                }
                if (c == '/' && next == '*')
                {
                    int depth = 1;
                    i += 2;
                    while (i < length && depth > 0)
                    {
                        if (source[i] == '/' && i + 1 < length && source[i + 1] == '*') { depth++; i += 2; }
                        else if (source[i] == '*' && i + 1 < length && source[i + 1] == '/') { depth--; i += 2; }
                        else { if (source[i] == '\n') sb.Append('\n'); i++; }
                    }
                    sb.Append(' ');
                    continue;
                }
                if (c == '"')
                {
                    sb.Append(c);
                    i++;
                    while (i < length)
                    {
                        char sc = source[i];
                        sb.Append(sc);
                        i++;
                        if (sc == '\\' && i < length)
                        {
                            sb.Append(source[i]);
                            i++;
                        }
                        else if (sc == '"')
                        {
                            break;
                        }
                    }
                    continue;
                }
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        private static string StripCommentsAndStrings(string source)
        {
            var sb = new StringBuilder(source.Length);
            int length = source.Length;
            int i = 0;
            while (i < length)
            {
                char c = source[i];
                char next = i + 1 < length ? source[i + 1] : '\0';

                if (c == '/' && next == '/')
                {
                    i += 2;
                    while (i < length && source[i] != '\n') i++;
                    continue;
                }

                if (c == '/' && next == '*')
                {
                    int depth = 1;
                    i += 2;
                    while (i < length && depth > 0)
                    {
                        if (source[i] == '/' && i + 1 < length && source[i + 1] == '*')
                        {
                            depth++;
                            i += 2;
                        }
                        else if (source[i] == '*' && i + 1 < length && source[i + 1] == '/')
                        {
                            depth--;
                            i += 2;
                        }
                        else
                        {
                            if (source[i] == '\n') sb.Append('\n');
                            i++;
                        }
                    }
                    sb.Append(' ');
                    continue;
                }

                if (c == '"')
                {
                    i++;
                    while (i < length)
                    {
                        if (source[i] == '\\') { i += 2; continue; }
                        if (source[i] == '"') { i++; break; }
                        if (source[i] == '\n') sb.Append('\n');
                        i++;
                    }
                    sb.Append(' ');
                    continue;
                }

                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }
    }
}
