#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor.Compilation;
using CompilerAssembly = UnityEditor.Compilation.Assembly;

namespace Rils.Unity.Editor
{
    internal enum UnityBindingAssemblyCategory
    {
        UnityEngineModule = 0,
        PackageOrProject = 1,
    }

    internal sealed class UnityBindingAssemblyEntry
    {
        internal UnityBindingAssemblyEntry(
            string name,
            UnityBindingAssemblyCategory category,
            int supportedTypeCount,
            bool isAsmdef,
            string sourceHint)
        {
            Name = name;
            Category = category;
            SupportedTypeCount = supportedTypeCount;
            IsAsmdef = isAsmdef;
            SourceHint = sourceHint;
        }

        internal string Name { get; }
        internal UnityBindingAssemblyCategory Category { get; }
        internal int SupportedTypeCount { get; }
        internal bool IsAsmdef { get; }
        internal string SourceHint { get; }
    }

    /// Discovers all runtime assemblies in the current Unity project that can be bound into
    /// `RilsGeneratedBindings` (both built-in `UnityEngine.*Module` DLLs and Player `.asmdef`
    /// package/project assemblies).
    internal static class UnityBindingAssemblyCatalog
    {
        private static readonly HashSet<string> ExcludedEngineModules = new HashSet<string>(StringComparer.Ordinal)
        {
            "UnityEngine.SharedInternalsModule",
            "UnityEngine.HotReloadModule",
            "UnityEngine.RuntimeInitializeOnLoadManagerInitializerModule",
            "UnityEngine.UnityTestProtocolModule",
        };

        private static readonly HashSet<string> ExcludedPlayerAssemblies = new HashSet<string>(StringComparer.Ordinal)
        {
            "Assembly-CSharp",
            "Assembly-CSharp-firstpass",
            "Rils.CSharp",
            "RilsForUnity.Runtime",
            "RilsForUnity.Editor",
            "RilsForUnity.Tests.Editor",
            "RilsGeneratedBindings",
            "UnityEngine.TestRunner",
            "UnityEditor.TestRunner",
        };

        private static IReadOnlyList<UnityBindingAssemblyEntry>? _cachedEntries;

        internal static IReadOnlyList<UnityBindingAssemblyEntry> GetAvailableAssemblies(bool forceRefresh = false)
        {
            if (!forceRefresh && _cachedEntries != null)
            {
                return _cachedEntries;
            }

            _cachedEntries = DiscoverAvailableAssemblies();
            return _cachedEntries;
        }

        internal static void InvalidateCache() => _cachedEntries = null;

        internal static bool IsAsmdefAssembly(string assemblyName)
        {
            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                return false;
            }
            try
            {
                string asmdefPath = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assemblyName);
                return !string.IsNullOrEmpty(asmdefPath);
            }
            catch
            {
                return false;
            }
        }

        private static IReadOnlyList<UnityBindingAssemblyEntry> DiscoverAvailableAssemblies()
        {
            var loadedByName = new Dictionary<string, System.Reflection.Assembly>(StringComparer.Ordinal);
            foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic) continue;
                string? name = assembly.GetName().Name;
                if (string.IsNullOrEmpty(name)) continue;
                if (!loadedByName.ContainsKey(name))
                {
                    loadedByName.Add(name, assembly);
                }
            }

            var discovered = new List<UnityBindingAssemblyEntry>();
            var seenNames = new HashSet<string>(StringComparer.Ordinal);

            // 1. Built-in Unity Engine runtime modules (`UnityEngine.*Module`).
            foreach (KeyValuePair<string, System.Reflection.Assembly> pair in loadedByName)
            {
                string name = pair.Key;
                if (!name.StartsWith("UnityEngine.", StringComparison.Ordinal)
                    || !name.EndsWith("Module", StringComparison.Ordinal)
                    || ExcludedEngineModules.Contains(name))
                {
                    continue;
                }

                int typeCount = UnityApiBindingScanner.CountSupportedTypes(pair.Value);
                if (typeCount <= 0 && !string.Equals(name, "UnityEngine.CoreModule", StringComparison.Ordinal))
                {
                    continue;
                }

                seenNames.Add(name);
                discovered.Add(new UnityBindingAssemblyEntry(
                    name,
                    UnityBindingAssemblyCategory.UnityEngineModule,
                    typeCount,
                    isAsmdef: false,
                    sourceHint: "Built-in Unity Engine Module"));
            }

            // 2. Runtime Player `.asmdef` assemblies (UPM packages such as UnityEngine.UI,
            //    Unity.TextMeshPro, Unity.Timeline, plus user runtime `.asmdef` assemblies).
            CompilerAssembly[] playerAssemblies;
            try
            {
                playerAssemblies = CompilationPipeline.GetAssemblies(AssembliesType.Player);
            }
            catch
            {
                playerAssemblies = Array.Empty<CompilerAssembly>();
            }

            foreach (CompilerAssembly compiled in playerAssemblies)
            {
                string name = compiled?.name ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name)
                    || seenNames.Contains(name)
                    || ExcludedPlayerAssemblies.Contains(name)
                    || name.StartsWith("UnityEditor.", StringComparison.Ordinal))
                {
                    continue;
                }

                string asmdefPath = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(name);
                if (string.IsNullOrEmpty(asmdefPath))
                {
                    continue;
                }

                if (!loadedByName.TryGetValue(name, out System.Reflection.Assembly? loaded))
                {
                    continue;
                }

                int typeCount = UnityApiBindingScanner.CountSupportedTypes(loaded);
                if (typeCount <= 0)
                {
                    continue;
                }

                seenNames.Add(name);
                discovered.Add(new UnityBindingAssemblyEntry(
                    name,
                    UnityBindingAssemblyCategory.PackageOrProject,
                    typeCount,
                    isAsmdef: true,
                    sourceHint: asmdefPath.Replace('\\', '/')));
            }

            return discovered
                .OrderBy(entry => entry.Category)
                .ThenBy(entry => string.Equals(entry.Name, "UnityEngine.CoreModule", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
