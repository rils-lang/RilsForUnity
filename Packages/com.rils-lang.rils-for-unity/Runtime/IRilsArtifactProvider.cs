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

    /// Default Player artifact loader reading per-crate `.rilsbc` files and the single
    /// shared `host.rilshm` from `StreamingAssets/RilsBuild/`.
    internal sealed class StreamingAssetsRilsArtifactProvider : IRilsArtifactProvider
    {
        internal const string BuildFolderName = "RilsBuild";
        internal const string HostManifestFileName = "host.rilshm";

        public byte[]? TryLoadBytecode(string artifactKey)
        {
            if (string.IsNullOrWhiteSpace(artifactKey)) return null;
            string path = Path.Combine(Application.streamingAssetsPath, BuildFolderName, artifactKey);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        public byte[]? TryLoadHostManifest()
        {
            string path = Path.Combine(Application.streamingAssetsPath, BuildFolderName, HostManifestFileName);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
    }
}
