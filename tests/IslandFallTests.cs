using Godot;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

public partial class IslandFallTests : Node
{
    private NetworkManager _world;
    private ContinentalMap _surface;
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public override async void _Ready()
    {
        try
        {
            Check(OS.GetUserDataDir().StartsWith("/tmp/yg-test-"), "Use isolated test profile");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            _world = GD.Load<PackedScene>("res://scenes/base_scene.tscn").Instantiate<NetworkManager>();
            AddChild(_world);
            var terrain = _world.TerrainGenerator;
            terrain.Call("set_view_distance_chunks", 1);
            terrain.Set("island_groups_per_km2", 16.0);
            terrain.Call("generate_terrain", 1843288680);
            await ToSignal(terrain, "terrain_generated");
            _surface = terrain.Get("_surface").As<ContinentalMap>();
            var ores = terrain.FindChildren("StructureCollisions", "StaticBody3D", true, false).OfType<GravitonBatch>().ToArray();
            Check(ores.Length == 25, $"Missing veins: {ores.Length}");
            foreach (var ore in ores)
            {
                Check(ore.Attempts.Length is >= 2 and <= 4, "Vein count");
                Check(ore.Attempts.All(i => ore.WorldPosition(i).Y < ore.GlobalPosition.Y), "Vein above island");
            }
            float Height(GravitonBatch ore) => _surface.HeightAt(ore.GlobalPosition.X, ore.GlobalPosition.Z);
            GD.Print($"Island heights: {ores.Min(Height)} to {ores.Max(Height)}");
            if (OS.GetCmdlineUserArgs().Contains("capture"))
            {
                var ore = ores.First(o => o.Attempts.Length == 4);
                var point = ore.WorldPosition(0);
                var camera = new Camera3D();
                _world.AddChild(camera);
                camera.Current = true;
                _world.GetNode<CanvasLayer>("WorldLoading").Hide();
                _world.Clock.Start(960, false);
                camera.GlobalPosition = point + (point - ore.GlobalPosition).Normalized() * 4 + Vector3.Down * 2;
                camera.LookAt(point);
                for (int i = 0; i < 6; i++)
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                GetViewport().GetTexture().GetImage().SavePng("user://graviton.png");
            }
            await Collapse(ores.MaxBy(Height), false);
            await Collapse(ores.MinBy(Height), true);
            GD.Print("IslandFallTests: all checks passed.");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }

    private async Task Collapse(GravitonBatch ore, bool ocean)
    {
        var harvest = _world.Harvest;
        var start = ore.GlobalPosition;
        var ground = start with { Y = _surface.HeightAt(start.X, start.Z) };
        var wall = GD.Load<PackedScene>("res://entity/buildings/StoneWall.tscn");
        bool died = false;
        if (!ocean)
        {
            Check(_world.SpawnNamedBuilding(wall, "Crushed", ground, 0), "Spawn impact wall");
            Check(_world.SpawnNamedBuilding(wall, "Carried", start, 0), "Spawn mounted wall");
            var mob = GD.Load<PackedScene>("res://entity/AnimatedEnemy/Enemys/Goblin/enemy_goblin.tscn").Instantiate<AnimatedEnemy>();
            mob.Position = ground + Vector3.Up;
            _world.AddChild(mob);
            mob.Health.RequiredToolType = ToolType.Axe;
            mob.Health.Died += () => died = true;
            _world.TerrainGenerator.Call("spawn_harvest_batch", _world,
                GD.Load<PackedScene>("res://scenes/biomes/forest/forest_tree.tscn"), "impact_trees",
                new[] { ground + Vector3.Left, ground + Vector3.Right, ground + Vector3.Right * 60 },
                new[] { 0, 1, 2 }, new[] { Vector3.Up, Vector3.Up, Vector3.Up });
        }
        var before = GetTree().GetNodesInGroup("pickups").Count;
        bool Mine(int i, ToolType tool) => harvest.Hit(ore, i, false, tool, ore.Health, start + Vector3.Down);
        Check(!Mine(0, ToolType.Axe), "Axe mined graviton");
        foreach (int i in ore.Attempts.SkipLast(1)) Check(Mine(i, ToolType.Pickaxe), "Mining failed");
        Check(harvest.Islands[ore.Key].Phase == IslandPhase.Shaking, "No warning");
        for (int i = 0; i < 80; i++) ore._PhysicsProcess(1d / 60);
        Check(harvest.Islands[ore.Key].Phase == IslandPhase.Tilted, "No tilt");
        Check(Mine(ore.Attempts.Last(), ToolType.Pickaxe), "Final vein");
        Check(GetTree().GetNodesInGroup("pickups").Count - before == ore.Attempts.Length, "Merged ore drops");
        for (int i = 0; i < 60; i++) ore._PhysicsProcess(1d / 60);
        var state = harvest.Islands[ore.Key];
        Check(Mathf.IsEqualApprox(state.Speed, 4.4f) && Mathf.IsEqualApprox(state.Angle, 18), "Fall dynamics");
        var snap = JsonSerializer.Deserialize<IslandState>(JsonSerializer.Serialize(state));
        ore.RestoreMotion(snap);
        int count = GetTree().GetNodesInGroup("pickups").Count;
        for (int i = 0; i < 700 && harvest.Islands[ore.Key].Phase == IslandPhase.Falling; i++)
            ore._PhysicsProcess(1d / 60);
        state = harvest.Islands[ore.Key];
        GD.Print($"Impact: {state.Phase} v={state.Speed} ground={ground.Y}");
        Check(state.Phase == (ocean ? IslandPhase.Surfacing : IslandPhase.Landed), "Wrong impact");
        int lost = harvest.Capture().Count(c => c.Batch.StartsWith(ore.Prefix) && c.Batch != ore.Key);
        Check(lost is >= 3 and <= 13 && lost == Math.Min(13, Mathf.RoundToInt(15 * HarvestSystem.LossFraction(state.Speed))),
            $"Harvest lost: {lost}");
        Check(GetTree().GetNodesInGroup("pickups").Count - count >= lost, "Merged resource drops");
        if (ocean)
        {
            for (int i = 0; i < 66; i++) ore._PhysicsProcess(1d / 60);
            Check(ore.GlobalPosition.Y < _surface.SeaLevel, "No plunge");
            for (int i = 0; i < 190; i++) ore._PhysicsProcess(1d / 60);
            Check(harvest.Islands[ore.Key].Phase == IslandPhase.Floating && ore.GlobalPosition.Y > _surface.SeaLevel,
                "Did not resurface");
        }
        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        if (!ocean)
        {
            Check(died, "Actor survived");
            Check(!harvest.IsStanding("impact_trees", 0) && !harvest.IsStanding("impact_trees", 1) &&
                harvest.IsStanding("impact_trees", 2), "Wrong surface impact area");
            var trees = _world.FindChildren("StructureCollisions", "StaticBody3D", true, false)
                .OfType<TreeHarvestBatch>().Single(b => b.Key == "impact_trees");
            var trunks = trees.GetChildren().OfType<MeshInstance3D>().ToArray();
            Check(trunks.Length == 2 && trees.GetChildren().OfType<StaticBody3D>().Count() == 2,
                "Impact skipped tree felling or stumps");
            await ToSignal(GetTree().CreateTimer(1.0), SceneTreeTimer.SignalName.Timeout);
            Check(trunks.All(t => (t.GlobalPosition.X - start.X) * t.GlobalBasis.Y.X > 0),
                "Trees did not fall away from the impact");
            Check(!_world.Blocks.Contains("Crushed"), "Wall survived");
            Check(_world.Blocks.Instances.Single(b => b.Id == "Carried").Pose.Origin.DistanceTo(ore.GlobalPosition) < 0.1f,
                "Mounted wall left behind");
        }
    }
}
