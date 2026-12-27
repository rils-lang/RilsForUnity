#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Rils.Unity.Editor
{
    internal sealed class UnityBindingConfiguration
    {
        private static readonly Regex BindingsSection = new Regex(
            @"(?ms)^\s*\[unity\.bindings\]\s*(?<body>.*?)(?=^\s*\[|\z)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex AssembliesProperty = new Regex(
            @"(?ms)^\s*assemblies\s*=\s*\[(?<items>.*?)\]",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex QuotedString = new Regex(
            "\"(?<value>(?:\\\\.|[^\"\\\\])*)\"",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex StringProperty = new Regex(
            @"(?m)^\s*(?<name>manifest_dir|csharp_output)\s*=\s*""(?<value>(?:\\.|[^""\\])*)""\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private UnityBindingConfiguration(
            IReadOnlyList<string> assemblies,
            string manifestDirectory,
            string csharpOutputDirectory)
        {
            Assemblies = assemblies;
            ManifestDirectory = manifestDirectory;
            CSharpOutputDirectory = csharpOutputDirectory;
        }

        internal IReadOnlyList<string> Assemblies { get; }
        internal string ManifestDirectory { get; }
        internal string CSharpOutputDirectory { get; }

        internal static UnityBindingConfiguration Create(
            IEnumerable<string> assemblies,
            string manifestDirectory = RilsProjectSettings.DefaultManifestDirectory,
            string csharpOutputDirectory = RilsProjectSettings.DefaultCSharpOutputDirectory)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string candidate in assemblies)
            {
                string trimmed = candidate?.Trim() ?? string.Empty;
                if (trimmed.Length == 0 || !seen.Add(trimmed)) continue;
                list.Add(trimmed);
            }
            if (list.Count == 0)
            {
                throw new InvalidOperationException("At least one Unity binding assembly must be specified.");
            }
            return new UnityBindingConfiguration(
                list.AsReadOnly(),
                ValidateProjectRelativePath(manifestDirectory, nameof(manifestDirectory)),
                ValidateProjectRelativePath(csharpOutputDirectory, nameof(csharpOutputDirectory)));
        }

        internal static UnityBindingConfiguration LoadProjectConfiguration()
        {
            if (RilsProjectSettings.ExistsOnDisk())
            {
                return FromSettings(RilsProjectSettings.instance);
            }

            // Backward compatibility: fall back to legacy root `rils.toml` if present.
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string legacyToml = Path.Combine(projectRoot, "rils.toml");
            if (File.Exists(legacyToml) && TryLoadFromToml(legacyToml, out UnityBindingConfiguration? fromToml))
            {
                return fromToml!;
            }

            return FromSettings(RilsProjectSettings.instance);
        }

        private static UnityBindingConfiguration FromSettings(RilsProjectSettings settings)
        {
            var assemblies = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string candidate in settings.BindingAssemblies)
            {
                string trimmed = candidate?.Trim() ?? string.Empty;
                if (trimmed.Length == 0)
                {
                    throw new InvalidOperationException("Unity assembly names in RilsSettings cannot be empty.");
                }
                if (!seen.Add(trimmed))
                {
                    throw new InvalidOperationException(
                        $"Unity binding assembly '{trimmed}' is configured more than once in RilsSettings.");
                }
                assemblies.Add(trimmed);
            }
            if (assemblies.Count == 0)
            {
                throw new InvalidOperationException(
                    "RilsSettings must configure at least one Unity binding assembly.");
            }

            string manifestDirectory = ValidateProjectRelativePath(
                settings.ManifestDirectory, "manifestDirectory");
            string csharpOutputDirectory = ValidateProjectRelativePath(
                settings.CSharpOutputDirectory, "csharpOutputDirectory");
            return new UnityBindingConfiguration(
                assemblies.AsReadOnly(),
                manifestDirectory,
                csharpOutputDirectory);
        }

        private static bool TryLoadFromToml(string path, out UnityBindingConfiguration? configuration)
        {
            configuration = null;
            string source = File.ReadAllText(path);
            Match section = BindingsSection.Match(source);
            if (!section.Success)
            {
                return false;
            }
            Match property = AssembliesProperty.Match(section.Groups["body"].Value);
            if (!property.Success)
            {
                throw new InvalidOperationException(
                    "rils.toml [unity.bindings] is missing the assemblies array.");
            }

            var assemblies = new List<string>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match item in QuotedString.Matches(property.Groups["items"].Value))
            {
                string name = Regex.Unescape(item.Groups["value"].Value);
                if (string.IsNullOrWhiteSpace(name))
                {
                    throw new InvalidOperationException("Unity assembly names cannot be empty.");
                }
                if (!names.Add(name))
                {
                    throw new InvalidOperationException(
                        $"Unity binding assembly '{name}' is configured more than once.");
                }
                assemblies.Add(name);
            }
            if (assemblies.Count == 0)
            {
                throw new InvalidOperationException(
                    "rils.toml [unity.bindings].assemblies must contain at least one assembly.");
            }

            string body = section.Groups["body"].Value;
            string manifestDirectory = RilsProjectSettings.DefaultManifestDirectory;
            string csharpOutputDirectory = RilsProjectSettings.DefaultCSharpOutputDirectory;
            foreach (Match item in StringProperty.Matches(body))
            {
                string value = ValidateProjectRelativePath(
                    Regex.Unescape(item.Groups["value"].Value),
                    $"rils.toml [unity.bindings].{item.Groups["name"].Value}");
                if (item.Groups["name"].Value == "manifest_dir") manifestDirectory = value;
                else csharpOutputDirectory = value;
            }

            configuration = new UnityBindingConfiguration(
                assemblies.AsReadOnly(),
                manifestDirectory,
                csharpOutputDirectory);
            return true;
        }

        private static string ValidateProjectRelativePath(string value, string label)
        {
            if (string.IsNullOrWhiteSpace(value) || Path.IsPathRooted(value))
            {
                throw new InvalidOperationException(
                    $"{label} must be a non-empty project-relative path.");
            }
            return value.Trim();
        }
    }
}
