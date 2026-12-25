#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Rils.Unity.Editor
{
    /// Fast, zero-VM source scanner used during Unity asset import to discover `RilsBehaviour`
    /// implementations across a crate's module tree (or a standalone script) without invoking
    /// full bytecode compilation or serializing `.rilsbc` into Unity assets on every edit.
    internal static class RilsBehaviourSourceScanner
    {
        private static readonly Regex ModuleDeclaration = new Regex(
            @"(?m)^\s*(?:pub(?:\s*\([^)]*\))?\s+)?mod\s+([A-Za-z_][A-Za-z0-9_]*)\s*;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex BehaviourImplDeclaration = new Regex(
            @"\bimpl(?:\s*<[^>]*>)?\s+(?:[A-Za-z_][A-Za-z0-9_]*::)*RilsBehaviour\s+for\s+([A-Za-z_][A-Za-z0-9_]*)\b",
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

        /// Discovers all `RilsBehaviour` target IDs reachable from `entryFullPath` (e.g. `src/lib.rils`),
        /// matching the exact module-qualified names emitted by `rils_module_trait_implementation_count`.
        internal static IReadOnlyList<string> DiscoverCrateBehaviourEntries(string entryFullPath)
        {
            var entries = new HashSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ScanFileRecursive(
                Path.GetFullPath(entryFullPath),
                modulePrefix: string.Empty,
                isCrateRoot: true,
                visited,
                entries);
            var sorted = new List<string>(entries);
            sorted.Sort(StringComparer.Ordinal);
            return sorted;
        }

        /// Discovers `RilsBehaviour` target IDs defined directly in a standalone `.rils` script file.
        internal static IReadOnlyList<string> DiscoverStandaloneScriptEntries(string sourceFullPath)
        {
            var entries = new HashSet<string>(StringComparer.Ordinal);
            if (File.Exists(sourceFullPath))
            {
                string stripped = StripCommentsAndStrings(File.ReadAllText(sourceFullPath, Encoding.UTF8));
                foreach (Match match in BehaviourImplDeclaration.Matches(stripped))
                {
                    entries.Add(match.Groups[1].Value);
                }
            }
            var sorted = new List<string>(entries);
            sorted.Sort(StringComparer.Ordinal);
            return sorted;
        }

        private static void ScanFileRecursive(
            string sourcePath,
            string modulePrefix,
            bool isCrateRoot,
            HashSet<string> visited,
            HashSet<string> entries)
        {
            sourcePath = Path.GetFullPath(sourcePath);
            if (!visited.Add(sourcePath) || !File.Exists(sourcePath))
            {
                return;
            }

            string rawSource = File.ReadAllText(sourcePath, Encoding.UTF8);
            string stripped = StripCommentsAndStrings(rawSource);

            foreach (Match match in BehaviourImplDeclaration.Matches(stripped))
            {
                string typeName = match.Groups[1].Value;
                string qualified = string.IsNullOrEmpty(modulePrefix)
                    ? typeName
                    : modulePrefix + "::" + typeName;
                entries.Add(qualified);
            }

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
                ScanFileRecursive(childPath, nextPrefix, isCrateRoot: false, visited, entries);
            }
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

                // Line comment
                if (c == '/' && next == '/')
                {
                    i += 2;
                    while (i < length && source[i] != '\n') i++;
                    continue;
                }

                // Block comment (supports nesting)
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

                // Double-quoted string literal
                if (c == '"')
                {
                    sb.Append(' ');
                    i++;
                    while (i < length)
                    {
                        if (source[i] == '\\' && i + 1 < length)
                        {
                            i += 2;
                            continue;
                        }
                        if (source[i] == '"')
                        {
                            i++;
                            break;
                        }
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
    }
}
