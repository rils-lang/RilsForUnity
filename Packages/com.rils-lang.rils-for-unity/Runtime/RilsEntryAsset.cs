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
        All = Awake | Start | Update | OnDestroy,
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

        public string SourceName =>
            _project != null ? _project.EntrySourcePath : Script.SourceName;

        public string ArtifactKey =>
            _project != null ? _project.ArtifactKey : Script.ArtifactKey;

        public bool IsProjectBacked => _project != null;

        public RilsLifecycleFlags LifecycleFlags => _lifecycleFlags;

        public IReadOnlyList<RilsLibraryAsset> Libraries => _libraries;

        public byte[] GetBytecode() => RilsUnityRuntime.LoadBytecode(this);

        public byte[] GetHostManifest() => RilsUnityRuntime.LoadSharedHostManifest();

        internal void Initialize(
            RilsScriptAsset script,
            string entryId,
            RilsLifecycleFlags lifecycleFlags,
            IReadOnlyList<RilsLibraryAsset>? libraries = null)
        {
            _project = null;
            _script = script != null ? script : throw new ArgumentNullException(nameof(script));
            _entryId = !string.IsNullOrWhiteSpace(entryId)
                ? entryId
                : throw new ArgumentException("Entry ID cannot be empty.", nameof(entryId));
            _lifecycleFlags = lifecycleFlags;
            _libraries = libraries != null ? libraries.ToArray() : Array.Empty<RilsLibraryAsset>();
        }

        internal void Initialize(
            RilsProjectAsset project,
            string entryId,
            RilsLifecycleFlags lifecycleFlags,
            IReadOnlyList<RilsLibraryAsset>? libraries = null)
        {
            _project = project != null ? project : throw new ArgumentNullException(nameof(project));
            _script = null;
            _entryId = !string.IsNullOrWhiteSpace(entryId)
                ? entryId
                : throw new ArgumentException("Entry ID cannot be empty.", nameof(entryId));
            _lifecycleFlags = lifecycleFlags;
            _libraries = libraries != null ? libraries.ToArray() : Array.Empty<RilsLibraryAsset>();
        }
    }
}
