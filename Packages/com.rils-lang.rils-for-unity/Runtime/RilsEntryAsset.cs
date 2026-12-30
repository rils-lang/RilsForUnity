#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Rils.Unity
{
    [Flags]
    public enum RilsLifecycleFlags
    {
        None = 0,
        Awake = 1 << 0,
        Start = 1 << 1,
        Update = 1 << 2,
        OnDestroy = 1 << 3,
        OnEnable = 1 << 4,
        OnDisable = 1 << 5,
        FixedUpdate = 1 << 6,
        LateUpdate = 1 << 7,
        PhysicsEvents = 1 << 8,
        All = Awake | OnEnable | Start | Update | FixedUpdate | LateUpdate | OnDisable | OnDestroy,
    }

    /// A selectable `RilsBehaviour` implementation exposed as a sub-asset of either
    /// a `RilsProjectAsset` (`rils.toml` crate) or a standalone `RilsScriptAsset` (`.rils`).
    public sealed class RilsEntryAsset : ScriptableObject
    {
        [SerializeField]
        private RilsProjectAsset? _project;

        [SerializeField]
        private RilsScriptAsset? _script;

        [SerializeField]
        private string _entryId = string.Empty;

        [SerializeField, HideInInspector]
        private RilsLifecycleFlags _lifecycleFlags;

        [SerializeField, HideInInspector]
        private RilsLibraryAsset[] _libraries = Array.Empty<RilsLibraryAsset>();

        [SerializeField, HideInInspector]
        private RilsSerializedFieldSchema[] _serializedFields = Array.Empty<RilsSerializedFieldSchema>();

        [SerializeField, HideInInspector]
        private RilsSerializedStructSchema[] _nestedStructs = Array.Empty<RilsSerializedStructSchema>();

        [SerializeField, HideInInspector]
        private RilsSerializedEnumSchema[] _nestedEnums = Array.Empty<RilsSerializedEnumSchema>();

        [SerializeField, HideInInspector]
        private string[] _missingDefaultTypes = Array.Empty<string>();

        public RilsProjectAsset? Project => _project;

        public RilsScriptAsset Script => _script != null
            ? _script
            : throw new InvalidOperationException(
                "The Rils entry is backed by a RilsProjectAsset rather than a standalone RilsScriptAsset.");

        /// Stable asset key identifying the compiled `.rilsbc` module that owns this entry.
        public UnityEngine.Object ProgramAsset
        {
            get
            {
                if (_project != null) return _project;
                if (_script != null) return _script;
                throw new InvalidOperationException("The Rils entry has neither a project asset nor a script asset.");
            }
        }

        public string EntryId => _entryId;

        /// Crate-qualified canonical type name (e.g. `combat::Health`) used to match
        /// cross-crate `core::script::type_name::<T>()` lookups unambiguously.
        public string CanonicalTypeName =>
            _project != null && !string.IsNullOrEmpty(_project.ProjectName)
                ? $"{_project.ProjectName}::{_entryId}"
                : _entryId;

        /// Returns `true` if this entry matches a Rils `core::script::type_name::<T>()` string
        /// (either crate-qualified `crate::Type` for cross-crate lookups or unqualified `Type`
        /// for same-crate / standalone script lookups).
        public bool MatchesTypeName(string typeName)
        {
            if (string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(_entryId))
            {
                return false;
            }
            if (string.Equals(CanonicalTypeName, typeName, StringComparison.Ordinal))
            {
                return true;
            }
            if (typeName.IndexOf("::", StringComparison.Ordinal) >= 0)
            {
                // Qualified lookup (e.g. `combat::Health` or `combat::sub::Health`):
                // only match same-crate qualified `_entryId` or matching crate prefix.
                return string.Equals(_entryId, typeName, StringComparison.Ordinal);
            }
            return string.Equals(_entryId, typeName, StringComparison.Ordinal);
        }

        public string SourceName =>
            _project != null ? _project.EntrySourcePath : Script.SourceName;

        public string ArtifactKey =>
            _project != null ? _project.ArtifactKey : Script.ArtifactKey;

        public bool IsProjectBacked => _project != null;

        public RilsLifecycleFlags LifecycleFlags => _lifecycleFlags;

        public IReadOnlyList<RilsLibraryAsset> Libraries => _libraries;

        public IReadOnlyList<RilsSerializedFieldSchema> SerializedFields => _serializedFields;

        public IReadOnlyList<RilsSerializedStructSchema> NestedStructs => _nestedStructs;

        public IReadOnlyList<RilsSerializedEnumSchema> NestedEnums => _nestedEnums;

        public IReadOnlyList<string> MissingDefaultTypes => _missingDefaultTypes;

        public RilsSerializedStructSchema? FindNestedStruct(string typeName)
        {
            if (string.IsNullOrEmpty(typeName) || _nestedStructs == null) return null;
            for (int i = 0; i < _nestedStructs.Length; i++)
            {
                if (string.Equals(_nestedStructs[i].TypeName, typeName, StringComparison.Ordinal))
                {
                    return _nestedStructs[i];
                }
            }
            string shortName = ShortTypeName(typeName);
            for (int i = 0; i < _nestedStructs.Length; i++)
            {
                if (string.Equals(_nestedStructs[i].ShortName, shortName, StringComparison.Ordinal))
                {
                    return _nestedStructs[i];
                }
            }
            return null;
        }

        public RilsSerializedEnumSchema? FindNestedEnum(string typeName)
        {
            if (string.IsNullOrEmpty(typeName) || _nestedEnums == null) return null;
            for (int i = 0; i < _nestedEnums.Length; i++)
            {
                if (string.Equals(_nestedEnums[i].TypeName, typeName, StringComparison.Ordinal))
                {
                    return _nestedEnums[i];
                }
            }
            string shortName = ShortTypeName(typeName);
            for (int i = 0; i < _nestedEnums.Length; i++)
            {
                if (string.Equals(_nestedEnums[i].ShortName, shortName, StringComparison.Ordinal))
                {
                    return _nestedEnums[i];
                }
            }
            return null;
        }

        private static string ShortTypeName(string typeName)
        {
            int idx = typeName.LastIndexOf("::", StringComparison.Ordinal);
            return idx >= 0 && idx + 2 < typeName.Length ? typeName.Substring(idx + 2) : typeName;
        }

        public byte[] GetBytecode() => RilsUnityRuntime.LoadBytecode(this);

        public byte[] GetHostManifest() => RilsUnityRuntime.LoadSharedHostManifest();

        internal void Initialize(
            RilsScriptAsset script,
            string entryId,
            RilsLifecycleFlags lifecycleFlags,
            IReadOnlyList<RilsLibraryAsset>? libraries = null,
            IReadOnlyList<RilsSerializedFieldSchema>? serializedFields = null,
            IReadOnlyList<RilsSerializedStructSchema>? nestedStructs = null,
            IReadOnlyList<RilsSerializedEnumSchema>? nestedEnums = null,
            IReadOnlyList<string>? missingDefaultTypes = null)
        {
            _project = null;
            _script = script != null ? script : throw new ArgumentNullException(nameof(script));
            _entryId = !string.IsNullOrWhiteSpace(entryId)
                ? entryId
                : throw new ArgumentException("Entry ID cannot be empty.", nameof(entryId));
            _lifecycleFlags = lifecycleFlags;
            _libraries = libraries != null ? libraries.ToArray() : Array.Empty<RilsLibraryAsset>();
            _serializedFields = serializedFields != null
                ? serializedFields.ToArray()
                : Array.Empty<RilsSerializedFieldSchema>();
            _nestedStructs = nestedStructs != null
                ? nestedStructs.ToArray()
                : Array.Empty<RilsSerializedStructSchema>();
            _nestedEnums = nestedEnums != null
                ? nestedEnums.ToArray()
                : Array.Empty<RilsSerializedEnumSchema>();
            _missingDefaultTypes = missingDefaultTypes != null
                ? missingDefaultTypes.ToArray()
                : Array.Empty<string>();
        }

        internal void Initialize(
            RilsProjectAsset project,
            string entryId,
            RilsLifecycleFlags lifecycleFlags,
            IReadOnlyList<RilsLibraryAsset>? libraries = null,
            IReadOnlyList<RilsSerializedFieldSchema>? serializedFields = null,
            IReadOnlyList<RilsSerializedStructSchema>? nestedStructs = null,
            IReadOnlyList<RilsSerializedEnumSchema>? nestedEnums = null,
            IReadOnlyList<string>? missingDefaultTypes = null)
        {
            _project = project != null ? project : throw new ArgumentNullException(nameof(project));
            _script = null;
            _entryId = !string.IsNullOrWhiteSpace(entryId)
                ? entryId
                : throw new ArgumentException("Entry ID cannot be empty.", nameof(entryId));
            _lifecycleFlags = lifecycleFlags;
            _libraries = libraries != null ? libraries.ToArray() : Array.Empty<RilsLibraryAsset>();
            _serializedFields = serializedFields != null
                ? serializedFields.ToArray()
                : Array.Empty<RilsSerializedFieldSchema>();
            _nestedStructs = nestedStructs != null
                ? nestedStructs.ToArray()
                : Array.Empty<RilsSerializedStructSchema>();
            _nestedEnums = nestedEnums != null
                ? nestedEnums.ToArray()
                : Array.Empty<RilsSerializedEnumSchema>();
            _missingDefaultTypes = missingDefaultTypes != null
                ? missingDefaultTypes.ToArray()
                : Array.Empty<string>();
        }
    }
}
