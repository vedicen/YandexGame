using Godot;
using System.Collections.Generic;

public partial class EntitySpawnerManager : Node
{
    [Export] public EntitySpawnTable SpawnTable { get; set; }
    [Export(PropertyHint.Range, "1,120,1")] public int SpawnInterval { get; set; } = 8;
    [Export(PropertyHint.Range, "1,100,1")] public int LocalLimit { get; set; } = 10;

    private NetworkManager _world;
    private CaveManager _cave;
    private Node3D _enemies;
    private readonly Dictionary<Entity, float> _groundOffsets = new();
    private readonly List<PackedScene> _choices = new();
    private static readonly StringName GetMobFloor = "get_mob_floor";
    private const float MinimumDistanceSquared = 12f * 12f;
    private double _elapsed;
    private double _spawnElapsed;

    public override void _Ready()
    {
        _world = GetParent<NetworkManager>();
        _cave = _world.GetNodeOrNull<CaveManager>("CaveManager");
        // Check the final positions after CharacterBody3D.MoveAndSlide().
        ProcessPhysicsPriority = 1;
        _enemies = _world.GetNode<Node3D>("Enemies");
        _enemies.ChildEnteredTree += OnMobEntered;
        _enemies.ChildExitingTree += OnMobExiting;
        foreach (var child in _enemies.GetChildren()) OnMobEntered(child);
        RegisterSpawnScenes();
    }

    public override void _ExitTree()
    {
        if (IsInstanceValid(_enemies))
        {
            _enemies.ChildEnteredTree -= OnMobEntered;
            _enemies.ChildExitingTree -= OnMobExiting;
        }
        _groundOffsets.Clear();
    }

    private void RegisterSpawnScenes()
    {
        if (SpawnTable == null) return;
        var spawner = _world.GetNode<MultiplayerSpawner>("EnemySpawner");
        var paths = new HashSet<string>();
        for (int i = 0; i < spawner.GetSpawnableSceneCount(); i++)
            paths.Add(spawner.GetSpawnableScene(i));
        foreach (var rule in SpawnTable.Rules)
            if (rule?.Scene != null && paths.Add(rule.Scene.ResourcePath))
                spawner.AddSpawnableScene(rule.Scene.ResourcePath);
    }

    private void OnMobEntered(Node node)
    {
        // Replicas receive the server's position, even outside local Terrain3D collision.
        if (node is not Entity mob) return;
        if (!mob.IsMultiplayerAuthority())
            mob.ApplyGravity = false;
        else
            _groundOffsets[mob] = GroundOffset(mob);
    }

    private void OnMobExiting(Node node)
    {
        if (node is Entity mob) _groundOffsets.Remove(mob);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!_world.CanSimulate) return;
        GroundMobs();
        _spawnElapsed += delta;
        _elapsed += delta;
        if (_elapsed < 1) return;
        _elapsed -= 1;

        var world = WorldSaveStore.ActiveWorld;
        int radius = world.SimulationDistance;
        var players = GetPlayerPositions();
        DespawnDistantEntities(players, radius + 100, 1);

        if (!world.Rules.AllowMobSpawning ||
            SpawnTable == null || SpawnTable.Rules.Count == 0 || _spawnElapsed < SpawnInterval) return;
        _spawnElapsed = 0;
        for (int i = 0; i < players.Length; i++)
            TrySpawn(players, i, radius);
    }

    private Vector3[] GetPlayerPositions()
    {
        var children = _world.PlayersContainer.GetChildren();
        var positions = new Vector3[children.Count];
        int count = 0;
        foreach (var child in children)
            if (child is Player player) positions[count++] = player.GlobalPosition;
        return count == positions.Length ? positions : positions[..count];
    }

    internal void DespawnDistantEntities(Vector3[] players, float distance, double elapsed)
    {
        float keepSquared = distance * distance;
        foreach (var node in GetTree().GetNodesInGroup("entities"))
        {
            if (node is not PhysicsBody3D entity || entity is Player || entity.State() is not { } state || state.dispawn == Entity.Dispawn.Cant ||
                entity.IsQueuedForDeletion()) continue;
            var position = entity.GlobalPosition;
            bool nearby = node.IsInGroup("active_workers");
            foreach (var player in players)
            {
                if (player.DistanceSquaredTo(position) > keepSquared) continue;
                nearby = true;
                break;
            }
            state.UpdateDespawn(nearby, elapsed);
        }
    }

    // Distance to the host does not guarantee Terrain3D has built a collider.
    private void GroundMobs()
    {
        foreach (var (mob, offset) in _groundOffsets)
        {
            if (!mob.ApplyGravity || mob.IsOnFloor() || mob.IsQueuedForDeletion()) continue;
            var velocity = mob.Velocity;
            if (velocity.Y > 0) continue;
            Vector3 position = mob.GlobalPosition;
            float height = _world.TerrainGenerator.Call(GetMobFloor, position).AsSingle() + offset;
            if (!float.IsFinite(height) || position.Y > height) continue;
            // The height map continues above a tunnel. Let the cave's real floor
            // catch descending agents instead of pulling them up to the surface.
            if (position.Y < height - 0.1f && _cave?.ContainsTunnel(position) == true) continue;
            if (position.Y < height) mob.GlobalPosition = new Vector3(position.X, height, position.Z);
            if (velocity.Y < 0) mob.Velocity = new Vector3(velocity.X, 0, velocity.Z);
            if (mob is AnimatedEntity animated) animated.ApplyFallDamage(-velocity.Y);
        }
    }

    // Entity origins can be at the centre of the body rather than at its feet.
    private static float GroundOffset(Entity mob)
    {
        var collider = mob.GetNodeOrNull<CollisionShape3D>("CollisionShape3D");
        if (collider?.Shape == null || collider.Disabled) return 0f;
        float halfHeight = collider.Shape switch
        {
            CapsuleShape3D capsule => capsule.Height / 2f,
            SphereShape3D sphere => sphere.Radius,
            BoxShape3D box => box.Size.Y / 2f,
            CylinderShape3D cylinder => cylinder.Height / 2f,
            _ => 0f
        };
        return (halfHeight * collider.Scale.Y - collider.Position.Y) * mob.Scale.Y;
    }

    private static float HorizontalSquared(Vector3 a, Vector3 b) =>
        new Vector2(a.X - b.X, a.Z - b.Z).LengthSquared();

    private void TrySpawn(Vector3[] players, int owner, int radius)
    {
        Vector3 center = players[owner];
        int nearby = 0;
        foreach (var mob in _groundOffsets.Keys)
            if (!mob.IsQueuedForDeletion() && center.DistanceSquaredTo(mob.GlobalPosition) <= radius * radius
                && ++nearby >= LocalLimit) return;

        if (!TrySpawnSurface(center, radius, out var point, out var kind, out int biome)) return;
        float ownDistance = center.DistanceSquaredTo(point);
        if (ownDistance < MinimumDistanceSquared || ownDistance > radius * radius) return;

        // Only the nearest player owns a sample. Never retry rejected overlaps:
        // the expected spawn rate depends on union area, not player count.
        for (int i = 0; i < players.Length; i++)
        {
            float other = players[i].DistanceSquaredTo(point);
            if (other < ownDistance || (other == ownDistance && i < owner)) return;
        }

        int time = (int)_world.Clock.Seconds;
        _choices.Clear();
        foreach (var rule in SpawnTable.Rules)
            if (rule != null && rule.MatchesIn(kind, biome, time)) _choices.Add(rule.Scene);
        if (_choices.Count == 0) return;
        SpawnMob(_choices[GD.RandRange(0, _choices.Count - 1)], point);
    }

    internal bool TrySpawnSurface(Vector3 center, int radius, out Vector3 point,
        out EnvironmentKind kind, out int biome)
    {
        point = default;
        biome = 0;
        bool underground = _cave?.ContainsTunnel(center) == true;
        kind = underground ? EnvironmentKind.Cave : EnvironmentKind.Terrain;
        EnvironmentStructure selected = null;
        int rooms = 0;
        foreach (var structure in _world.Structures)
        {
            if (underground)
            {
                if (structure.Kind != EnvironmentKind.Cave || structure.Origin.DistanceTo(center) > radius ||
                    !((CaveInstance)structure.Owner).ContainsTunnel(center)) continue;
                if (GD.RandRange(1, ++rooms) == 1) selected = structure;
            }
            else if (structure.Kind == EnvironmentKind.Island &&
                structure.Owner.GlobalPosition.DistanceTo(center) < structure.Radius + 6 &&
                structure.TryFloor(center, out var floor, out _) && center.Y - floor.Y is >= -0.5f and <= 6)
            {
                selected = structure;
                break;
            }
        }

        float angle = GD.Randf() * Mathf.Tau;
        var direction = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
        if (selected != null)
        {
            if (!selected.Stable) return false;
            kind = selected.Kind;
            float distance = Mathf.Sqrt(GD.Randf()) * selected.Radius;
            var sample = selected.Motion * (selected.Origin + direction * distance);
            if (!selected.TryFloor(sample, out point, out biome)) return false;
            point.Y += 0.1f;
            return true;
        }
        if (underground) return false;
        float range = Mathf.Sqrt(Mathf.Lerp(MinimumDistanceSquared, radius * radius, GD.Randf()));
        point = (center + direction * range).Round();
        if (HorizontalSquared(center, point) < MinimumDistanceSquared) return false;
        var surface = _world.TerrainGenerator.Call("get_spawn_surface", point).AsVector2();
        if (!float.IsFinite(surface.X)) return false;
        point.Y = surface.X + 0.1f;
        biome = (int)surface.Y;
        return true;
    }

    internal bool SpawnMob(PackedScene scene, Vector3 point) => CreateMob(scene, point) != null;

    internal Entity CreateMob(PackedScene scene, Vector3 point)
    {
        var node = scene.Instantiate();
        if (node is not Entity entity)
        {
            GD.PushError($"Spawn scene must have an Entity root: {node.SceneFilePath}");
            node.Free();
            return null;
        }
        if (!entity.can_spawn(_world, point))
        {
            entity.Free();
            return null;
        }
        entity.Name = $"Mob_{System.Guid.NewGuid():N}";
        point.Y += GroundOffset(entity);
        entity.Position = _enemies.ToLocal(point);
        _enemies.AddChild(entity, true);
        return entity;
    }
}
