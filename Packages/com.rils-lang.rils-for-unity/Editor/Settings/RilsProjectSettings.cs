#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    internal enum RilsBytecodePruneSetting
    {
        None = 0,
        Library = 1,
        Executable = 2,
    }

    /// Project-wide RilsForUnity editor settings persisted in `ProjectSettings/RilsSettings.asset`.
    /// Decentralized multi-crate design: any crate with `RilsBehaviour` implementations acts as an entry;
    /// no single crate is hard-coded as a mandatory main entry.
    [FilePath("ProjectSettings/RilsSettings.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class RilsProjectSettings : ScriptableSingleton<RilsProjectSettings>
    {
        internal const string RelativeSettingsPath = "ProjectSettings/RilsSettings.asset";
        internal const string DefaultManifestDirectory = ".rils/manifest";
        internal const string DefaultCSharpOutputDirectory = "Assets/RilsGenerated/Bindings";

        [SerializeField]
        private bool _buildOnPlayMode = true;

        [SerializeField]
        private RilsBytecodePruneSetting _editorPruneMode = RilsBytecodePruneSetting.None;

        [SerializeField]
        private RilsBytecodePruneSetting _playerPruneMode = RilsBytecodePruneSetting.Executable;

        [SerializeField]
        private List<string> _bindingAssemblies = new List<string> { "UnityEngine.CoreModule" };

        [SerializeField]
        private string _manifestDirectory = DefaultManifestDirectory;

        [SerializeField]
        private string _csharpOutputDirectory = DefaultCSharpOutputDirectory;

        internal bool BuildOnPlayMode
        {
            get => _buildOnPlayMode;
            set => _buildOnPlayMode = value;
        }

        internal RilsBytecodePruneSetting EditorPruneMode
        {
            get => _editorPruneMode;
            set => _editorPruneMode = value;
        }

        internal RilsBytecodePruneSetting PlayerPruneMode
        {
            get => _playerPruneMode;
            set => _playerPruneMode = value;
        }

        internal IReadOnlyList<string> BindingAssemblies => _bindingAssemblies;

        internal string ManifestDirectory
        {
            get => string.IsNullOrWhiteSpace(_manifestDirectory) ? DefaultManifestDirectory : _manifestDirectory;
            set => _manifestDirectory = string.IsNullOrWhiteSpace(value) ? DefaultManifestDirectory : value.Trim();
        }

        internal string CSharpOutputDirectory
        {
            get => string.IsNullOrWhiteSpace(_csharpOutputDirectory) ? DefaultCSharpOutputDirectory : _csharpOutputDirectory;
            set => _csharpOutputDirectory = string.IsNullOrWhiteSpace(value) ? DefaultCSharpOutputDirectory : value.Trim();
        }

        internal static bool ExistsOnDisk()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return File.Exists(Path.Combine(projectRoot, RelativeSettingsPath));
        }

        internal void SaveSettings() => Save(true);

        internal void SetBindingConfiguration(
            IEnumerable<string> assemblies,
            string manifestDirectory,
            string csharpOutputDirectory)
        {
            _bindingAssemblies = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string assembly in assemblies)
            {
                string trimmed = assembly?.Trim() ?? string.Empty;
                if (trimmed.Length == 0 || !seen.Add(trimmed)) continue;
                _bindingAssemblies.Add(trimmed);
            }
            if (_bindingAssemblies.Count == 0)
            {
                _bindingAssemblies.Add("UnityEngine.CoreModule");
            }
            ManifestDirectory = manifestDirectory;
            CSharpOutputDirectory = csharpOutputDirectory;
            SaveSettings();
        }
    }
}
