using Godot;

public partial class StaminaComponent : Node
{
    [Export(PropertyHint.Range, "1,12,1")] public int Capacity { get; set; } = 3;
    [Export(PropertyHint.Range, "0.1,30,0.1")] public float RechargeSeconds { get; set; } = 4;
    public int Charges { get; private set; }
    public float Progress => Mathf.Clamp((float)(_elapsed / RechargeSeconds), 0, 1);
    private double _elapsed;
    private double _cooldown;
    private Player _player;

    public override void _Ready()
    {
        _player = GetParent<Player>();
        Refill();
    }

    internal void Refill()
    {
        Charges = Capacity;
        _elapsed = _cooldown = 0;
        SetPhysicsProcess(false);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_player.AwaitingRespawn) return;
        // Remote players don't run movement physics on the server.
        if (_player.IsDashing && !IsMultiplayerAuthority()) _player.TickDash(delta);
        _cooldown -= delta;
        if (Charges < Capacity)
        {
            _elapsed += delta;
            if (_elapsed + 1e-8 >= RechargeSeconds && Multiplayer.IsServer())
            {
                Charges++;
                _elapsed = Charges == Capacity ? 0 : Mathf.Max(0, _elapsed - RechargeSeconds);
                Publish(Vector3.Zero);
            }
        }
        if (Charges == Capacity && _cooldown <= 0) SetPhysicsProcess(false);
    }

    internal void RequestDash(Vector3 direction)
    {
        if (Charges == 0) return;
        if (Multiplayer.IsServer()) TryDash(direction);
        else RpcId(1, nameof(TryDash), direction);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void TryDash(Vector3 direction)
    {
        if (!Multiplayer.IsServer() || _player.AwaitingRespawn || Charges == 0 || _cooldown > 1e-6 ||
            !direction.IsFinite() || !direction.IsNormalized() || direction.Y != 0) return;
        Charges--;
        _cooldown = Mathf.Max(_player.DashDuration, _player.DashCooldown);
        SetPhysicsProcess(true);
        Publish(direction);
    }

    // Only the owner drives movement. Other peers already receive the player transform.
    private void Publish(Vector3 direction)
    {
        int owner = GetMultiplayerAuthority();
        if (owner != 1)
            RpcId(owner, nameof(ReceiveStamina), Charges, _elapsed, direction);
        if (direction != Vector3.Zero)
            _player.BeginDash(direction);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ReceiveStamina(int charges, double elapsed, Vector3 direction)
    {
        if (Multiplayer.GetRemoteSenderId() != 1 || !IsMultiplayerAuthority()) return;
        Charges = charges;
        _elapsed = elapsed;
        SetPhysicsProcess(Charges < Capacity);
        if (direction != Vector3.Zero) _player.BeginDash(direction);
    }
}
