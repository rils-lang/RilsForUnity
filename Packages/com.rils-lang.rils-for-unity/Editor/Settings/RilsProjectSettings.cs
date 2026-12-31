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

    internal enum RilsBindingEmissionMode
    {
        Full = 0,
        DemandDriven = 1,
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
        private bool _autoCompileInEditMode = true;

        [SerializeField]
        private bool _blockPlayModeOnCompileErrors = true;

        [SerializeField]
        private bool _autoHotReloadInPlayMode = true;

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

        [SerializeField]
        private RilsBindingEmissionMode _bindingEmissionMode = RilsBindingEmissionMode.Full;

        [SerializeField]
        private bool _autoSyncBindingsOnCSharpRecompile = true;

        [SerializeField]
        private bool _playerBuildTreeShakeBindings = true;

        [SerializeField]
        private bool _enableDebuggerServer = true;

        [SerializeField]
        private int _debuggerPort = RilsDapServer.DefaultPort;

        [SerializeField]
        private bool _debugDisableInlining = false;

        internal bool BuildOnPlayMode
        {
            get => _buildOnPlayMode;
            set => _buildOnPlayMode = value;
        }

        internal bool AutoCompileInEditMode
        {
            get => _autoCompileInEditMode;
            set => _autoCompileInEditMode = value;
        }

        internal bool BlockPlayModeOnCompileErrors
        {
            get => _blockPlayModeOnCompileErrors;
            set => _blockPlayModeOnCompileErrors = value;
        }

        internal bool AutoHotReloadInPlayMode
        {
            get => _autoHotReloadInPlayMode;
            set => _autoHotReloadInPlayMode = value;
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

        internal RilsBindingEmissionMode BindingEmissionMode
        {
            get => _bindingEmissionMode;
            set => _bindingEmissionMode = value;
        }

        internal bool AutoSyncBindingsOnCSharpRecompile
        {
            get => _autoSyncBindingsOnCSharpRecompile;
            set => _autoSyncBindingsOnCSharpRecompile = value;
        }

        internal bool PlayerBuildTreeShakeBindings
        {
            get => _playerBuildTreeShakeBindings;
            set => _playerBuildTreeShakeBindings = value;
        }

        internal bool EnableDebuggerServer
        {
            get => _enableDebuggerServer;
            set => _enableDebuggerServer = value;
        }

        internal int DebuggerPort
        {
            get => _debuggerPort > 0 && _debuggerPort <= 65535 ? _debuggerPort : RilsDapServer.DefaultPort;
            set => _debuggerPort = value > 0 && value <= 65535 ? value : RilsDapServer.DefaultPort;
        }

        internal bool DebugDisableInlining
        {
            get => _debugDisableInlining;
            set => _debugDisableInlining = value;
        }

        internal void ApplyDebuggerSettingsToRuntime()
        {
            RilsUnityRuntime.EnableDebuggerServer = EnableDebuggerServer;
            RilsUnityRuntime.DebuggerPort = DebuggerPort;
        }

        internal static bool ExistsOnDisk()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return File.Exists(Path.Combine(projectRoot, RelativeSettingsPath));
        }

        internal void SaveSettings()
        {
            ApplyDebuggerSettingsToRuntime();
            Save(true);
        }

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
