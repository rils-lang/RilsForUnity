#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Rils.Unity
{
    /// Lightweight Unity asset representation of a Rils crate (`rils.toml`), analogous to `.asmdef`.
    /// Stores crate metadata and its build artifact key only; compiled `.rilsbc` bytecode is
    /// produced incrementally into `Library/RilsBuild/` (Editor) or `StreamingAssets/RilsBuild/` (Player),
    /// and pure library crates without `RilsBehaviour` entries emit no runtime bytecode.
    public sealed class RilsProjectAsset : ScriptableObject
    {
        [SerializeField]
        private string _projectName = string.Empty;

        [SerializeField]
        private string _manifestAssetPath = string.Empty;

        [SerializeField]
        private string _entrySourcePath = string.Empty;

        [SerializeField]
        private string _artifactKey = string.Empty;

        [SerializeField]
        private bool _hasEntries;

        [SerializeField]
        private string[] _sourceDirectories = Array.Empty<string>();

        [SerializeField]
        private string[] _dependencyAssetPaths = Array.Empty<string>();

        public string ProjectName => _projectName;

        public string ManifestAssetPath => _manifestAssetPath;

        public string EntrySourcePath => _entrySourcePath;

        public string ArtifactKey => _artifactKey;

        /// True when this crate defines at least one `RilsBehaviour` entry and produces a runtime `.rilsbc`.
        /// Pure library crates (`false`) are compiled only as dependencies of entry crates.
        public bool HasEntries => _hasEntries;

        public IReadOnlyList<string> SourceDirectories => _sourceDirectories;

        public IReadOnlyList<string> DependencyAssetPaths => _dependencyAssetPaths;

        internal void Initialize(
            string projectName,
            string manifestAssetPath,
            string entrySourcePath,
            string artifactKey,
            bool hasEntries,
            IEnumerable<string> sourceDirectories,
            IEnumerable<string> dependencyAssetPaths)
        {
            _projectName = projectName ?? string.Empty;
            _manifestAssetPath = manifestAssetPath ?? string.Empty;
            _entrySourcePath = entrySourcePath ?? string.Empty;
            _artifactKey = artifactKey ?? string.Empty;
            _hasEntries = hasEntries;
            _sourceDirectories = sourceDirectories != null
                ? sourceDirectories.ToArray()
                : Array.Empty<string>();
            _dependencyAssetPaths = dependencyAssetPaths != null
                ? dependencyAssetPaths.ToArray()
                : Array.Empty<string>();
        }
    }
}
