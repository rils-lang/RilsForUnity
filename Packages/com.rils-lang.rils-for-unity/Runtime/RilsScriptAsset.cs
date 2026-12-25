#nullable enable
using System;
using UnityEngine;

namespace Rils.Unity
{
    /// Lightweight imported representation of one `.rils` source file.
    /// Source files owned by a `rils.toml` crate reference their owning manifest and emit no
    /// standalone artifact; standalone scripts build incrementally to `Library/RilsBuild/`.
    public sealed class RilsScriptAsset : ScriptableObject
    {
        [SerializeField]
        private string _sourceName = string.Empty;

        [SerializeField]
        private string _artifactKey = string.Empty;

        [SerializeField]
        private string _owningCrateManifestPath = string.Empty;

        [SerializeField]
        private bool _hasEntries;

        public string SourceName => _sourceName;

        public string ArtifactKey => _artifactKey;

        public string OwningCrateManifestPath => _owningCrateManifestPath;

        public bool IsCrateOwned => !string.IsNullOrEmpty(_owningCrateManifestPath);

        public bool HasEntries => _hasEntries;

        internal void Initialize(
            string sourceName,
            string artifactKey,
            string owningCrateManifestPath,
            bool hasEntries)
        {
            _sourceName = sourceName ?? throw new ArgumentNullException(nameof(sourceName));
            _artifactKey = artifactKey ?? string.Empty;
            _owningCrateManifestPath = owningCrateManifestPath ?? string.Empty;
            _hasEntries = hasEntries;
        }
    }
}
