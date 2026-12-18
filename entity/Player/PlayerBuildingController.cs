using System;
using System.Collections.Generic;
using Godot;

public sealed class PlayerBuildingController
{
    private const float RotationStep = Mathf.Pi / 6.0f;
    private const float SnapMinimumLockDuration = 0.4f;

    private Player _player;
    private Camera3D _camera;
    private Blueprint _selectedBuilding;
    private Node3D _ghost;
    private Node3D _pivot;
    private Node3D _startPoint;
    private float _rotation;
    private float _snapLockRemaining;
    private bool _snapLocked;
    private bool _snapInputMoved;
    private readonly HashSet<(ulong GhostAreaId, ulong BuildingAreaId)> _snapOverlaps = new();

    public bool IsActive => _selectedBuilding != null;
    public Blueprint SelectedBuilding => _selectedBuilding;
    public Node3D Ghost => _ghost;

    public void Configure(Player player, Camera3D camera)
    {
        _player = player;
        _camera = camera;
    }

    public void Select(Blueprint recipe)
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

        Vector3 target = FindPlacementTarget();

        _ghost.GlobalRotation = new Vector3(0, _rotation, 0);
        if (GodotObject.IsInstanceValid(_pivot))
        {
            Vector3 rotation = _pivot.Rotation;
            rotation.Y = Mathf.Wrap(_player.BuildViewYaw - _rotation, -Mathf.Pi, Mathf.Pi);
            _pivot.Rotation = rotation;
        }
        Vector3 startPointOffset = GodotObject.IsInstanceValid(_startPoint)
            ? _startPoint.GlobalPosition - _ghost.GlobalPosition
            : Vector3.Zero;
        _ghost.GlobalPosition = target - startPointOffset;
        TrySnap();
    }

    private Vector3 FindPlacementTarget()
    {
        Vector3 origin = _camera.GlobalPosition;
        Vector3 direction = -_camera.GlobalTransform.Basis.Z;
        Vector3 target = origin + direction * 5f;
        var space = _player.GetWorld3D().DirectSpaceState;
        var query = PhysicsRayQueryParameters3D.Create(origin, target);
        query.Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() };
        var hit = space.IntersectRay(query);
        if (hit.Count > 0)
        {
            target = (Vector3)hit["position"];
            if (((Vector3)hit["normal"]).Y > 0.5f)
                return target;

            // Stay on the visible side of a wall or ceiling when looking for the floor.
            target = target.MoveToward(origin, 0.02f);
        }

        query.From = target;
        query.To = target + Vector3.Down * 30f;
        var ground = space.IntersectRay(query);
        if (ground.Count > 0)
            return (Vector3)ground["position"];

        target.Y = _player.GlobalPosition.Y - 1f;
        return target;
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

    public bool CanAfford(Blueprint recipe) => recipe?.CanAfford(_player.Inventory) == true;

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
        _pivot = null;
        _startPoint = null;
        _snapLocked = false;
        _snapInputMoved = false;
        _snapLockRemaining = 0;
        _snapOverlaps.Clear();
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
        _pivot = _ghost.GetNodeOrNull<Node3D>("Pivot");
        _startPoint = _pivot?.GetNodeOrNull<Node3D>("StartPoint");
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
        float bestDistanceSquared = 0.9f * 0.9f;
        NetworkManager manager = null;
        for (Node ancestor = _player; ancestor != null; ancestor = ancestor.GetParent())
        {
            if (ancestor is NetworkManager networkManager)
            {
                manager = networkManager;
                break;
            }
        }
        if (manager?.BuildingsContainer == null)
            return;

        foreach (Node markerNode in connectionMarkers.GetChildren())
        {
            if (markerNode is not Area3D ghostArea)
                continue;

            foreach (Node candidate in manager.BuildingsContainer.GetChildren())
            {
                if (candidate is not Node3D building || building == _ghost)
                    continue;

                Node buildingMarkers = building.GetNodeOrNull("ConnectionMarkers");
                if (buildingMarkers == null)
                    continue;

                foreach (Node targetNode in buildingMarkers.GetChildren())
                {
                    if (targetNode is not Area3D connectionArea)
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

        if (bestConnectionArea == null)
            return;

        _ghost.GlobalPosition += bestConnectionArea.GlobalPosition - bestGhostArea.GlobalPosition;
        _snapLocked = true;
        _snapLockRemaining = SnapMinimumLockDuration;
        _snapInputMoved = false;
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
