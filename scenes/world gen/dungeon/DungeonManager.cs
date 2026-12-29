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
    [Export] public DungeonSpawnRule[] Rules { get; set; } = [];
    private readonly Dictionary<string, DungeonSite> _sites = new();
    internal IReadOnlyDictionary<string, DungeonSite> Sites => _sites;
    private readonly HashSet<string> _built = new();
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
        var network = _world.GetNode<MultiplayerSpawner>("EnemySpawner");
        var registered = new HashSet<string>();
        for (int i = 0; i < network.GetSpawnableSceneCount(); i++)
            registered.Add(network.GetSpawnableScene(i));
        foreach (var spawn in Rules)
        foreach (var rule in spawn?.Dungeon?.EntitySpawns ?? [])
        {
            if (rule?.Scene == null) continue;
            string path = rule.Scene.ResourcePath;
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
        _sites[Id(key)] = site;
        return site.Ground(site.Center);
    }

    internal Vector3? NearestCamp(Vector3 origin)
    {
        if (_surface == null || _regionSize <= 0 || !Rules.Any(r => r?.Dungeon is CampData && r.Km2PerDungeon > 0)) return null;
        var caves = _world.GetNodeOrNull<CaveManager>("CaveManager");
        var player = new Vector2(origin.X, origin.Z);
        var center = (Vector2I)(player / _regionSize).Floor();
        DungeonSite nearest = null;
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
            if (site?.Definition is not CampData) continue;
            float distance = player.DistanceTo(site.Center);
            if (distance >= best) continue;
            best = distance;
            nearest = site;
        }
        return nearest?.Ground(nearest.Center);
    }

    public float ClearingRadius(Vector2I key) => _sites[Id(key)].Definition.MaxRadius + 2;

    private DungeonSite PlanSite(Vector2I key, Vector3 entrance)
    {
        if (_sites.TryGetValue(Id(key), out var existing)) return existing;
        for (int i = 0; i < Rules.Length; i++)
        {
            var rule = Rules[i];
            if (rule?.Dungeon == null || rule.Km2PerDungeon <= 0 || rule.Dungeon.MaxRadius < 3 ||
                (!rule.AllBiomes && rule.TerrainBiomes == 0)) continue;
            var site = PlanTerrain(key, entrance, rule, i);
            if (site != null) return site;
        }
        return null;
    }

    private DungeonSite PlanTerrain(Vector2I key, Vector3 entrance, DungeonSpawnRule rule, int index)
    {
        var data = rule.Dungeon;
        int size = _regionSize;
        uint siteSeed = unchecked((uint)(_seed ^ key.X * 73856093 ^ key.Y * 19349663 ^ index * 83492791) ^ 0x7BCF913Du);
        using var rng = new RandomNumberGenerator { Seed = siteSeed };
        float density = Mathf.Min(1, size * size / (rule.Km2PerDungeon * 1000000));
        if (rng.Randf() >= density * (rule.SpawnChance / 100)) return null;
        int margin = Mathf.CeilToInt(data.MaxRadius) + 8;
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
            if (!rule.Allows(EnvironmentKind.Terrain, biome) || !Suitable(data, _surface, position)) continue;
            var site = data.Plan(center, _surface, siteSeed);
            if (site != null) return site;
        }
        return null;
    }

    internal void Register(EnvironmentStructure structure)
    {
        string id = structure.Id;
        for (int i = 0; i < Rules.Length; i++)
        {
            var rule = Rules[i];
            if (rule?.Dungeon is not { } data || data.MaxRadius < 3 || data.MaxRadius > structure.Radius ||
                (!rule.AllBiomes && rule.Mask(structure.Kind) == 0)) continue;
            uint siteSeed = structure.Seed ^ unchecked((uint)i * 0x9E3779B9u);
            using var rng = new RandomNumberGenerator { Seed = siteSeed };
            if (rng.Randf() >= rule.SpawnChance / 100) continue;
            float y = structure.FloorAt(structure.Center, data.RequiredHeight);
            var floor = structure.Origin with { Y = y };
            if (!float.IsFinite(y) || !rule.Allows(structure.Kind, structure.BiomeAt(floor)) ||
                !Suitable(data, structure, floor)) continue;
            var site = data.Plan(structure.Center, structure, siteSeed);
            if (site == null || site.Blocks.Any(b => !float.IsFinite(structure.FloorAt(
                new Vector2(b.Position.X, b.Position.Z), data.RequiredHeight)))) continue;
            _sites[id] = site;
            break;
        }
    }

    private static bool Suitable(DungeonData data, IPlacementSurface surface, Vector3 center)
    {
        float rise = Mathf.Tan(Mathf.DegToRad(data.MaxSlope));
        for (int ring = 1; ring <= 3; ring++)
        for (int i = 0; i < 16; i++)
        {
            float radius = data.MaxRadius * ring / 3;
            var offset = Vector2.FromAngle(i * Mathf.Tau / 16) * radius;
            float height = surface.FloorAt(new Vector2(center.X, center.Z) + offset, data.RequiredHeight);
            if (!float.IsFinite(height) || (surface is ContinentalMap map && height <= map.SeaLevel + 0.25f)
                || Mathf.Abs(height - center.Y) > radius * rise)
                return false;
        }
        return true;
    }

    private static string Id(Vector2I key) => $"Dungeon_{key.X}_{key.Y}";

    public void UnloadRegion(Vector2I key) => Unload(Id(key));

    internal void Unload(string id)
    {
        if (!_sites.Remove(id, out var site) || !_built.Remove(id)) return;
        foreach (var block in site.Blocks) _world.UnloadDungeonBlock($"{id}_{block.Key}");
        if (WorldSaveStore.ActiveWorld?.Dungeons.TryGetValue(id, out var state) == true)
            state.CanSpawn(site.Definition, CountNearby(site), WorldSaveStore.ActiveWorld.DungeonSeconds, false);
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
            .Select(p => p.GlobalPosition).ToArray();
        foreach (var (id, site) in _sites)
        {
            var data = site.Definition;
            if (!world.Dungeons.TryGetValue(id, out var state)) world.Dungeons[id] = state = new();
            if (_built.Add(id)) Build(id, site, state);
            if (!world.Rules.AllowMobSpawning || data.MaxEntityInArea <= 0 || players.Length == 0 ||
                site.Structure?.Stable == false) continue;
            var center = site.ToWorld(site.Ground(site.Center));
            bool active = players.Any(p => p.DistanceTo(center) <= world.SimulationDistance + data.MaxRadius);
            if (!active && state.Waves == 0) continue;
            int count = CountNearby(site);
            if (!state.CanSpawn(data, count, world.DungeonSeconds, active)) continue;
            SpawnWave(site, data.MaxEntityInArea - count, state.Waves);
            state.FinishWave();
        }
    }

    private void Build(string id, DungeonSite site, DungeonState state)
    {
        var damage = WorldSaveStore.ActiveWorld.DungeonDamage;
        foreach (var block in site.Blocks)
        {
            string name = $"{id}_{block.Key}";
            float health = damage.GetValueOrDefault(name, -1);
            if (health != 0) _world.SpawnNamedBuilding(block.Scene, name, site.ToWorld(block.Position), block.Yaw, health);
        }
        // Interactive buildings have persistent inventories and use the normal save/restore path.
        if (!state.Built && site.Definition.Treasure != null)
            _world.SpawnNamedBuilding(site.Definition.Treasure, id + "_Chest", site.ToWorld(site.Ground(site.Center)), 0,
                race: site.Definition.Race);
        state.Built = true;
    }

    internal int CountNearby(DungeonSite site)
    {
        float radius = site.Definition.MaxRadius + site.Definition.EntityCheckExtraRadius;
        var center = site.ToWorld(site.Ground(site.Center));
        int count = 0;
        foreach (var node in GetTree().GetNodesInGroup("entities"))
        {
            if (node is not Entity mob || mob.IsQueuedForDeletion() || mob.Health?.CurrentHealth <= 0 ||
                !site.Definition.EntitySpawns.Any(r => r?.Scene?.ResourcePath == mob.SceneFilePath)) continue;
            var point = mob.GlobalPosition;
            if (center.DistanceSquaredTo(point) <= radius * radius) count++;
        }
        return count;
    }

    private void SpawnWave(DungeonSite site, int remaining, int wave)
    {
        using var rng = new RandomNumberGenerator { Seed = site.Seed ^ (uint)wave ^ 0x2BB37ACDu };
        var occupied = GetTree().GetNodesInGroup("entities").OfType<Node3D>().Select(n => n.GlobalPosition).ToList();
        foreach (var rule in site.Definition.EntitySpawns)
        {
            if (remaining <= 0) break;
            if (rule == null) continue;
            int wanted = Mathf.Min(remaining, rule.Roll(rng));
            for (int attempt = 0; wanted > 0 && attempt < 64; attempt++)
            {
                if (!site.TryPosition(rng, 0.75f, out var point)) break;
                point = site.ToWorld(point);
                if (occupied.Any(p => p.DistanceSquaredTo(point) < 4)) continue;
                if (!_spawner.SpawnMob(rule.Scene, point + Vector3.Up * 0.1f)) continue;
                occupied.Add(point);
                wanted--;
                remaining--;
            }
        }
    }
}
