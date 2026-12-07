using System;
using System.Collections.Generic;
using Godot;

public partial class PlayerBowController : Node
{
    private Player _player;
    private Camera3D _camera;
    private RangedWeapon _chargingBow;
    private bool _isCharging;
    private float _chargeTime;
    private int _nextProjectileId;

    public bool IsCharging => _isCharging;

    public void Configure(Player player, Camera3D camera)
    {
        _player = player;
        _camera = camera;
        SetMultiplayerAuthority(player.GetMultiplayerAuthority(), true);
    }

    public void Process(RangedWeapon bow, float delta)
    {
        if (_player?.States == null)
            return;

        if (!_player.States.CanAttack)
        {
            Cancel();
            _player.playerInputComponent.ClearAttack1Events();
            return;
        }

        if (_isCharging && _chargingBow != bow)
            Cancel();

        bool attackPressed = _player.playerInputComponent.ConsumeAttack1Pressed();
        if (!_isCharging && attackPressed)
            StartCharge(bow);

        if (!_isCharging || _chargingBow != bow)
            return;

        _chargeTime += delta;
        if (_chargeTime >= bow.MaxChargeTime &&
            _player.ReplicatedBowState != "Pulled")
            _player.BroadcastBowAnimationState("Pulled", _chargeTime);

        bool attackReleased = _player.playerInputComponent.ConsumeAttack1Released();
        if (!attackReleased && _player.playerInputComponent.Attack1Held)
            return;
        if (!attackReleased)
            return;

        Release(bow);
    }

    public void Cancel()
    {
        if (!_isCharging)
            return;

        _isCharging = false;
        _chargingBow = null;
        _chargeTime = 0;
        _player?.BroadcastBowAnimationState("Idle");
    }

    private void StartCharge(RangedWeapon bow)
    {
        if (!bow.HasValidConfiguration)
        {
            GameLogger.Error("Player", $"[BowDebug] Equipped ranged weapon '{bow.DisplayName}' has invalid configuration.");
            _player.playerInputComponent.ClearAttack1Events();
            return;
        }

        if (!_player.HasProjectileInInventory(bow.RequiredProjectile))
        {
            GameLogger.Warning("Player", $"[BowDebug] Required projectile not found: player={_player.Name}, " +
                $"required={bow.RequiredProjectile?.ResourcePath ?? "<null>"}, inventory={DescribeInventory()}.");
            _player.playerInputComponent.ClearAttack1Events();
            return;
        }

        _isCharging = true;
        _chargingBow = bow;
        _chargeTime = 0;
        _player.BroadcastBowAnimationState("Pulling");
    }

    private void Release(RangedWeapon bow)
    {
        float chargeTime = _chargeTime;
        _isCharging = false;
        _chargingBow = null;
        _chargeTime = 0;

        if (chargeTime < bow.MinChargeTime)
        {
            GameLogger.Warning("Player", $"[BowDebug] Bow shot cancelled: charge={chargeTime:0.###}, minimum={bow.MinChargeTime:0.###}.");
            _player.BroadcastBowAnimationState("Idle");
            return;
        }

        _player.BroadcastBowAnimationState("Shooting");
        Vector3 direction = GetBowShotDirection();
        Marker3D projectileSpawn = _player.Equipment?.GetEquippedProjectileSpawn();
        Vector3 origin = projectileSpawn != null
            ? projectileSpawn.GlobalPosition
            : _player.GlobalPosition + Vector3.Up * 1.35f + direction * 0.8f;

        RequestBowShot(chargeTime, origin, direction);
    }

    private Vector3 GetBowShotDirection()
    {
        if (_camera == null)
            return -_player.GlobalTransform.Basis.Z.Normalized();

        Vector3 cameraDirection = -_camera.GlobalTransform.Basis.Z.Normalized();
        Vector3 horizontalDirection = new(cameraDirection.X, 0, cameraDirection.Z);
        float pitch = Mathf.Clamp(
            Mathf.Atan2(cameraDirection.Y, horizontalDirection.Length()),
            -Mathf.DegToRad(45.0f),
            Mathf.DegToRad(45.0f));

        return horizontalDirection.Normalized() * Mathf.Cos(pitch) +
            Vector3.Up * Mathf.Sin(pitch);
    }

    private string DescribeInventory()
    {
        if (_player.Inventory?.Slots == null)
            return "<inventory unavailable>";

        var contents = new List<string>();
        for (int i = _player.Inventory.FirstItemSlot; i < _player.Inventory.ItemSlotEnd; i++)
        {
            Stack stack = _player.Inventory.Slots[i];
            if (stack?.Item != null)
                contents.Add($"{stack.Item.GetType().Name}:{stack.Item.ResourcePath}x{stack.ItemCount}");
        }
        return contents.Count == 0 ? "<empty>" : string.Join(", ", contents);
    }

    private void RequestBowShot(float chargeTime, Vector3 origin, Vector3 direction)
    {
        if (!Multiplayer.HasMultiplayerPeer() || Multiplayer.IsServer())
        {
            HandleBowShotRequest(chargeTime, origin, direction, 0);
            return;
        }

        RpcId(1, nameof(ReceiveBowShotRequest), chargeTime, origin, direction);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveBowShotRequest(float chargeTime, Vector3 origin, Vector3 direction)
    {
        if (!Multiplayer.IsServer())
            return;

        long sender = Multiplayer.GetRemoteSenderId();
        if (sender != _player.GetMultiplayerAuthority())
            return;

        HandleBowShotRequest(chargeTime, origin, direction, sender);
    }

    private void HandleBowShotRequest(float chargeTime, Vector3 origin, Vector3 direction, long sender)
    {
        RangedWeapon bow = _player.Equipment?.EquippedWeapon as RangedWeapon;
        string rejectionReason = null;
        if (bow == null)
            rejectionReason = "no ranged weapon is equipped";
        else if (!bow.HasValidConfiguration)
            rejectionReason = "ranged weapon configuration is invalid";
        else if (!float.IsFinite(chargeTime) || chargeTime < bow.MinChargeTime)
            rejectionReason = $"charge time {chargeTime:0.###} is below minimum {bow.MinChargeTime:0.###}";
        else if (!IsFinite(origin) || !IsFinite(direction) || direction.LengthSquared() < 0.0001f)
            rejectionReason = "projectile origin or direction is invalid";
        else if (origin.DistanceTo(_player.GlobalPosition) > 5.0f)
            rejectionReason = "projectile origin is too far from the player";
        else if (!_player.HasProjectileInInventory(bow.RequiredProjectile))
            rejectionReason = $"required projectile '{bow.RequiredProjectile?.ResourcePath ?? "<null>"}' is not in inventory";

        if (rejectionReason != null)
        {
            RejectBowShot(sender);
            return;
        }

        if (!_player.TryConsumeProjectileFromInventory(bow.RequiredProjectile))
        {
            RejectBowShot(sender);
            return;
        }

        float clampedCharge = Mathf.Clamp(chargeTime, bow.MinChargeTime, bow.MaxChargeTime);
        float damage = clampedCharge >= bow.MaxChargeTime
            ? bow.Damage
            : bow.Damage * 0.5f +
                bow.Damage * 0.5f *
                Mathf.Clamp((clampedCharge - bow.MinChargeTime) /
                    (bow.MaxChargeTime - bow.MinChargeTime), 0, 1);

        InventoryService.Instance?.Publish();
        string projectileName = $"{_player.Name}_Arrow_{++_nextProjectileId}";
        Vector3 flightDirection = direction.Normalized();
        if (Multiplayer.HasMultiplayerPeer())
        {
            Rpc(nameof(SpawnBowProjectile), projectileName, bow.ResourcePath,
                bow.RequiredProjectile.ResourcePath, origin, flightDirection, damage);
        }
        else
        {
            _ = bow.SpawnProjectile(_player, _player.GetTree().CurrentScene, projectileName,
                bow.RequiredProjectile, origin, flightDirection, damage);
        }
    }

    private void RejectBowShot(long peerId)
    {
        if (Multiplayer.HasMultiplayerPeer() && peerId > 1)
            RpcId(peerId, nameof(ReceiveBowShotRejected));
        else
            _player.BroadcastBowAnimationState("Idle");
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveBowShotRejected()
    {
        if (Multiplayer.HasMultiplayerPeer() && Multiplayer.GetRemoteSenderId() != 1)
            return;

        Cancel();
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true,
        TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void SpawnBowProjectile(
        string projectileName,
        string weaponResourcePath,
        string projectileResourcePath,
        Vector3 origin,
        Vector3 direction,
        float damage)
    {
        RangedWeapon bow = GD.Load<RangedWeapon>(weaponResourcePath);
        WeaponProjectile projectile = GD.Load<WeaponProjectile>(projectileResourcePath);
        if (bow == null || bow.ProjectileScene == null || projectile?.Model == null)
            return;

        _ = bow.SpawnProjectile(_player, _player.GetTree().CurrentScene, projectileName,
            projectile, origin, direction, damage);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
