using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

public sealed class PlayerBuildingController
{
    private const float RotationStep = Mathf.Pi / 6.0f;
    private const float SnapMinimumLockDuration = 0.4f;

    private Player _player;
    private Camera3D _camera;
    private BuildingRecipe _selectedBuilding;
    private Node3D _ghost;
    private float _rotation;
    private float _snapLockRemaining;
    private bool _snapLocked;
    private bool _snapInputMoved;
    private bool _snapOverlapsInitialized;
    private readonly HashSet<(ulong GhostAreaId, ulong BuildingAreaId)> _snapOverlaps = new();

    public bool IsActive => _selectedBuilding != null;
    public BuildingRecipe SelectedBuilding => _selectedBuilding;
    public Node3D Ghost => _ghost;

    public void Configure(Player player, Camera3D camera)
    {
        _player = player;
        _camera = camera;
    }

    public void Select(BuildingRecipe recipe)
    {
        GameLogger.Info("PlayerBuildingController", $"[BuildDebug][Select] requested='{recipe?.DisplayName ?? "<null>"}', " +
            $"scene={recipe?.BuildingScene?.ResourcePath ?? "<null>"}, state={_player.States.Current}, " +
            $"inputEnabled={_player.playerInputComponent?.IsInputEnabled}, affordable={CanAfford(recipe)}.");
        if (_player.States.Current != PlayerStateMachine.State.BuildMenu || recipe?.BuildingScene == null)
        {
            GameLogger.Warning("PlayerBuildingController", "Cannot select building recipe: menu is closed or the recipe has no scene.");
            return;
        }

        try
        {
            _player.HideBuildMenuForPlacement();
            _selectedBuilding = recipe;
            _rotation = 0;
            // Return control as soon as the menu selection is accepted. A bad
            // building scene must not leave the player stuck in BuildMenu.
            _player.States.Transition(PlayerStateMachine.State.Locomotion);
            _player.playerInputComponent.SetInputEnabled(true);
            if (!CreateGhost())
            {
                _selectedBuilding = null;
                return;
            }
        }
        catch (Exception exception)
        {
            ClearGhost();
            _selectedBuilding = null;
            _player.States.Transition(PlayerStateMachine.State.Locomotion);
            GameLogger.Error("PlayerBuildingController",
                $"[BuildDebug][Select] exception while selecting '{recipe.DisplayName}': {exception}");
        }
    }

    public void Update(float delta)
    {
        if (!GodotObject.IsInstanceValid(_ghost) || _selectedBuilding == null)
            return;
        if (!CanAfford(_selectedBuilding))
        {
            GameLogger.Info("PlayerBuildingController",
                $"[BuildDebug][Ghost] removed because materials are exhausted for '{_selectedBuilding.DisplayName}'.");
            ClearGhost();
            return;
        }

        if (_snapLocked)
        {
            _snapLockRemaining = Mathf.Max(0, _snapLockRemaining - delta);
            if (_snapLockRemaining <= 0 && _player.playerInputComponent.Movement != Vector2.Zero)
                _snapInputMoved = true;

            if (_snapLockRemaining > 0 || !_snapInputMoved)
                return;

            _snapLocked = false;
        }

        Vector3 origin = _camera.GlobalPosition;
        Vector3 direction = -_camera.GlobalTransform.Basis.Z;
        Vector3 target = origin + direction * 5.0f;
        var query = PhysicsRayQueryParameters3D.Create(origin, target);
        query.Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() };
        var hit = _player.GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count > 0)
            target = (Vector3)hit["position"];
        else
            target = origin + direction * 5.0f;
        Vector3 offset = target - origin;
        if (offset.Length() < 0.6f)
            target = origin + direction * 0.6f;

        var groundQuery = PhysicsRayQueryParameters3D.Create(target + Vector3.Up * 8f, target - Vector3.Up * 30f);
        groundQuery.Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() };
        var groundHit = _player.GetWorld3D().DirectSpaceState.IntersectRay(groundQuery);
        if (groundHit.Count > 0)
            target = (Vector3)groundHit["position"];
        else
            target.Y = _player.GlobalPosition.Y - 1.0f;

        _ghost.GlobalRotation = new Vector3(0, _rotation, 0);
        Node3D pivot = _ghost.GetNode<Node3D>("Pivot");
        pivot.Rotation = new Vector3(
            pivot.Rotation.X,
            Mathf.Wrap(_player.BuildViewYaw - _rotation, -Mathf.Pi, Mathf.Pi),
            pivot.Rotation.Z);
        Node3D startPoint = _ghost.GetNodeOrNull<Node3D>("Pivot/StartPoint");
        Vector3 startPointOffset = startPoint != null
            ? startPoint.GlobalPosition - _ghost.GlobalPosition
            : Vector3.Zero;
        _ghost.GlobalPosition = target - startPointOffset;
        TrySnap();
    }

    public void NotifyMouseMotion(Vector2 motion)
    {
        if (_snapLocked && _snapLockRemaining <= 0 && motion != Vector2.Zero)
            _snapInputMoved = true;
    }

    public void Rotate(int direction)
    {
        if (_snapLocked)
        {
            _snapLockRemaining = 0;
            _snapInputMoved = true;
        }

        _rotation = Mathf.Wrap(_rotation + RotationStep * direction, -Mathf.Pi, Mathf.Pi);
    }

    public void OnEquipmentChanged()
    {
        if (!IsActive || _player.EquippedHandItem is Hammer)
            return;

        GameLogger.Info("PlayerBuildingController",
            "[BuildDebug][Ghost] placement cancelled because the hammer was unequipped.");
        Clear();
    }

    public bool CanAfford(BuildingRecipe recipe) => recipe?.Costs?.All(cost =>
        cost?.Item != null && cost.ItemCount > 0 &&
        _player.Inventory?.Slots?.Where(stack => stack?.Item != null && Player.SameItem(stack.Item, cost.Item))
            .Sum(stack => stack.ItemCount) >= cost.ItemCount) == true;

    public void Clear()
    {
        ClearGhost();
        _selectedBuilding = null;
    }

    private void ClearGhost()
    {
        if (GodotObject.IsInstanceValid(_ghost))
            _ghost.QueueFree();
        _ghost = null;
        _snapLocked = false;
        _snapInputMoved = false;
        _snapLockRemaining = 0;
        _snapOverlaps.Clear();
        _snapOverlapsInitialized = false;
    }

    private bool CreateGhost()
    {
        GameLogger.Info("PlayerBuildingController", "[BuildDebug][Ghost] step=clear-previous");
        ClearGhost();
        if (_selectedBuilding?.BuildingScene == null)
            return false;

        GameLogger.Info("PlayerBuildingController",
            $"[BuildDebug][Ghost] step=instantiate scene={_selectedBuilding.BuildingScene.ResourcePath}");
        _ghost = _selectedBuilding.BuildingScene.Instantiate<Node3D>();
        if (_ghost == null)
        {
            GameLogger.Error("PlayerBuildingController", "[BuildDebug][Ghost] Building scene failed to instantiate as Node3D.");
            return false;
        }

        if (_ghost is Entity ghostEntity)
            ghostEntity.ApplyGravity = false;
        _ghost.Name = "LocalBuildingGhost";
        _ghost.SetPhysicsProcess(false);
        var ghostMaterial = new StandardMaterial3D
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(0.4f, 0.85f, 1f, 0.5f),
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        SetGhostVisual(_ghost, ghostMaterial);

        Node3D worldParent = null;
        for (Node ancestor = _player; ancestor != null; ancestor = ancestor.GetParent())
        {
            if (ancestor is NetworkManager manager)
            {
                worldParent = manager;
                break;
            }
        }

        if (worldParent == null)
        {
            GameLogger.Error("PlayerBuildingController",
                "[BuildDebug][Ghost] Could not find NetworkManager in the player's parent chain.");
            _ghost.QueueFree();
            _ghost = null;
            return false;
        }

        worldParent.AddChild(_ghost);
        _ghost.GlobalPosition = _player.GlobalPosition + (-_camera.GlobalTransform.Basis.Z * 2.0f);
        return true;
    }

    private void TrySnap()
    {
        Node connectionMarkers = _ghost.GetNodeOrNull("ConnectionMarkers");
        if (connectionMarkers == null)
            return;

        Area3D bestGhostArea = null;
        Area3D bestConnectionArea = null;
        float bestDistanceSquared = float.MaxValue;
        var currentOverlaps = new HashSet<(ulong GhostAreaId, ulong BuildingAreaId)>();
        PhysicsDirectSpaceState3D spaceState = _player.GetWorld3D().DirectSpaceState;

        foreach (Node markerNode in connectionMarkers.GetChildren())
        {
            if (markerNode is not Area3D ghostArea)
                continue;

            var collisionShapes = new List<CollisionShape3D>();
            CollectCollisionShapes(ghostArea, collisionShapes);
            foreach (CollisionShape3D collisionShape in collisionShapes)
            {
                if (collisionShape.Shape == null)
                    continue;

                var query = new PhysicsShapeQueryParameters3D
                {
                    Shape = collisionShape.Shape,
                    Transform = collisionShape.GlobalTransform,
                    CollisionMask = ghostArea.CollisionMask,
                    CollideWithAreas = true,
                    CollideWithBodies = false,
                    Exclude = new Godot.Collections.Array<Rid> { ghostArea.GetRid() }
                };

                foreach (Godot.Collections.Dictionary overlap in spaceState.IntersectShape(query, 32))
                {
                    if (overlap["collider"].AsGodotObject() is not Area3D connectionArea ||
                        connectionArea.GetParent()?.Name != "ConnectionMarkers")
                        continue;

                    var overlapPair = (ghostArea.GetInstanceId(), connectionArea.GetInstanceId());
                    currentOverlaps.Add(overlapPair);
                    if (!_snapOverlapsInitialized || _snapOverlaps.Contains(overlapPair))
                        continue;

                    float distanceSquared = ghostArea.GlobalPosition.DistanceSquaredTo(connectionArea.GlobalPosition);
                    if (distanceSquared >= bestDistanceSquared)
                        continue;

                    bestDistanceSquared = distanceSquared;
                    bestGhostArea = ghostArea;
                    bestConnectionArea = connectionArea;
                }
            }
        }

        _snapOverlaps.Clear();
        _snapOverlaps.UnionWith(currentOverlaps);
        if (!_snapOverlapsInitialized)
        {
            _snapOverlapsInitialized = true;
            return;
        }

        if (bestConnectionArea == null)
            return;

        _ghost.GlobalPosition += bestConnectionArea.GlobalPosition - bestGhostArea.GlobalPosition;
        _snapLocked = true;
        _snapLockRemaining = SnapMinimumLockDuration;
        _snapInputMoved = false;
    }

    private static void CollectCollisionShapes(Node node, List<CollisionShape3D> shapes)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is CollisionShape3D collisionShape)
                shapes.Add(collisionShape);
            else
                CollectCollisionShapes(child, shapes);
        }
    }

    private static void SetGhostVisual(Node node, StandardMaterial3D ghostMaterial)
    {
        if (node is CollisionObject3D collision)
            collision.CollisionLayer = 0;
        if (node is CollisionShape3D shape)
            shape.Disabled = true;
        if (node is MeshInstance3D mesh)
            mesh.MaterialOverride = ghostMaterial;
        if (node is CsgShape3D csgShape)
        {
            csgShape.Set("material", ghostMaterial);
            csgShape.MaterialOverride = ghostMaterial;
        }

        foreach (Node child in node.GetChildren())
            SetGhostVisual(child, ghostMaterial);
    }
}
