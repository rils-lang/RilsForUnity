# RilsForUnity project tools

This directory is the documented home for project automation. Every supported tool entry point
must be listed here. When a tool is added, removed, renamed, or its command-line usage changes,
update this README in the same change.

## Available tools

Windows users can double-click:

- `OpenProject.bat` to locate Unity `2022.3.62f3`, open this project, and start the Unity Skills HTTP service.
- `CloseProject.bat` to ask the matching Unity Editor instance to close normally.

The first launch checks the default Unity Hub installation directories. If no matching editor is
found, a file picker asks for `Unity.exe`. The selected path is stored in
`Tools/.local/config.json`; this local file is ignored by Git.

The Python entry point is also available directly:

```powershell
python Tools/rils_for_unity.py open
python Tools/rils_for_unity.py close
python Tools/rils_for_unity.py bindings
python Tools/rils_for_unity.py bindings --check
python Tools/rils_for_unity.py roslyn
python Tools/rils_for_unity.py roslyn --check
```

Use `open --unity D:\path\to\Unity.exe` to replace the saved path. The selected editor version must
start with `2022.3.62f3`; Unity China builds such as `2022.3.62f3c1` are supported.

Closing uses the running Skills service first and falls back to sending `WM_CLOSE` to the Unity
window for this project. Unity can still show its normal confirmation dialog for unsaved changes.

`bindings` requires the project and Skills service to be open. It invokes the package generator
against the assemblies configured in `ProjectSettings/RilsSettings.asset` (`Edit -> Project Settings -> Rils`,
falling back to legacy root `rils.toml` if present), writes Manifest fragments to `.rils/manifest/unity/`,
and writes direct C# handlers to `Assets/RilsGenerated/Bindings/`. `--check` fails when either local
output is stale. Before writing C# output, the generator creates `Assets/RilsGenerated/.gitignore`
to ignore the configured binding subdirectory, so generated sources and their `.meta` files stay out
of version control. The diagnostic report and command status stay under ignored `.rils/generated/`.

`roslyn` restores, builds, and runs the tests under `Roslyn/`, then copies the deterministic
`RilsForUnity.SourceGenerator.dll` into the Unity package. The packaged DLL is a committed UPM
artifact labelled `RoslynAnalyzer`; its `Microsoft.CodeAnalysis` dependencies are supplied by Unity
2022.3 and are not copied into the package. `--check` rebuilds and fails when the packaged DLL is
missing or stale. Local `bin/` and `obj/` directories remain ignored.

## Maintenance

- Implement reusable behavior in Python; keep `.bat` files as thin user-facing wrappers.
- Store machine-specific settings and other local state under `Tools/.local/`. This directory is
  ignored by Git. Locally built preview toolchain executables (`rils.exe`, `rils-analyzer.exe`)
  and packaged VS Code extensions (`*.vsix`) can also be staged under `Tools/.local/rils-bin/`
  without overwriting a globally installed `rils` toolchain.
- Do not commit `__pycache__`, `.rils` output, locally selected Unity paths, or generated C# handlers
  under `Assets/RilsGenerated`. Verify local binding output with `bindings --check`.
- Document each new tool here, including its purpose, invocation, prerequisites, and any generated
  or cached files.
