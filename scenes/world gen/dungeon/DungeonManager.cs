using Godot;
using System.Collections.Generic;
using System.Linq;

public sealed record DungeonState
{
    public bool Built { get; set; }
    public int Waves { get; set; }
    public double LowSince { get; set; } = -1;
    public bool LeftSimulation { get; set; }

    internal bool CanSpawn(DungeonData data, int count, double now, bool active)
    {
        if (count * 100 >= data.MaxEntityInArea * data.RespawnThreshold)
        {
            LowSince = -1;
            LeftSimulation = false;
        }
        else
        {
            if (LowSince < 0) LowSince = now;
            if (!active) LeftSimulation = true;
        }
        if (!active) return false;
        if (Waves == 0) return true;
        return LowSince >= 0 && LeftSimulation && now - LowSince > data.RespawnCooldown;
    }

    internal void FinishWave()
    {
        Waves++;
        LowSince = -1;
        LeftSimulation = false;
    }
}

public partial class DungeonManager : Node
{
    [Export] public CampData Camp { get; set; }
    private readonly Dictionary<Vector2I, CampGenerator> _sites = new();
    private readonly HashSet<Vector2I> _built = new();
    private readonly HashSet<string> _mobPaths = new();
    private NetworkManager _world;
    private EntitySpawnerManager _spawner;
    private ContinentalMap _surface;
    private int _seed;
    private int _regionSize;
    private double _elapsed;

    public override void _Ready()
    {
        _world = GetParent<NetworkManager>();
        _spawner = _world.GetNode<EntitySpawnerManager>("EntitySpawnerManager");
        if (Camp == null) return;
        var network = _world.GetNode<MultiplayerSpawner>("EnemySpawner");
        var registered = new HashSet<string>();
        for (int i = 0; i < network.GetSpawnableSceneCount(); i++)
            registered.Add(network.GetSpawnableScene(i));
        foreach (var rule in Camp.EntitySpawns)
        {
            if (rule?.Scene == null) continue;
            string path = rule.Scene.ResourcePath;
            _mobPaths.Add(path);
            if (registered.Add(path)) network.AddSpawnableScene(path);
        }
    }

    // Both peers reserve the same clearing. Only the server creates gameplay objects.
    public Vector3 LoadRegion(Vector2I key, int seed, int size, ContinentalMap surface, Vector3 entrance)
    {
        _seed = seed;
        _regionSize = size;
        _surface = surface;
        var site = PlanSite(key, entrance);
        if (site == null) return Vector3.Inf;
        _sites[key] = site;
        return site.Ground(site.Center);
    }

    internal Vector3? NearestCamp(Vector3 origin)
    {
        if (_surface == null || _regionSize <= 0 || Camp == null || Camp.Km2PerDungeon <= 0) return null;
        var caves = _world.GetNodeOrNull<CaveManager>("CaveManager");
        var player = new Vector2(origin.X, origin.Z);
        var center = (Vector2I)(player / _regionSize).Floor();
        CampGenerator nearest = null;
        float best = float.PositiveInfinity;
        // Search outwards without registering sites or spawning their contents.
        for (int ring = 0; ring <= 16 && ring * _regionSize < best; ring++)
        for (int z = -ring; z <= ring; z++)
        for (int x = -ring; x <= ring; x++)
        {
            if (Mathf.Max(Mathf.Abs(x), Mathf.Abs(z)) != ring) continue;
            var key = center + new Vector2I(x, z);
            var entrance = caves != null && caves.TrySite(key, out var point) ? point : Vector3.Inf;
            var site = PlanSite(key, entrance);
            if (site == null) continue;
            float distance = player.DistanceTo(site.Center);
            if (distance >= best) continue;
            best = distance;
            nearest = site;
        }
        return nearest?.Ground(nearest.Center);
    }

    private CampGenerator PlanSite(Vector2I key, Vector3 entrance)
    {
        if (Camp == null || Camp.Km2PerDungeon <= 0 || Camp.MaxRadius < 3) return null;
        if (_sites.TryGetValue(key, out var existing)) return existing;
        int size = _regionSize;
        uint siteSeed = unchecked((uint)(_seed ^ key.X * 73856093 ^ key.Y * 19349663) ^ 0x7BCF913Du);
        using var rng = new RandomNumberGenerator { Seed = siteSeed };
        if (rng.Randf() >= size * size / (Camp.Km2PerDungeon * 1000000)) return null;
        int margin = Mathf.CeilToInt(Camp.MaxRadius) + 8;
        if (margin * 2 >= size) return null;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int x = key.X * size + rng.RandiRange(margin, size - margin);
            int z = key.Y * size + rng.RandiRange(margin, size - margin);
            var center = new Vector2(x, z);
            if (center.DistanceTo(new Vector2(entrance.X, entrance.Z)) < margin + 16) continue;
            var position = new Vector3(x, _surface.HeightAt(x, z), z);
            if (position.Y <= _surface.SeaLevel + 0.5f) continue;
            int biome = _world.TerrainGenerator.Call("dungeon_biome", x, z).AsInt32();
            if ((Camp.Biomes & biome) == 0 || !Suitable(_surface, position)) continue;
            var site = new CampGenerator(Camp, center, _surface, siteSeed);
            if (Camp.Buildings.Length > 0 && !site.HasBuildings) continue;
            return site;
        }
        return null;
    }

    private bool Suitable(ContinentalMap surface, Vector3 center)
    {
        float rise = Mathf.Tan(Mathf.DegToRad(Camp.MaxSlope));
        for (int ring = 1; ring <= 3; ring++)
        for (int i = 0; i < 16; i++)
        {
            float radius = Camp.MaxRadius * ring / 3;
            var offset = Vector2.FromAngle(i * Mathf.Tau / 16) * radius;
            float height = surface.HeightAt(center.X + offset.X, center.Z + offset.Y);
            if (height <= surface.SeaLevel + 0.25f || Mathf.Abs(height - center.Y) > radius * rise)
                return false;
        }
        return true;
    }

    private static string Id(Vector2I key) => $"Dungeon_{key.X}_{key.Y}";

    public void UnloadRegion(Vector2I key)
    {
        if (!_sites.Remove(key, out var site) || !_built.Remove(key)) return;
        string id = Id(key);
        for (int i = 0; i < site.Blocks.Count; i++) _world.UnloadDungeonBlock($"{id}_{i}");
        if (WorldSaveStore.ActiveWorld?.Dungeons.TryGetValue(id, out var state) == true)
            state.CanSpawn(Camp, CountNearby(site), WorldSaveStore.ActiveWorld.DungeonSeconds, false);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!_world.CanSimulate) return;
        // Respawn time continues with the day/night cycle disabled and all regions unloaded.
        var world = WorldSaveStore.ActiveWorld;
        world.DungeonSeconds += delta;
        if (_sites.Count == 0) return;
        _elapsed += delta;
        if (_elapsed < 1 && _built.Count == _sites.Count) return;
        _elapsed = 0;
        var players = _world.PlayersContainer.GetChildren().OfType<Player>()
            .Select(p => new Vector2(p.GlobalPosition.X, p.GlobalPosition.Z)).ToArray();
        foreach (var (key, site) in _sites)
        {
            string id = Id(key);
            if (!world.Dungeons.TryGetValue(id, out var state)) world.Dungeons[id] = state = new();
            if (_built.Add(key)) Build(id, site, state);
            if (!world.Rules.AllowMobSpawning || Camp.MaxEntityInArea <= 0 || players.Length == 0) continue;
            bool active = players.Any(p => p.DistanceTo(site.Center) <= world.SimulationDistance + Camp.MaxRadius);
            if (!active && state.Waves == 0) continue;
            int count = CountNearby(site);
            if (!state.CanSpawn(Camp, count, world.DungeonSeconds, active)) continue;
            SpawnWave(site, Camp.MaxEntityInArea - count, state.Waves);
            state.FinishWave();
        }
    }

    private void Build(string id, CampGenerator site, DungeonState state)
    {
        var damage = WorldSaveStore.ActiveWorld.DungeonDamage;
        for (int i = 0; i < site.Blocks.Count; i++)
        {
            var block = site.Blocks[i];
            string name = $"{id}_{i}";
            float health = damage.GetValueOrDefault(name, -1);
            if (health != 0) _world.SpawnNamedBuilding(block.Scene, name, block.Position, block.Yaw, health);
        }
        // Interactive buildings have persistent inventories and use the normal save/restore path.
        if (!state.Built && Camp.Treasure != null)
            _world.SpawnNamedBuilding(Camp.Treasure, id + "_Chest", site.Ground(site.Center), 0);
        state.Built = true;
    }

    internal int CountNearby(CampGenerator site)
    {
        float radius = Camp.MaxRadius + Camp.EntityCheckExtraRadius;
        int count = 0;
        foreach (var node in GetTree().GetNodesInGroup("entities"))
        {
            if (node is not Entity mob || mob.IsQueuedForDeletion() || mob.Health?.CurrentHealth <= 0 ||
                !_mobPaths.Contains(mob.SceneFilePath)) continue;
            var point = mob.GlobalPosition;
            if (site.Center.DistanceSquaredTo(new Vector2(point.X, point.Z)) <= radius * radius) count++;
        }
        return count;
    }

    private void SpawnWave(CampGenerator site, int remaining, int wave)
    {
        using var rng = new RandomNumberGenerator { Seed = site.Seed ^ (uint)wave ^ 0x2BB37ACDu };
        var occupied = GetTree().GetNodesInGroup("entities").OfType<Node3D>().Select(n => n.GlobalPosition).ToList();
        foreach (var rule in Camp.EntitySpawns)
        {
            if (remaining <= 0) break;
            if (rule == null) continue;
            int wanted = Mathf.Min(remaining, rule.Roll(rng));
            for (int attempt = 0; wanted > 0 && attempt < 64; attempt++)
            {
                if (!site.TryPosition(rng, 0.75f, out var point)) break;
                if (occupied.Any(p => p.DistanceSquaredTo(point) < 4)) continue;
                if (!_spawner.SpawnMob(rule.Scene, point + Vector3.Up * 0.1f)) continue;
                occupied.Add(point);
                wanted--;
                remaining--;
            }
        }
    }
}
