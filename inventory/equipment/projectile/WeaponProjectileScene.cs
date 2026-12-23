using Godot;
using System.Collections.Generic;

public partial class WeaponProjectileScene : Entity
{
    private const float TrailLifetime = 0.35f;
    private const float TrailWidth = 0.08f;
    private const int MaxTrailPoints = 48;

    private struct TrailPoint
    {
        public Vector3 Position;
        public float Age;

        public TrailPoint(Vector3 position)
        {
            Position = position;
            Age = 0f;
        }
    }

    private AnimatedEntity _attacker;
    private WeaponProjectile _projectile;
    private Vector3 _direction;
    private float _damage;
    private float _lifetime;
    private bool _initialized;
    private bool _resolved;
    private MeshInstance3D _trailInstance;
    private ArrayMesh _trailMesh;
    private readonly List<TrailPoint> _trailPoints = new();
    private Basis _orientationOffset = Basis.Identity;
    private bool _orientationOffsetCaptured;

    protected override bool HandlesMovement => true;

    public void Initialize(
        AnimatedEntity attacker,
        WeaponProjectile projectile,
        Vector3 direction,
        float speed,
        float damage)
    {
        if (projectile?.Model == null)
        {
            GameLogger.Error("WeaponProjectileScene", "WeaponProjectileScene requires a projectile resource with a model.");
            return;
        }

        if (direction.LengthSquared() < 0.0001f ||
            !float.IsFinite(speed) || speed <= 0 ||
            !float.IsFinite(damage) || damage < 0)
        {
            GameLogger.Error("WeaponProjectileScene", "WeaponProjectileScene received invalid flight or damage values.");
            return;
        }

        _attacker = attacker;
        _projectile = projectile;
        _direction = direction.Normalized();
        _damage = damage;
        Velocity = _direction * speed;

        Node3D model = projectile.Model.Instantiate<Node3D>();
        if (model == null)
        {
            GameLogger.Error("WeaponProjectileScene", $"Projectile model '{projectile.Model.ResourcePath}' is not a Node3D scene.");
            return;
        }

        AddChild(model);
        CreateTrail(projectile.TrailShader);
        LookAt(GlobalPosition + _direction, Vector3.Up);
        _initialized = true;
    }

    public override void _Ready()
    {
        base._Ready();
        CollisionLayer = 0;
        CollisionMask = 0;
        GetNode<Area3D>("Hitbox").AreaEntered += OnAreaEntered;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!_initialized)
            return;

        base._PhysicsProcess(delta);

        Vector3 previousPosition = GlobalPosition;
        // The projectile is moved manually (HandlesMovement = true), so apply
        // gravity here instead of relying on CharacterBody3D.MoveAndSlide.
        if (ApplyGravity)
        {
            float gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity", 9.8f);
            Vector3 gravityDirection = (Vector3)ProjectSettings.GetSetting(
                "physics/3d/default_gravity_vector", new Vector3(0, -1, 0));
            Velocity += gravityDirection.Normalized() * gravity * (float)delta;
        }
        Vector3 displacement = Velocity * (float)delta;
        if (Velocity.LengthSquared() > 0.0001f)
            _direction = Velocity.Normalized();
        Vector3 nextPosition = previousPosition + displacement;
        if (Velocity.LengthSquared() > 0.0001f)
            AlignToDirection(Velocity.Normalized());
        AddTrailPoint(nextPosition);

        if (IsServerAuthority())
        {
            var query = PhysicsRayQueryParameters3D.Create(
                previousPosition, nextPosition, (1u << 0) | (1u << 1));
            query.CollideWithAreas = true;
            query.CollideWithBodies = true;
            Godot.Collections.Dictionary result = GetWorld3D().DirectSpaceState.IntersectRay(query);
            if (result.TryGetValue("collider", out Variant collider))
            {
                if (collider.AsGodotObject() is BoneHitbox hitbox)
                    ApplyHit(hitbox);
                else
                {
                    if (collider.AsGodotObject() is BuildingBatch blocks)
                        blocks.Hit(blocks.FromShape(result["shape"].AsInt32()), _damage, ToolType.None);
                    RemoveFromPeers();
                }
            }

            _lifetime += (float)delta;
            if (!_resolved && _lifetime >= 10.0f)
                RemoveFromPeers();
        }

        if (GodotObject.IsInstanceValid(this) && !IsQueuedForDeletion())
            GlobalPosition = nextPosition;
    }

    private void AlignToDirection(Vector3 direction)
    {
        if (!_orientationOffsetCaptured)
        {
            Basis initialAim = Basis.LookingAt(_direction, GetAimUp(_direction));
            _orientationOffset = initialAim.Inverse() * GlobalBasis;
            _orientationOffsetCaptured = true;
        }

        GlobalBasis = Basis.LookingAt(direction, GetAimUp(direction)) * _orientationOffset;
        _direction = direction;
    }

    private static Vector3 GetAimUp(Vector3 direction) =>
        Mathf.Abs(direction.Dot(Vector3.Up)) > 0.999f ? Vector3.Forward : Vector3.Up;

    public override void _Process(double delta)
    {
        if (!_initialized || _trailInstance == null)
            return;

        for (int i = 0; i < _trailPoints.Count; i++)
        {
            TrailPoint point = _trailPoints[i];
            point.Age += (float)delta;
            _trailPoints[i] = point;
        }

        _trailPoints.RemoveAll(point => point.Age >= TrailLifetime);
        UpdateTrailMesh();
    }

    private void CreateTrail(Shader shader)
    {
        shader ??= GD.Load<Shader>("res://VFX/SlashTrail.gdshader");
        if (shader == null)
        {
            GameLogger.Error("WeaponProjectileScene", 
                $"WeaponProjectile '{_projectile?.DisplayName}' has no trail shader and the default shader could not be loaded.");
            return;
        }

        _trailMesh = new ArrayMesh();
        _trailInstance = new MeshInstance3D
        {
            Name = "DynamicMeshTrail",
            Mesh = _trailMesh,
            MaterialOverride = new ShaderMaterial { Shader = shader }
        };
        AddChild(_trailInstance);
    }

    private void AddTrailPoint(Vector3 position)
    {
        if (_trailInstance == null)
            return;

        if (_trailPoints.Count > 0 &&
            _trailPoints[^1].Position.DistanceSquaredTo(position) < 0.0004f)
            return;

        _trailPoints.Add(new TrailPoint(position));
        if (_trailPoints.Count > MaxTrailPoints)
            _trailPoints.RemoveAt(0);
    }

    private void UpdateTrailMesh()
    {
        _trailMesh.ClearSurfaces();
        if (_trailPoints.Count < 2)
            return;

        int count = _trailPoints.Count;
        Vector3[] vertices = new Vector3[count * 2];
        Color[] colors = new Color[count * 2];
        Vector2[] uvs = new Vector2[count * 2];
        int[] indices = new int[(count - 1) * 6];
        Camera3D camera = GetViewport()?.GetCamera3D();

        for (int i = 0; i < count; i++)
        {
            TrailPoint point = _trailPoints[i];
            Vector3 tangent = GetTrailTangent(i);
            Vector3 viewDirection = camera != null
                ? camera.GlobalPosition - point.Position
                : Vector3.Up;
            Vector3 side = tangent.Cross(viewDirection);

            if (side.LengthSquared() < 0.0001f)
                side = tangent.Cross(Vector3.Up);
            if (side.LengthSquared() < 0.0001f)
                side = tangent.Cross(Vector3.Right);

            side = side.Normalized() * (TrailWidth * 0.5f);
            float age = Mathf.Clamp(point.Age / TrailLifetime, 0f, 1f);
            int vertex = i * 2;

            vertices[vertex] = ToLocal(point.Position - side);
            vertices[vertex + 1] = ToLocal(point.Position + side);
            colors[vertex] = new Color(1f, 1f, 1f, 1f - age);
            colors[vertex + 1] = colors[vertex];
            uvs[vertex] = new Vector2(age, 0f);
            uvs[vertex + 1] = new Vector2(age, 1f);
        }

        for (int i = 0; i < count - 1; i++)
        {
            int vertex = i * 2;
            int index = i * 6;
            indices[index] = vertex;
            indices[index + 1] = vertex + 1;
            indices[index + 2] = vertex + 2;
            indices[index + 3] = vertex + 1;
            indices[index + 4] = vertex + 3;
            indices[index + 5] = vertex + 2;
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Godot.Mesh.ArrayType.Max);
        arrays[(int)Godot.Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Godot.Mesh.ArrayType.Color] = colors;
        arrays[(int)Godot.Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Godot.Mesh.ArrayType.Index] = indices;
        _trailMesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, arrays);
    }

    private Vector3 GetTrailTangent(int index)
    {
        Vector3 tangent = index == 0
            ? _trailPoints[1].Position - _trailPoints[0].Position
            : index == _trailPoints.Count - 1
                ? _trailPoints[index].Position - _trailPoints[index - 1].Position
                : _trailPoints[index + 1].Position - _trailPoints[index - 1].Position;

        return tangent.LengthSquared() > 0.0001f ? tangent.Normalized() : _direction;
    }

    private void OnAreaEntered(Area3D area)
    {
        if (!_initialized || !IsServerAuthority() || area is not BoneHitbox hitbox)
            return;

        ApplyHit(hitbox);
    }

    private void ApplyHit(BoneHitbox hitbox)
    {
        if (_resolved)
            return;

        PhysicsBody3D target = hitbox.TargetEntity;
        if (target == null || target == _attacker || target.State().Health == null ||
            target.State().Health.CurrentHealth <= 0)
            return;
        if (_attacker is Player && target is Player && !WorldSaveStore.FriendlyFireEnabled)
            return;

        target.State().Health.TakeDamageFrom(_attacker, _damage);
        InventoryService.Instance?.Publish();
        RemoveFromPeers();
    }

    private void RemoveFromPeers()
    {
        if (_resolved)
            return;
        _resolved = true;
        if (Multiplayer.HasMultiplayerPeer())
            Rpc(nameof(RemoveProjectile), Name);
        else
            QueueFree();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true,
        TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void RemoveProjectile(string projectileName)
    {
        if (Multiplayer.HasMultiplayerPeer())
        {
            long sender = Multiplayer.GetRemoteSenderId();
            if (sender != 0 && sender != 1)
                return;
        }

        if (Name == projectileName)
            QueueFree();
    }

    private bool IsServerAuthority() =>
        !Multiplayer.HasMultiplayerPeer() || Multiplayer.IsServer();
}
