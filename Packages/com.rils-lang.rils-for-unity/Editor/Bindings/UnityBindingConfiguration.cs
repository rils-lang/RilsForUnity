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

        internal static UnityBindingConfiguration LoadProjectConfiguration()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string path = Path.Combine(projectRoot, "rils.toml");
            if (!File.Exists(path))
            {
                throw new InvalidOperationException($"Unity binding generation requires '{path}'.");
            }

            string source = File.ReadAllText(path);
            Match section = BindingsSection.Match(source);
            if (!section.Success)
            {
                throw new InvalidOperationException("rils.toml is missing [unity.bindings].");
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
            string manifestDirectory = ".rils/manifest";
            string csharpOutputDirectory = "Assets/RilsGenerated/Bindings";
            foreach (Match item in StringProperty.Matches(body))
            {
                string value = Regex.Unescape(item.Groups["value"].Value);
                if (string.IsNullOrWhiteSpace(value) || Path.IsPathRooted(value))
                    throw new InvalidOperationException(
                        $"rils.toml [unity.bindings].{item.Groups["name"].Value} must be a non-empty project-relative path.");
                if (item.Groups["name"].Value == "manifest_dir") manifestDirectory = value;
                else csharpOutputDirectory = value;
            }
            return new UnityBindingConfiguration(
                assemblies.AsReadOnly(), manifestDirectory, csharpOutputDirectory);
        }
    }
}
