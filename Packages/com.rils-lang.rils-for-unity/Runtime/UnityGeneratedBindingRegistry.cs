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
                Func<string, RilsValue, RilsHostFormatSpec, UnityObjectHandleTable, string?> format)
            {
                Register = register;
                AllowCapabilities = allowCapabilities;
                Format = format;
            }

            internal Action<RilsHostRegistry, UnityObjectHandleTable> Register { get; }
            internal Action<RilsHostRegistry> AllowCapabilities { get; }
            internal Func<string, RilsValue, RilsHostFormatSpec, UnityObjectHandleTable, string?> Format { get; }
        }

        private static readonly SortedDictionary<string, Catalog> Catalogs =
            new SortedDictionary<string, Catalog>(StringComparer.Ordinal);

        public static void Install(
            string id,
            Action<RilsHostRegistry, UnityObjectHandleTable> register,
            Action<RilsHostRegistry> allowCapabilities)
        {
            Install(id, register, allowCapabilities, (_, _, _, _) => null);
        }

        public static void Install(
            string id,
            Action<RilsHostRegistry, UnityObjectHandleTable> register,
            Action<RilsHostRegistry> allowCapabilities,
            Func<string, RilsValue, RilsHostFormatSpec, UnityObjectHandleTable, string?> format)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("Generated binding catalog ID cannot be empty.", nameof(id));
            if (register == null) throw new ArgumentNullException(nameof(register));
            if (allowCapabilities == null) throw new ArgumentNullException(nameof(allowCapabilities));
            if (format == null) throw new ArgumentNullException(nameof(format));
            Catalogs[id] = new Catalog(register, allowCapabilities, format);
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
