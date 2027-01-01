#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Rils.Unity.Editor
{
    internal enum RilsPermissionMode
    {
        All = 0,
        Whitelist = 1,
        Blacklist = 2,
    }

    internal sealed class RilsDependencySpec
    {
        internal RilsDependencySpec(string name, string path, bool prelude, string guid = "")
        {
            Name = name;
            Path = path;
            Prelude = prelude;
            Guid = guid ?? string.Empty;
        }

        internal string Name { get; set; }
        internal string Path { get; set; }
        internal bool Prelude { get; set; }
        /// Stable Unity AssetDatabase GUID for the referenced `rils.toml` (stored in `.meta`, never written to `rils.toml`).
        internal string Guid { get; set; }
    }

    /// Lightweight parser, serializer, and ownership helper for Unity-managed `rils.toml` crates.
    internal sealed class RilsProjectManifest
    {
        internal const string FileName = "rils.toml";
        internal const string BuiltInRilsForUnityRelativePackagePath =
            "Packages/com.rils-lang.rils-for-unity/Runtime/Rils";

        private static readonly Regex SectionHeader = new Regex(
            @"^\s*\[(?<header>[^\]]+)\]\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex QuotedString = new Regex(
            "\"(?<value>(?:\\\\.|[^\"\\\\])*)\"",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex KeyValue = new Regex(
            @"^\s*(?<key>[A-Za-z_][A-Za-z0-9_-]*)\s*=\s*(?<value>.+?)\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex InlinePath = new Regex(
            @"\bpath\s*=\s*""(?<value>(?:\\.|[^""\\])*)""",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex InlinePrelude = new Regex(
            @"\bprelude\s*=\s*(?<value>true|false)\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal string Name { get; set; } = "rils_crate";
        internal List<string> SourceDirectories { get; } = new List<string>();
        internal List<RilsDependencySpec> Dependencies { get; } = new List<RilsDependencySpec>();
        internal RilsPermissionMode PermissionMode { get; set; } = RilsPermissionMode.All;
        internal List<string> Permissions { get; } = new List<string>();
        internal List<string> PreservedSections { get; } = new List<string>();

        private sealed class CachedManifestSnapshot
        {
            internal readonly long FileLength;
            internal readonly long LastWriteTimeUtcTicks;
            internal readonly RilsProjectManifest Manifest;
            internal readonly string? CachedEntryFileFullPath;

            internal CachedManifestSnapshot(
                long fileLength,
                long lastWriteTimeUtcTicks,
                RilsProjectManifest manifest,
                string? cachedEntryFileFullPath)
            {
                FileLength = fileLength;
                LastWriteTimeUtcTicks = lastWriteTimeUtcTicks;
                Manifest = manifest;
                CachedEntryFileFullPath = cachedEntryFileFullPath;
            }
        }

        private static readonly ConcurrentDictionary<string, CachedManifestSnapshot> ManifestCache =
            new ConcurrentDictionary<string, CachedManifestSnapshot>(StringComparer.OrdinalIgnoreCase);

        internal static void ClearManifestCache() => ManifestCache.Clear();

        /// Returns a cached read-only parsed `RilsProjectManifest` validated against the file's
        /// current `(Length, LastWriteTimeUtc.Ticks)`. Callers MUST NOT mutate the returned object.
        internal static RilsProjectManifest? TryLoadReadOnlyCached(
            string manifestFullPath,
            out string? resolvedEntryFileFullPath)
        {
            resolvedEntryFileFullPath = null;
            if (string.IsNullOrWhiteSpace(manifestFullPath))
            {
                return null;
            }

            string canonical = Path.GetFullPath(manifestFullPath);
            var info = new FileInfo(canonical);
            if (!info.Exists)
            {
                ManifestCache.TryRemove(canonical, out _);
                return null;
            }

            long length = info.Length;
            long mtimeTicks = info.LastWriteTimeUtc.Ticks;
            if (ManifestCache.TryGetValue(canonical, out CachedManifestSnapshot? cached)
                && cached.FileLength == length
                && cached.LastWriteTimeUtcTicks == mtimeTicks)
            {
                string? cachedEntry = cached.CachedEntryFileFullPath;
                if (cachedEntry != null && File.Exists(cachedEntry))
                {
                    resolvedEntryFileFullPath = cachedEntry;
                    return cached.Manifest;
                }
                if (cachedEntry == null)
                {
                    string? refreshed = cached.Manifest.ResolveEntryFileFullPath(canonical);
                    if (refreshed == null)
                    {
                        return cached.Manifest;
                    }
                    ManifestCache[canonical] = new CachedManifestSnapshot(length, mtimeTicks, cached.Manifest, refreshed);
                    resolvedEntryFileFullPath = refreshed;
                    return cached.Manifest;
                }
            }

            string folderName = Path.GetFileName(Path.GetDirectoryName(canonical) ?? "rils_crate");
            RilsProjectManifest parsed = Parse(File.ReadAllText(canonical), folderName);
            string? entry = parsed.ResolveEntryFileFullPath(canonical);
            ManifestCache[canonical] = new CachedManifestSnapshot(length, mtimeTicks, parsed, entry);
            resolvedEntryFileFullPath = entry;
            return parsed;
        }

        internal static RilsProjectManifest Parse(string source, string fallbackName = "rils_crate")
        {
            var manifest = new RilsProjectManifest { Name = SanitizeIdentifier(fallbackName) };
            string[] lines = source.Replace("\r\n", "\n").Split('\n');

            string currentSection = string.Empty;
            var currentExtraLines = new List<string>();
            bool capturingExtra = false;

            void FlushExtra()
            {
                if (!capturingExtra || currentExtraLines.Count == 0) return;
                manifest.PreservedSections.Add(string.Join("\n", currentExtraLines).TrimEnd());
                currentExtraLines.Clear();
                capturingExtra = false;
            }

            var depByName = new Dictionary<string, RilsDependencySpec>(StringComparer.Ordinal);
            for (int index = 0; index < lines.Length; index++)
            {
                string rawLine = lines[index];
                string trimmed = StripInlineComment(rawLine).Trim();
                if (trimmed.Length == 0)
                {
                    if (capturingExtra) currentExtraLines.Add(rawLine);
                    continue;
                }

                Match headerMatch = SectionHeader.Match(trimmed);
                if (headerMatch.Success)
                {
                    FlushExtra();
                    currentSection = headerMatch.Groups["header"].Value.Trim();
                    if (currentSection != "project"
                        && currentSection != "dependencies"
                        && !currentSection.StartsWith("dependencies.", StringComparison.Ordinal)
                        && currentSection != "permissions")
                    {
                        capturingExtra = true;
                        currentExtraLines.Add(rawLine);
                    }
                    continue;
                }

                if (capturingExtra)
                {
                    currentExtraLines.Add(rawLine);
                    continue;
                }

                // Collect multi-line array values when a key opens `[` without closing `]`.
                string logicalLine = trimmed;
                while (logicalLine.Contains("[") && !logicalLine.Contains("]") && index + 1 < lines.Length)
                {
                    index++;
                    logicalLine += " " + StripInlineComment(lines[index]).Trim();
                }

                Match kv = KeyValue.Match(logicalLine);
                if (!kv.Success) continue;
                string key = kv.Groups["key"].Value;
                string value = kv.Groups["value"].Value;

                if (currentSection == "project")
                {
                    if (key == "name")
                    {
                        string? parsed = FirstQuotedString(value);
                        if (!string.IsNullOrWhiteSpace(parsed)) manifest.Name = parsed!;
                    }
                    else if (key == "src")
                    {
                        manifest.SourceDirectories.Clear();
                        foreach (Match item in QuotedString.Matches(value))
                        {
                            string dir = Regex.Unescape(item.Groups["value"].Value).Trim();
                            if (dir.Length > 0 && !manifest.SourceDirectories.Contains(dir))
                            {
                                manifest.SourceDirectories.Add(dir);
                            }
                        }
                    }
                }
                else if (currentSection == "dependencies")
                {
                    Match pathMatch = InlinePath.Match(value);
                    if (pathMatch.Success)
                    {
                        string depPath = Regex.Unescape(pathMatch.Groups["value"].Value);
                        bool prelude = InlinePrelude.Match(value) is { Success: true } preMatch
                            && preMatch.Groups["value"].Value == "true";
                        var dep = new RilsDependencySpec(key, depPath, prelude);
                        depByName[key] = dep;
                        manifest.Dependencies.Add(dep);
                    }
                }
                else if (currentSection.StartsWith("dependencies.", StringComparison.Ordinal))
                {
                    string depName = currentSection.Substring("dependencies.".Length).Trim();
                    if (!depByName.TryGetValue(depName, out RilsDependencySpec? dep))
                    {
                        dep = new RilsDependencySpec(depName, string.Empty, prelude: false);
                        depByName[depName] = dep;
                        manifest.Dependencies.Add(dep);
                    }
                    if (key == "path")
                    {
                        string? parsed = FirstQuotedString(value);
                        if (parsed != null) dep.Path = parsed;
                    }
                    else if (key == "prelude")
                    {
                        dep.Prelude = string.Equals(value.Trim(), "true", StringComparison.Ordinal);
                    }
                }
                else if (currentSection == "permissions")
                {
                    if (key == "allow" || key == "deny")
                    {
                        manifest.PermissionMode = key == "allow"
                            ? RilsPermissionMode.Whitelist
                            : RilsPermissionMode.Blacklist;
                        manifest.Permissions.Clear();
                        foreach (Match item in QuotedString.Matches(value))
                        {
                            string cap = Regex.Unescape(item.Groups["value"].Value).Trim();
                            if (cap.Length > 0 && !manifest.Permissions.Contains(cap))
                            {
                                manifest.Permissions.Add(cap);
                            }
                        }
                    }
                }
            }

            FlushExtra();
            if (manifest.SourceDirectories.Count == 0)
            {
                manifest.SourceDirectories.Add("src");
            }
            return manifest;
        }

        internal string Serialize()
        {
            var sb = new StringBuilder();
            sb.AppendLine("[project]");
            sb.Append("name = \"").Append(EscapeToml(SanitizeIdentifier(Name))).AppendLine("\"");
            List<string> dirs = SourceDirectories
                .Where(dir => !string.IsNullOrWhiteSpace(dir))
                .Select(dir => dir.Trim().Replace('\\', '/'))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (dirs.Count == 0) dirs.Add("src");
            sb.Append("src = [");
            for (int index = 0; index < dirs.Count; index++)
            {
                if (index > 0) sb.Append(", ");
                sb.Append('"').Append(EscapeToml(dirs[index])).Append('"');
            }
            sb.AppendLine("]");

            foreach (RilsDependencySpec dep in Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep.Name) || string.IsNullOrWhiteSpace(dep.Path)) continue;
                sb.AppendLine();
                sb.Append("[dependencies.").Append(dep.Name.Trim()).AppendLine("]");
                sb.Append("path = \"").Append(EscapeToml(dep.Path.Trim().Replace('\\', '/'))).AppendLine("\"");
                if (dep.Prelude)
                {
                    sb.AppendLine("prelude = true");
                }
            }

            if (PermissionMode != RilsPermissionMode.All)
            {
                sb.AppendLine();
                sb.AppendLine("[permissions]");
                string key = PermissionMode == RilsPermissionMode.Whitelist ? "allow" : "deny";
                sb.Append(key).Append(" = [");
                for (int index = 0; index < Permissions.Count; index++)
                {
                    if (index > 0) sb.Append(", ");
                    sb.Append('"').Append(EscapeToml(Permissions[index])).Append('"');
                }
                sb.AppendLine("]");
            }

            foreach (string preserved in PreservedSections)
            {
                if (string.IsNullOrWhiteSpace(preserved)) continue;
                sb.AppendLine();
                sb.AppendLine(preserved);
            }

            return sb.ToString();
        }

        internal string? ResolveEntryFileFullPath(string manifestFullPath)
        {
            string crateDir = Path.GetDirectoryName(Path.GetFullPath(manifestFullPath)) ?? string.Empty;
            string? libPath = FindNamedRoot(crateDir, "lib.rils");
            if (libPath != null) return libPath;
            return FindNamedRoot(crateDir, "main.rils");
        }

        internal bool ContainsSourceFile(string manifestFullPath, string candidateFullPath)
        {
            string crateDir = Path.GetDirectoryName(Path.GetFullPath(manifestFullPath)) ?? string.Empty;
            string normalizedCandidate = NormalizePath(candidateFullPath);
            foreach (string relativeDir in SourceDirectories)
            {
                string sourceRoot = NormalizePath(Path.Combine(crateDir, relativeDir));
                if (!normalizedCandidate.StartsWith(sourceRoot + "/", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(normalizedCandidate, sourceRoot, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                // Respect nested `rils.toml` boundaries.
                string? current = Path.GetDirectoryName(Path.GetFullPath(candidateFullPath));
                bool insideNested = false;
                while (!string.IsNullOrEmpty(current)
                       && !string.Equals(NormalizePath(current), sourceRoot, StringComparison.OrdinalIgnoreCase)
                       && !string.Equals(NormalizePath(current), NormalizePath(crateDir), StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(Path.Combine(current, FileName)))
                    {
                        insideNested = true;
                        break;
                    }
                    current = Path.GetDirectoryName(current);
                }
                if (!insideNested) return true;
            }
            return false;
        }

        /// Finds the nearest `Assets/**/rils.toml` manifest that owns `assetPath`, if any.
        internal static string? FindOwningAssetManifestPath(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath)
                || !assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string assetsFull = Path.GetFullPath(Application.dataPath);
            string fullPath = Path.GetFullPath(Path.Combine(projectRoot, assetPath));
            string? directory = Path.GetDirectoryName(fullPath);

            while (!string.IsNullOrEmpty(directory)
                   && NormalizePath(directory).StartsWith(NormalizePath(assetsFull), StringComparison.OrdinalIgnoreCase))
            {
                string candidate = Path.Combine(directory, FileName);
                RilsProjectManifest? parsed = TryLoadReadOnlyCached(candidate, out string? entryFullPath);
                if (parsed != null)
                {
                    if (entryFullPath != null
                        && parsed.ContainsSourceFile(candidate, fullPath))
                    {
                        return ToProjectRelativeAssetPath(candidate);
                    }
                    return null;
                }
                if (string.Equals(NormalizePath(directory), NormalizePath(assetsFull), StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                directory = Path.GetDirectoryName(directory);
            }
            return null;
        }

        internal static string ComputeRelativeDirectoryPath(string fromManifestFullPath, string targetManifestFullPath)
        {
            string fromDir = Path.GetDirectoryName(Path.GetFullPath(fromManifestFullPath)) ?? string.Empty;
            string targetDir = Path.GetDirectoryName(Path.GetFullPath(targetManifestFullPath)) ?? string.Empty;
            if (!fromDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                fromDir += Path.DirectorySeparatorChar;
            }
            var fromUri = new Uri(fromDir);
            var targetUri = new Uri(targetDir);
            string relative = Uri.UnescapeDataString(fromUri.MakeRelativeUri(targetUri).ToString());
            relative = relative.TrimEnd('/');
            return string.IsNullOrEmpty(relative) ? "." : relative;
        }

        internal static string ToProjectRelativeAssetPath(string fullPath)
        {
            string projectRoot = NormalizePath(Path.GetFullPath(Path.Combine(Application.dataPath, "..")));
            string normalized = NormalizePath(Path.GetFullPath(fullPath));
            string prefix = projectRoot.EndsWith("/", StringComparison.Ordinal) ? projectRoot : projectRoot + "/";
            return normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? normalized.Substring(prefix.Length)
                : string.Empty;
        }

        internal static string ResolveAssetFullPath(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
            {
                return string.Empty;
            }
            string normalized = assetPath.Replace('\\', '/').Trim();
            if (normalized.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                var packageInfo = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(normalized);
                if (packageInfo != null && !string.IsNullOrEmpty(packageInfo.resolvedPath))
                {
                    string assetPrefix = packageInfo.assetPath.Replace('\\', '/').TrimEnd('/');
                    if (normalized.StartsWith(assetPrefix + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        string relativeInsidePkg = normalized.Substring(assetPrefix.Length + 1);
                        return Path.GetFullPath(Path.Combine(packageInfo.resolvedPath, relativeInsidePkg));
                    }
                    if (string.Equals(normalized, assetPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return Path.GetFullPath(packageInfo.resolvedPath);
                    }
                }
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return Path.GetFullPath(Path.Combine(projectRoot, normalized));
        }

        internal static bool TryFindBuiltInRilsForUnityManifest(out string assetPath, out string fullPath)
        {
            assetPath = $"{BuiltInRilsForUnityRelativePackagePath}/{FileName}";
            fullPath = ResolveAssetFullPath(assetPath);
            if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath))
            {
                return true;
            }
            assetPath = string.Empty;
            fullPath = string.Empty;
            return false;
        }

        internal static bool AreRelativePathsEqual(string? left, string? right)
        {
            string normLeft = (left ?? string.Empty).Trim().Replace('\\', '/').TrimEnd('/');
            string normRight = (right ?? string.Empty).Trim().Replace('\\', '/').TrimEnd('/');
            return string.Equals(normLeft, normRight, StringComparison.Ordinal);
        }

        internal static string SanitizeIdentifier(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "rils_crate";
            var sb = new StringBuilder(raw.Length);
            foreach (char ch in raw.Trim())
            {
                if (char.IsLetterOrDigit(ch) || ch == '_') sb.Append(char.ToLowerInvariant(ch));
                else sb.Append('_');
            }
            if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, '_');
            string result = sb.ToString();
            if (result is "crate" or "self" or "super" or "core" or "std" or "prelude")
            {
                return "rils_" + result;
            }
            return result;
        }

        private string? FindNamedRoot(string crateDir, string fileName)
        {
            foreach (string relativeDir in SourceDirectories)
            {
                string candidate = Path.Combine(crateDir, relativeDir, fileName);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
            return null;
        }

        private static string? FirstQuotedString(string value)
        {
            Match match = QuotedString.Match(value);
            return match.Success ? Regex.Unescape(match.Groups["value"].Value) : null;
        }

        private static string StripInlineComment(string line)
        {
            bool inString = false;
            bool escaped = false;
            for (int index = 0; index < line.Length; index++)
            {
                char ch = line[index];
                if (inString)
                {
                    if (escaped) escaped = false;
                    else if (ch == '\\') escaped = true;
                    else if (ch == '"') inString = false;
                }
                else
                {
                    if (ch == '"') inString = true;
                    else if (ch == '#') return line.Substring(0, index);
                }
            }
            return line;
        }

        private static string EscapeToml(string value) =>
            value.Replace("\\", "\\\\").Replace("\"", "\\\"");

        private static string NormalizePath(string path) =>
            path.Replace('\\', '/').TrimEnd('/');
    }
}
