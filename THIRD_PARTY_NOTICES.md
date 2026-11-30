# Third-party notices

The install bundle includes BepInEx 6.0.0-be.793 (`dbc82f0`) and its dependencies,
plus UnityDoorstop 4.6.0. Their license texts are in the `licenses` directory.

`plugin/BepInEx/core/BepInEx.Core.dll` is modified from the BepInEx build. On
17 November 2026, two configuration defaults were changed so BepInEx reads its
configuration without automatically creating or rewriting files. Explicit calls
to `ConfigFile.Save()` still work. The reproducible transformation is in
[`source/loader-readonly/Program.cs`](source/loader-readonly/Program.cs).

Sources:

- [BepInEx at `dbc82f0`](https://github.com/BepInEx/BepInEx/tree/dbc82f0)
- [UnityDoorstop 4.6.0](https://github.com/NeighTools/UnityDoorstop/tree/v4.6.0)
- [HarmonyX 2.10.2](https://github.com/BepInEx/HarmonyX/tree/v2.10.2)
- [Mono.Cecil 0.10.4](https://github.com/jbevain/cecil/tree/0.10.4)
- [MonoMod 22.7.31.1](https://github.com/MonoMod/MonoMod/tree/v22.07.31.01)
- [SemanticVersioning 2.0.2](https://github.com/adamreeve/semver.net)
- [AssetRipper.Primitives 3.2.0](https://github.com/AssetRipper/AssetRipper.Primitives)
