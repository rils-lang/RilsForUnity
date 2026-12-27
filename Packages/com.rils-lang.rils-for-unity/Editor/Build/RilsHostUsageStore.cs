#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Rils.CSharp;
using UnityEngine;

namespace Rils.Unity.Editor
{
    [Serializable]
    internal sealed class RilsHostFunctionUsage
    {
        public string name = string.Empty;
        public string capability = string.Empty;
        public List<string> parameters = new List<string>();
        public string return_type = string.Empty;
    }

    [Serializable]
    internal sealed class RilsHostGenericInstantiation
    {
        public string canonical_name = string.Empty;
        public string specialized_symbol = string.Empty;
        public string capability = string.Empty;
        public List<string> type_arguments = new List<string>();
        public List<string> parameters = new List<string>();
        public string return_type = string.Empty;
        public bool monomorphized;
    }

    [Serializable]
    internal sealed class RilsHostUsageReport
    {
        public List<RilsHostFunctionUsage> functions = new List<RilsHostFunctionUsage>();
        public List<RilsHostGenericInstantiation> generic_instantiations =
            new List<RilsHostGenericInstantiation>();

        internal bool IsEmpty =>
            (functions == null || functions.Count == 0)
            && (generic_instantiations == null || generic_instantiations.Count == 0);
    }

    /// Persists and aggregates per-crate host usage sidecars (`<artifact>.usage.json`)
    /// so Editor dynamic Expression fallbacks, demand-driven Tree-Shaking, and Player
    /// monomorphization share a single deterministic view of all Unity APIs used by Rils.
    internal static class RilsHostUsageStore
    {
        internal const string SidecarExtension = ".usage.json";
        internal const string RelativeSyncedUsageHashPath = ".rils/generated/synced-usage.hash";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        internal static string GetSidecarPath(string artifactPath) => artifactPath + SidecarExtension;

        internal static string SpecializedCanonicalKey(RilsHostGenericInstantiation instantiation)
        {
            string parameters = instantiation.parameters == null
                ? string.Empty
                : string.Join(",", instantiation.parameters);
            return $"mono:{instantiation.specialized_symbol}({parameters})->{instantiation.return_type}";
        }

        internal static ulong SpecializedFunctionId(RilsHostGenericInstantiation instantiation) =>
            RilsHostStableId.FromCanonicalName(SpecializedCanonicalKey(instantiation));

        internal static RilsHostUsageReport ParseJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new RilsHostUsageReport();
            }
            RilsHostUsageReport? parsed = JsonUtility.FromJson<RilsHostUsageReport>(json);
            if (parsed == null)
            {
                return new RilsHostUsageReport();
            }
            parsed.functions ??= new List<RilsHostFunctionUsage>();
            parsed.generic_instantiations ??= new List<RilsHostGenericInstantiation>();
            return parsed;
        }

        internal static string ToJson(RilsHostUsageReport report) =>
            JsonUtility.ToJson(report ?? new RilsHostUsageReport(), prettyPrint: false);

        internal static void SaveSidecar(string artifactPath, string usageJson)
        {
            string sidecarPath = GetSidecarPath(artifactPath);
            string normalized = string.IsNullOrWhiteSpace(usageJson)
                ? "{\"functions\":[],\"generic_instantiations\":[]}"
                : usageJson;
            if (File.Exists(sidecarPath)
                && string.Equals(File.ReadAllText(sidecarPath, Utf8), normalized, StringComparison.Ordinal))
            {
                return;
            }
            string? directory = Path.GetDirectoryName(sidecarPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(sidecarPath, normalized, Utf8);
        }

        internal static RilsHostUsageReport? TryLoadSidecar(string artifactPath)
        {
            string sidecarPath = GetSidecarPath(artifactPath);
            if (!File.Exists(sidecarPath))
            {
                return null;
            }
            return ParseJson(File.ReadAllText(sidecarPath, Utf8));
        }

        internal static RilsHostUsageReport AggregateEditorUsage() =>
            AggregateFromDirectory(RilsCrateBuildPipeline.EditorBuildOutputRoot);

        internal static RilsHostUsageReport AggregateFromDirectory(string rootDirectory)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
            {
                return new RilsHostUsageReport();
            }
            var reports = new List<RilsHostUsageReport>();
            foreach (string path in Directory.GetFiles(rootDirectory, "*" + SidecarExtension, SearchOption.AllDirectories)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    reports.Add(ParseJson(File.ReadAllText(path, Utf8)));
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RilsUsage] Ignoring unreadable host usage sidecar '{path}': {ex.Message}");
                }
            }
            return Merge(reports);
        }

        internal static RilsHostUsageReport Merge(IEnumerable<RilsHostUsageReport> reports)
        {
            var functions = new SortedDictionary<string, RilsHostFunctionUsage>(StringComparer.Ordinal);
            var generics = new SortedDictionary<string, RilsHostGenericInstantiation>(StringComparer.Ordinal);

            foreach (RilsHostUsageReport report in reports)
            {
                if (report == null) continue;
                if (report.functions != null)
                {
                    foreach (RilsHostFunctionUsage fn in report.functions)
                    {
                        if (fn == null || string.IsNullOrWhiteSpace(fn.name)) continue;
                        string key = FunctionKey(fn);
                        if (!functions.ContainsKey(key))
                        {
                            functions[key] = new RilsHostFunctionUsage
                            {
                                name = fn.name,
                                capability = fn.capability ?? string.Empty,
                                parameters = fn.parameters != null
                                    ? new List<string>(fn.parameters)
                                    : new List<string>(),
                                return_type = fn.return_type ?? string.Empty,
                            };
                        }
                    }
                }
                if (report.generic_instantiations != null)
                {
                    foreach (RilsHostGenericInstantiation inst in report.generic_instantiations)
                    {
                        if (inst == null || string.IsNullOrWhiteSpace(inst.canonical_name)) continue;
                        string key = GenericKey(inst);
                        if (generics.TryGetValue(key, out RilsHostGenericInstantiation? existing))
                        {
                            existing.monomorphized |= inst.monomorphized;
                        }
                        else
                        {
                            generics[key] = new RilsHostGenericInstantiation
                            {
                                canonical_name = inst.canonical_name,
                                specialized_symbol = inst.specialized_symbol ?? string.Empty,
                                capability = inst.capability ?? string.Empty,
                                type_arguments = inst.type_arguments != null
                                    ? new List<string>(inst.type_arguments)
                                    : new List<string>(),
                                parameters = inst.parameters != null
                                    ? new List<string>(inst.parameters)
                                    : new List<string>(),
                                return_type = inst.return_type ?? string.Empty,
                                monomorphized = inst.monomorphized,
                            };
                        }
                    }
                }
            }

            return new RilsHostUsageReport
            {
                functions = functions.Values.ToList(),
                generic_instantiations = generics.Values.ToList(),
            };
        }

        internal static string ComputeSignatureHash(RilsHostUsageReport report)
        {
            var sb = new StringBuilder(1024);
            sb.Append("v1|");
            if (report.functions != null)
            {
                foreach (RilsHostFunctionUsage fn in report.functions.OrderBy(FunctionKey, StringComparer.Ordinal))
                {
                    sb.Append("F:").Append(FunctionKey(fn)).Append(';');
                }
            }
            if (report.generic_instantiations != null)
            {
                foreach (RilsHostGenericInstantiation inst in report.generic_instantiations
                             .OrderBy(GenericKey, StringComparer.Ordinal))
                {
                    sb.Append("G:")
                        .Append(GenericKey(inst))
                        .Append('|')
                        .Append(inst.monomorphized ? 'M' : 'E')
                        .Append(';');
                }
            }

            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Utf8.GetBytes(sb.ToString()));
            var hex = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                hex.Append(hash[i].ToString("x2"));
            }
            return hex.ToString();
        }

        internal static string GetSyncedUsageHash()
        {
            string fullPath = GetSyncedUsageHashFullPath();
            return File.Exists(fullPath) ? File.ReadAllText(fullPath, Utf8).Trim() : string.Empty;
        }

        internal static void SaveSyncedUsageHash(RilsHostUsageReport report)
        {
            string fullPath = GetSyncedUsageHashFullPath();
            string hash = ComputeSignatureHash(report);
            if (File.Exists(fullPath) && string.Equals(File.ReadAllText(fullPath, Utf8).Trim(), hash, StringComparison.Ordinal))
            {
                return;
            }
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(fullPath, hash + "\n", Utf8);
        }

        internal static bool HasPendingStaticSync(RilsHostUsageReport? explicitUsage = null)
        {
            RilsHostUsageReport usage = explicitUsage ?? AggregateEditorUsage();
            if (usage.IsEmpty)
            {
                return false;
            }
            string currentHash = ComputeSignatureHash(usage);
            string syncedHash = GetSyncedUsageHash();
            return !string.Equals(currentHash, syncedHash, StringComparison.Ordinal);
        }

        internal static string FunctionKey(RilsHostFunctionUsage fn)
        {
            string parameters = fn.parameters == null ? string.Empty : string.Join(",", fn.parameters);
            return $"{fn.name}({parameters})->{fn.return_type}";
        }

        internal static string GenericKey(RilsHostGenericInstantiation inst)
        {
            string typeArgs = inst.type_arguments == null ? string.Empty : string.Join(",", inst.type_arguments);
            string parameters = inst.parameters == null ? string.Empty : string.Join(",", inst.parameters);
            return $"{inst.canonical_name}<{typeArgs}>({parameters})->{inst.return_type}";
        }

        private static string GetSyncedUsageHashFullPath()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return Path.Combine(projectRoot, RelativeSyncedUsageHashPath);
        }
    }
}
