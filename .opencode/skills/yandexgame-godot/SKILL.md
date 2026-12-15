---
name: yandexgame-godot
description: Use for YandexGame Godot changes and debugging, especially Terrain3D streaming, Jolt, world startup, entity spawning, saves, ENet replication and running project tests in Flatpak.
---

# YandexGame

Verify the version in `TheRPGGame.csproj` and `godot-mono --version`. This project targets Godot 4.7.2 .NET, not 4.8. Check version-sensitive sample APIs against the installed engine. Use the existing C# / GDScript split and the project's SceneTree tests.

## Trace the relevant paths

- World startup: `scenes/MainMenu.cs` → `scripts/WorldSaveStore.cs` → `scenes/base_scene.tscn` → `scenes/NetworkManager.cs`. Check both creation and loading when changing world options. Preserve missing-key defaults and round-trip fields through capture, slot editing, and restoration.
- Streaming: `scenes/world gen/TerrainWorldGenerator.gd` and `scenes/world gen/cave/CaveManager.cs`. Keep server and remote sampling consistent with the same seed, world coordinates, biome order and scale. Distinguish unloaded regions from intentional holes. Join generation workers on exit; perform scene and physics mutations on the main thread.
- Mobs: check `scenes/EntitySpawns.tres`, `EntitySpawnerManager.cs`, `entity/Entity.cs`, and inherited scenes. Check feet relative to the shape, not just root Y. Terrain height can be available without a Jolt collider. Test movement both within and outside collision coverage, including multiple mobs and overlapping player zones.
- ENet: verify authority, ready handshake, spawn registration, late joins, and client replication. If changing RPC or replication behavior, exercise host and client separately; a single running instance is not a network test.
- Scene edits: check inherited overrides, exported values, case-sensitive paths, UID/path pairs, and NodePaths. Avoid serializing `null` over numeric C# defaults. Check `git diff` for unrelated editor rewrites.

## Verify the change

Run from the repository root. In this Flatpak environment run the host tools below; omit `flatpak-spawn --host` for native tools. If restore is missing, build without `--no-restore`. Use a separate temporary XDG_DATA_HOME per run to protect real saves and logs.

```sh
flatpak-spawn --host dotnet build --no-restore
flatpak-spawn --host --env=XDG_DATA_HOME=/tmp/yg-test-terrain godot-mono --headless --script tests/TerrainWorldGeneratorTests.gd --quit-after 10
flatpak-spawn --host --env=XDG_DATA_HOME=/tmp/yg-test-simulation godot-mono --headless --script tests/WorldSimulationTests.gd --fixed-fps 60 --quit-after 250
```

Choose checks relevant to the change. Verify the `all checks passed` marker **and** inspect engine errors: `--quit-after` can return success after an assertion failure. For startup failures reproduce with the reported seed, verify the host player exists and the loading screen closes. For render or input issues verify the actual behavior; distinguish headless checks from visual inspection. Report any untested paths explicitly.
