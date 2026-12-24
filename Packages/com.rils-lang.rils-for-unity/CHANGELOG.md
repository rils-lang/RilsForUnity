# Changelog

## [0.1.0] - Unreleased

- Upgraded embedded `Rils.CSharp` and `rils_capi.dll` to Rils `v0.5.0` (C ABI v8, `.rilsbc` v9,
  `.rilshm` Host Manifest v5, reusable `LinkedBytecode`/`VmInstance` execution, and `&str` support).
- Migrated Unity binding manifests, Roslyn local manifests, and `RilsScriptImporter` from `.rilhm`
  to `.rilshm` (cleaning up legacy `.rilhm` files during regeneration/synchronization), enabled
  incremental compilation caching under `.rils/cache`, and routed `eprint!`/`eprintln!` to
  `Debug.LogError`.
- Updated the `rils_for_unity` package library (`Runtime/Rils/`) for Rils `0.5.0` explicit module
  trees (`src` config, `src/lib.rils`, `prelude.rils` re-export, and `rils_for_unity::` external
  dependency paths).
- Generated Unity roots now receive an automatic local `.gitignore` for their binding subdirectory;
  generated sources, asmdefs, and Unity metadata no longer need to participate in version control.
- Updated the bundled native compiler so standard macros such as `assert!`, `print!`, and
  `println!` remain available when Unity imports a different entry file from the same Rils project.
- Added an attribute-driven Roslyn incremental generator for project-local static C# modules. It
  emits direct handlers during normal Unity compilation and automatically synchronizes local Host
  Manifest fragments after assembly reloads, removing the manual regeneration step for frequently
  changing project APIs. The initial transport surface covers primitive scalar parameters and
  returns.
- Routed Rils `print!` and `println!` output through the C ABI v6 managed callback into the Unity
  Console. Adjacent `print!` fragments are buffered until a line boundary and logs retain their
  `RilsBehaviour` context. Editor compilation and Player execution enable all host-backed Rils
  standard-library capabilities before freezing the host registry. Generated bindings also decode
  inline values and object handles before formatting, so values such as `Vector3` use Unity's
  managed `ToString()` representation instead of a logical-type placeholder.
- Removed the parallel hand-written UnityEngine binding catalog. Editor manifests and Player handlers
  now use the assembly-generated catalog exclusively; generation also removes obsolete
  `.rils/manifest/unity-engine` fragments and reimports Rils assets.
- Generated bindings now expose CLR static classes and Unity classes whose declared public API is
  entirely static as Rils modules, including APIs such as `unity_engine::application::is_playing()`.
- Upgraded generated host fragments to Host Manifest v4 and the bundled facade to C ABI version 5;
  distinct mapped overload signatures now keep the same Rils member name.
  Added fixed-layout inline transport for `Vector2`, `Vector3`, `Quaternion`, and `Color`; Transform
  vector properties now use logical `Vector3` values instead of flattened setter arguments.
- Added `unity_engine::Vector2`, `Vector3`, `Quaternion`, and `Color` modules with constructors,
  component access, and common vector properties.
- Rils scripts can now use associated Unity value functions through `use unity_engine::*;`, for
  example `Vector3::new(...)`, without spelling the full host path.
- Added assembly-driven Unity API discovery from `[unity.bindings].assemblies` in `rils.toml`.
  Namespaces and CLR type categories are mapped automatically, eligible structs receive canonical
  field layouts, and unsupported signatures or mapped overload collisions are written to a generated report.
- Added deterministic generation of `.rils/manifest/unity/*.rilhm` and project-local direct C# handlers
  under `Assets/RilsGenerated/Bindings`, including an automatic Player registration bridge and `--check`.
- Extended the checked-in `Lifecycle.rils` Play Mode scenario with script-side assertions for all
  inline value layouts and a restoring Transform `Vector3` round trip.
- Expanded the shared `unity_engine` Binding Catalog with `Behaviour` / `MonoBehaviour` host types,
  GameObject hierarchy and layer/static state, Component Transform lookup, scalar world/local
  Transform accessors, and scaled/unscaled Time controls. Editor manifests and Player handlers
  continue to consume the same descriptors.
- Upgraded generated Unity host fragments to Host Manifest v2 and the bundled native facade to
  C ABI version 4. The binding catalog now declares `Object`, `Component`, `GameObject`, and
  `Transform` as named host types with Unity inheritance while retaining `HostHandle` transport.
- Rils scripts and Analyzer completion can use inherited Unity object receiver methods without
  erasing every logical object type to `HostHandle`.
- `RilsBehaviour` lifecycle methods now receive a logical `unity_engine::GameObject`; the C# trait
  call bridge supplies its nominal type while retaining session-bound `HostHandle` transport.
- Replaced the prototype Unity host registration list with a shared Binding IR. The Editor now
  generates independent `unity_engine` manifest fragments from immutable descriptors, while the
  Player binds the same stable IDs to direct C# handlers. Added the initial `unity_engine::time` API.
- `RilsBehaviour` now requires `Default`; generated behaviour scripts derive it automatically, and imports reject entry types that do not satisfy the constraint.
- Entry assets are now discovered from verified bytecode trait metadata. Runtime components construct the selected entry with `Default::default()` and dispatch lifecycle calls to one persistent opaque Rils value instead of calling same-named module functions.
- Project imports now filter trait entries by their declaring source file, so each `.rils` main asset owns only its own `RilsBehaviour` sub-assets.
- Entry sub-assets now display only their unqualified type name while retaining the complete entry ID for runtime lookup and stable asset identity.
- Replaced the public bytecode asset model with a `RilsScriptAsset` main asset and one
  `RilsEntryAsset` sub-asset per detected `RilsBehaviour` implementation.
- Added `.rilslib` importing as `RilsLibraryAsset` while keeping source packages as the default
  development dependency workflow.
- Unity host manifest startup validation now atomically regenerates missing, damaged, or outdated
  built-in manifests and reimports `.rils` assets without requiring a manual menu action.
- Library prelude sources now import as `RilsScriptAsset` main assets without duplicate prelude
  injection.
- Added `Assets/Create/Rils` commands for empty scripts and complete `RilsBehaviour` templates.
- `RilsBehaviour` templates now use unit structs and rely on the package prelude instead of emitting
  a redundant explicit trait import. Created filenames are normalized to valid Rils module
  identifiers, including duplicate-name suffixes.

- Initial embedded Unity package layout.
- Added `.rils` asset importing and bytecode assets.
- Added the C# runtime facade and Windows x86_64 native plugin hook.
- Added the M0 synchronous scalar interop bridge; the Unity project contains its validation case.
- Added the session-bound Unity object handle table used by the interop validation scene.
- Added Unity object validity and instance ID host bindings.
- Added `RilsBehaviour` asset binding with optional `awake`, `start`, `update`, and `on_destroy` callbacks.
- Added generated `.rils/manifest/` Unity manifest workflow and embedded merged manifest data in bytecode assets.
- Added Addressables runtime loading support.
