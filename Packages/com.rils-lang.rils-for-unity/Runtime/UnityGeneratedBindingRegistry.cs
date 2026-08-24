#nullable enable
using System;
using System.Collections.Generic;
using Rils.CSharp;

namespace RilsForUnity
{
    /// Registration bridge used by project-local generated binding assemblies.
    public static class UnityGeneratedBindingRegistry
    {
        private sealed class Catalog
        {
            internal Catalog(
                Action<RilsHostRegistry, UnityObjectHandleTable> register,
                Action<RilsHostRegistry> allowCapabilities,
                Func<string, RilsValue, RilsHostFormatSpec, UnityObjectHandleTable, string?> format,
                Func<byte[]>? buildManifest)
            {
                Register = register;
                AllowCapabilities = allowCapabilities;
                Format = format;
                BuildManifest = buildManifest;
            }

            internal Action<RilsHostRegistry, UnityObjectHandleTable> Register { get; }
            internal Action<RilsHostRegistry> AllowCapabilities { get; }
            internal Func<string, RilsValue, RilsHostFormatSpec, UnityObjectHandleTable, string?> Format { get; }
            internal Func<byte[]>? BuildManifest { get; }
        }

        internal sealed class ManifestSnapshot
        {
            internal ManifestSnapshot(string id, byte[] bytes)
            {
                Id = id;
                Bytes = bytes;
            }

            internal string Id { get; }
            internal byte[] Bytes { get; }
        }

        private static readonly SortedDictionary<string, Catalog> Catalogs =
            new SortedDictionary<string, Catalog>(StringComparer.Ordinal);

        public static void Install(
            string id,
            Action<RilsHostRegistry, UnityObjectHandleTable> register,
            Action<RilsHostRegistry> allowCapabilities)
        {
            Install(id, register, allowCapabilities, (_, _, _, _) => null, null);
        }

        public static void Install(
            string id,
            Action<RilsHostRegistry, UnityObjectHandleTable> register,
            Action<RilsHostRegistry> allowCapabilities,
            Func<string, RilsValue, RilsHostFormatSpec, UnityObjectHandleTable, string?> format)
        {
            Install(id, register, allowCapabilities, format, null);
        }

        /// Installs a generated project-local catalog whose declarations can also be exported
        /// automatically for the Rils compiler and Analyzer.
        public static void InstallWithManifest(
            string id,
            Action<RilsHostRegistry, UnityObjectHandleTable> register,
            Action<RilsHostRegistry> allowCapabilities,
            Func<byte[]> buildManifest)
        {
            if (buildManifest == null) throw new ArgumentNullException(nameof(buildManifest));
            Install(id, register, allowCapabilities, (_, _, _, _) => null, buildManifest);
        }

        private static void Install(
            string id,
            Action<RilsHostRegistry, UnityObjectHandleTable> register,
            Action<RilsHostRegistry> allowCapabilities,
            Func<string, RilsValue, RilsHostFormatSpec, UnityObjectHandleTable, string?> format,
            Func<byte[]>? buildManifest)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("Generated binding catalog ID cannot be empty.", nameof(id));
            if (register == null) throw new ArgumentNullException(nameof(register));
            if (allowCapabilities == null) throw new ArgumentNullException(nameof(allowCapabilities));
            if (format == null) throw new ArgumentNullException(nameof(format));
            Catalogs[id] = new Catalog(register, allowCapabilities, format, buildManifest);
        }

        public static bool RegisterAll(
            RilsHostRegistry registry,
            UnityObjectHandleTable handles)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            if (handles == null) throw new ArgumentNullException(nameof(handles));
            if (Catalogs.Count == 0) return false;
            foreach (Catalog catalog in Catalogs.Values)
            {
                catalog.Register(registry, handles);
                catalog.AllowCapabilities(registry);
            }
            return true;
        }

        internal static void AllowInstalledCapabilities(RilsHostRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            foreach (Catalog catalog in Catalogs.Values) catalog.AllowCapabilities(registry);
        }

        internal static IReadOnlyList<ManifestSnapshot> GetManifestSnapshots()
        {
            var snapshots = new List<ManifestSnapshot>();
            foreach (KeyValuePair<string, Catalog> pair in Catalogs)
            {
                if (pair.Value.BuildManifest == null) continue;
                byte[] bytes = pair.Value.BuildManifest();
                snapshots.Add(new ManifestSnapshot(pair.Key, (byte[])bytes.Clone()));
            }
            return snapshots;
        }

        public static string? TryFormat(
            string logicalType,
            RilsValue value,
            RilsHostFormatSpec spec,
            UnityObjectHandleTable handles)
        {
            foreach (Catalog catalog in Catalogs.Values)
            {
                string? formatted = catalog.Format(logicalType, value, spec, handles);
                if (formatted != null) return formatted;
            }
            return null;
        }
    }
}
