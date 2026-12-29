using Godot;
using System;
using System.Linq;

public partial class StructureSpawnTests : Node
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    public override async void _Ready()
    {
        try
        {
            Check(OS.GetUserDataDir().StartsWith("/tmp/yg-test-"), "Use isolated test profile");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var world = GD.Load<PackedScene>("res://scenes/base_scene.tscn").Instantiate<NetworkManager>();
            var dungeons = world.GetNode<DungeonManager>("DungeonManager");
            var terrainRule = dungeons.Rules.Single();
            Check(terrainRule.Dungeon is CampData && terrainRule.TerrainBiomes == 7 &&
                !terrainRule.Allows(EnvironmentKind.Island, 1) && !terrainRule.Allows(EnvironmentKind.Cave, 1),
                "Existing camp must only match land");
            var small = new CampData
            {
                MinRadius = 3, MaxRadius = 3, RequiredHeight = 2.5f, MaxSlope = 35,
                Fances = ((CampData)terrainRule.Dungeon).Fances, FenceSpawnChance = 100
            };
            dungeons.Rules = [terrainRule, new DungeonSpawnRule { Dungeon = small, CaveBiomes = 7, IslandBiomes = 1 }];
            AddChild(world);
            var caves = world.GetNode<CaveManager>("CaveManager");
            caves.Km2PerCave = 0;
            caves.RoomChance = 1;
            var terrain = world.TerrainGenerator;
            terrain.Set("island_groups_per_km2", 16);
            terrain.Call("set_view_distance_chunks", 1);
            terrain.Call("generate_terrain", 1843288680);
            await ToSignal(terrain, "terrain_generated");
            Check(dungeons.NearestCamp(Vector3.Zero) != null, "Missing terrain camp");
            caves.CreateCave(Vector2I.Zero, Vector3.Zero, 1538972647, 0);
            while (caves.HasPendingCaves()) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var spawner = world.GetNode<EntitySpawnerManager>("EntitySpawnerManager");
            foreach (var kind in new[] { EnvironmentKind.Cave, EnvironmentKind.Island })
            {
                var sites = dungeons.Sites.Values.Where(s => s.Structure?.Kind == kind).ToArray();
                GD.Print($"{kind}: {sites.Length} sites");
                Check(sites.Length > 0 && sites.All(s => s.Definition == small && s.Blocks.Count > 0 &&
                    s.Blocks.All(b => b.Position.IsFinite())), $"Missing {kind} placements");
                var site = sites[0];
                var start = site.Ground(site.Center) + Vector3.Up;
                Check(Enumerable.Range(0, 30).Any(_ => spawner.TrySpawnSurface(start, 80, out var p,
                    out var actual, out int flag) && kind == actual && flag != 0 && p.IsFinite()),
                    $"No valid mob floor in {kind}");
                Check(!float.IsFinite(site.Structure.FloorAt(site.Center + Vector2.Right * 100, 2)), "Outside bounds");
                if (kind == EnvironmentKind.Cave)
                    Check(!float.IsFinite(site.Structure.FloorAt(site.Center, 100)), "Ignored cave ceiling");
                else
                {
                    foreach (var island in sites)
                    {
                        var batches = island.Structure.Owner.FindChildren("StructureCollisions", "StaticBody3D", true, false);
                        Check(batches.OfType<GravitonBatch>().Single().Attempts.Length >= 2, "Cleared underside");
                        foreach (var trees in batches.OfType<TreeHarvestBatch>())
                        foreach (int attempt in trees.Attempts)
                        {
                            var p = trees.WorldPosition(attempt);
                            Check(island.Center.DistanceTo(new Vector2(p.X, p.Z)) >= small.MaxRadius + 2,
                                "Tree inside dungeon clearing");
                        }
                    }
                }
            }
            caves.UnloadRegion(Vector2I.Zero);
            Check(!dungeons.Sites.Values.Any(s => s.Structure?.Kind == EnvironmentKind.Cave) &&
                world.Structures.All(s => s.Kind != EnvironmentKind.Cave), "Stale rooms");
            dungeons.Rules = [new DungeonSpawnRule { Dungeon = small, AllBiomes = true, SpawnChance = 0 }];
            caves.CreateCave(Vector2I.Zero, Vector3.Zero, 1538972647, 0);
            while (caves.HasPendingCaves()) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(world.Structures.Any(s => s.Kind == EnvironmentKind.Cave) &&
                !dungeons.Sites.Values.Any(s => s.Structure?.Kind == EnvironmentKind.Cave), "Zero chance spawned a dungeon");
            GD.Print("StructureSpawnTests: all checks passed.");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
