#nullable enable
using System;
using System.IO;
using UnityEngine;

namespace Rils.Unity
{
    /// Pluggable bytecode & shared host-manifest provider for `RilsUnityRuntime`.
    /// Override `RilsUnityRuntime.CustomArtifactProvider` to load per-crate `.rilsbc`
    /// patches from Addressables, `Application.persistentDataPath`, or a custom asset server.
    public interface IRilsArtifactProvider
    {
        byte[]? TryLoadBytecode(string artifactKey);

        byte[]? TryLoadHostManifest();
    }

    /// Default Player artifact loader reading from the deduplicated `rils_bundle.rilspak`
    /// archive under `StreamingAssets/RilsBuild/` (when present), falling back seamlessly to
    /// loose per-crate `.rilsbc` and `host.rilshm` files.
    internal sealed class StreamingAssetsRilsArtifactProvider : IRilsArtifactProvider
    {
        internal const string BuildFolderName = "RilsBuild";
        internal const string HostManifestFileName = "host.rilshm";

        private RilsArtifactArchiveReader? _archive;
        private bool _archiveChecked;

        public byte[]? TryLoadBytecode(string artifactKey)
        {
            if (string.IsNullOrWhiteSpace(artifactKey)) return null;
            RilsArtifactArchiveReader? archive = GetOrOpenArchive();
            if (archive != null)
            {
                byte[]? packed = archive.TryReadEntry(artifactKey);
                if (packed != null) return packed;
            }
            string path = Path.Combine(Application.streamingAssetsPath, BuildFolderName, artifactKey);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        public byte[]? TryLoadHostManifest()
        {
            RilsArtifactArchiveReader? archive = GetOrOpenArchive();
            if (archive != null)
            {
                byte[]? packed = archive.TryReadEntry(HostManifestFileName);
                if (packed != null) return packed;
            }
            string path = Path.Combine(Application.streamingAssetsPath, BuildFolderName, HostManifestFileName);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        internal void ResetArchiveCache()
        {
            _archive = null;
            _archiveChecked = false;
        }

        private RilsArtifactArchiveReader? GetOrOpenArchive()
        {
            if (_archiveChecked) return _archive;
            _archiveChecked = true;
            string archivePath = Path.Combine(
                Application.streamingAssetsPath,
                BuildFolderName,
                RilsArtifactArchive.DefaultFileName);
            if (File.Exists(archivePath))
            {
                _archive = new RilsArtifactArchiveReader(archivePath);
            }
            return _archive;
        }
    }
}
