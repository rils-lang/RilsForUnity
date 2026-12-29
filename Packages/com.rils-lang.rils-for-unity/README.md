# Rils for Unity

This package integrates the Rils runtime with Unity 2022.3 LTS and later in the
2022.3 line. It provides:

- the host-neutral `Rils.CSharp` facade and native plugin location;
- a synchronous scalar host bridge for the first C# ↔ Rils interop prototype;
- a session-bound `UnityObjectHandleTable` for Unity-side opaque object identity;
- descriptor-backed `unity_engine` object, game object, component, behaviour, transform, and time
  host modules;
- a `ScriptedImporter` for `.rils` source assets;
- `RilsScriptAsset` for each imported source and `RilsEntryAsset` sub-assets for each detected
  `RilsBehaviour` implementation;
- `RilsLibraryAsset` importing explicitly distributed `.rilslib` artifacts;
- the `rils_for_unity` Rils library, including the `RilsBehaviour` lifecycle trait;
- `RilsBehaviour`, which runs a dragged bytecode asset from Unity lifecycle callbacks;
- Unity Console routing for Rils `print!`/`println!` (`Debug.Log`) and `eprint!`/`eprintln!` (`Debug.LogError`) output;
- persistent incremental `.rils` compilation cache under `.rils/cache/`;
- managed formatting for generated inline values and Unity object handles in formatted output;
- standard-library host capabilities enabled consistently during Editor compilation and Player execution;
- an editor command that generates Unity host manifest fragments under `.rils/manifest/`;
- pluggable bytecode and host-manifest loading via `IRilsArtifactProvider` (`RilsUnityRuntime.CustomArtifactProvider`).

The package is embedded in the `RilsForUnity` development project so changes are
available to Unity immediately. The currently supported Windows x86_64 native
runtime is bundled under `Runtime/Rils.CSharp/Internal/x86_64/`.

## Layout

`Runtime/` contains Unity runtime assets and the generated `Rils.CSharp/` facade
with its native plugin contract, and `Editor/` contains import and setup tools.

## Host interop

The interop validation scene lives in the Unity project's
`Assets/RilsTests/Interop/` directory rather than in the distributable package.
The persistent `Assets/Scenes/Interop.unity` scene contains the runner and
verifies both directions of the initial bridge, object-handle round trips, and
basic object validity/identity queries:

- C# calls a public Rils function;
- Rils calls a registered scalar C# host function.

`Assets/Scenes/Lifecycle.unity` provides the script-side value transport validation. Its imported
`Assets/RilsTests/Lifecycle/Lifecycle.rils` entry constructs `Vector2`, `Vector3`, `Quaternion`, and
`Color` values, invokes their Rils-visible methods, and round-trips a Transform local position. Enter
Play Mode with that scene open; any failed boundary assertion is reported by `RilsBehaviour` as an
execution error, and the temporary `(1.25, -2.5, 3.75)` position is visible until Play Mode exits.

Host registration must be completed before freezing the registry, and calls
must stay on the thread that created the `RilsRuntime` (the Unity main thread
in normal use). Primitive values, session-bound Unity object handles, and fixed-layout Unity values
are supported; string and collection transports remain future work.

## RilsForUnity project dependency

The package ships its Unity-specific language surface under `Runtime/Rils/`.
Add it as a path dependency in the project's `rils.toml`:

```toml
[dependencies.rils_for_unity]
path = "Packages/com.rils-lang.rils-for-unity/Runtime/Rils"
prelude = true
```

This makes the library available to the compiler and Analyzer through the
`rils_for_unity::` path. The package prelude is loaded automatically.

## Lifecycle scripts

Attach `RilsBehaviour` to a GameObject and assign one of the `RilsEntryAsset` sub-assets generated
under an imported `.rils` source. A lifecycle script implements the package-provided trait:

Create scripts from the Project window with `Assets > Create > Rils > Empty Script` or
`Assets > Create > Rils > RilsBehaviour Script`. Both commands use Unity's normal create-and-rename
flow; the behaviour template derives its Rils type name from the chosen file name.

```rils
#[derive(Default)]
pub struct PlayerBehaviour { }

impl RilsBehaviour for PlayerBehaviour {
    fn awake(&mut self, host: unity_engine::GameObject) { }
    fn start(&mut self, host: unity_engine::GameObject) { }
    fn update(&mut self, host: unity_engine::GameObject, delta_seconds: f32) { }
    fn on_destroy(&mut self, host: unity_engine::GameObject) { }
}
```

The logical `unity_engine::GameObject` value identifies the owning GameObject
for the lifetime of that runtime instance. It uses `HostHandle` transport and
becomes invalid when the component is destroyed.

The importer discovers entries from verified bytecode trait metadata rather than source text and
filters them by declaring source, so each main asset owns only the entries declared in that `.rils` file.
At runtime the selected entry is constructed through `Default::default()`, retained as one opaque
Rils value for the component lifetime, and invoked through `RilsBehaviour` trait-method identity.

Unity API declarations and Player handlers come entirely from the generated binding catalog; the
package no longer carries a second hand-written UnityEngine catalog. `UnityEngine.Object` subclasses
retain their logical inheritance and use opaque `HostHandle` transport. Eligible structs such as
`Vector2`, `Vector3`, `Quaternion`, and `Color` use explicit little-endian `fields(f32,...)` inline
payloads. Static API containers become snake_case modules such as `unity_engine::time` and
`unity_engine::application`, while object and value members remain available through their generated
logical types. String, collection, enum, constant, and general project API exports require later work.

The generated C# catalog is required in both the Editor and Player. It is local generated state:
the generator writes a `.gitignore` into the generated root directory to ignore the configured
binding subdirectory, and generated C#, asmdef, and Unity `.meta` files must not be committed.
After a fresh checkout, run the generation command before using Rils or entering Play Mode. If the
catalog is missing,
`RilsBehaviour` reports an explicit instruction to run `Rils > Generate Unity Bindings` instead of
silently falling back to a smaller API surface.

### Project-local C# bindings

Project code can expose public static methods without running the UnityEngine binding command after
each edit. Mark a static class with `RilsModule` and opt individual methods in with `RilsExport`:

```csharp
using RilsForUnity;

[RilsModule("game::math")]
public static class GameMath
{
    [RilsExport]
    public static int Add(int left, int right) => left + right;

    [RilsExport("is_positive")]
    public static bool IsPositive(float value) => value > 0.0F;
}
```

The packaged Roslyn incremental generator runs as part of the affected C# assembly compilation,
emits direct handlers into that assembly, and installs them automatically in the Editor and Player.
After an assembly reload, the Editor updates changed Host Manifest bytes under
`.rils/manifest/local/` and reimports Rils assets after the generated providers are installed. The
directory is local generated state and must not be committed.

This first project-binding slice supports `void`, `bool`, signed and unsigned 8/16/32/64-bit integers,
`float`, and `double` parameters and returns. Exported methods must be public, static, non-generic,
and cannot use `ref`, `out`, or `in`. Unsupported declarations produce `RILSUNITY001` through
`RILSUNITY004` C# compiler diagnostics. UnityEngine bindings remain on the explicit version-oriented
generation workflow described below.

Unity binding discovery is configured by assembly only in the project `rils.toml`:

```toml
[unity.bindings]
assemblies = ["UnityEngine.CoreModule"]
manifest_dir = ".rils/manifest"
csharp_output = "Assets/RilsGenerated/Bindings"
```

`Rils > Generate Unity Bindings` scans the assemblies loaded by the current Editor. CLR namespaces
become snake_case Rils module paths, `UnityEngine.Object` subclasses use `HostHandle`, and eligible
structs are classified from their public instance fields into a canonical `fields(...)` layout. CLR
static classes and classes whose declared public API is entirely static become Rils modules rather
than transportable values.
Distinct mapped overload signatures retain one Rils member name. Unsupported types and members,
`ref/out/in`, generics, payload overflows, and overloads that collapse to the same mapped parameter
signature are written to `.rils/generated/unity-bindings-report.json`. The same IR writes binary fragments to
`.rils/manifest/unity/` and direct, AOT-safe C# handlers to `Assets/RilsGenerated/Bindings/`.

Scripts can glob-import the catalog and use Unity type names directly:

```rils
use unity_engine::*;

let position = Vector3::new(1.0f32, 2.0f32, 3.0f32);
let tint = Color::new(1.0f32, 0.5f32, 0.25f32, 1.0f32);
let is_playing = application::is_playing();
```

## Host manifests

`Rils > Generate Unity Bindings` writes one fragment per configured assembly under
`.rils/manifest/unity/` and project-local static handlers under `Assets/RilsGenerated/Bindings/`.
`Rils > Internal > Check Generated Unity Bindings` verifies both outputs without modifying them. Other tools can add
independent `.rilshm` fragments outside the owned `unity` directory. Player builds do not need the project
manifest directory; generated manifests and C# bindings are ignored by Git, while the local generated C#
still participates in the Unity build.

The runtime can still load v1–v4 fragments, but every fragment generated by this package uses Host
Manifest v5 (`.rilshm` / `RILSHM\0\0`) and Rils `0.5.0` `.rilsbc` v9 bytecode via C ABI v8.
Regeneration is therefore also the migration path for stale built-in fragments.

## Rils library artifacts

The importer recognizes `.rilslib` files as `RilsLibraryAsset`. Source dependencies remain the
default development workflow and continue to be compiled automatically from their `rils.toml`
projects. Explicit library export is intended for independent distribution; entry-to-library
dynamic linking is being introduced separately and is not silently emulated by embedding a
`.rilslib` into every entry.

Library prelude files remain special compiler inputs, but they are imported as normal
`RilsScriptAsset` main assets. Compiling a prelude asset injects it exactly once and includes the
rest of its library project without treating the prelude as a regular module path.
