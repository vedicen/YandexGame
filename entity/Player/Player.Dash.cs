using Godot;

public partial class Player
{
    [Export(PropertyHint.Range, "0.1,0.6,0.01")] public float DoubleTapWindow { get; set; } = 0.3f;
    [Export(PropertyHint.Range, "0.5,12,0.1")] public float DashDistance { get; set; } = 4;
    [Export(PropertyHint.Range, "0.05,1,0.01")] public float DashDuration { get; set; } = 0.2f;
    [Export(PropertyHint.Range, "0,3,0.01")] public float DashCooldown { get; set; } = 0.3f;
    public StaminaComponent Stamina { get; private set; }
    private ulong? _lastRunPress;
    private Vector3 _dashDirection;
    private double _dashRemaining;
    internal bool IsDashing => _dashRemaining > 0;

    internal void TickDash(double delta)
    {
        _dashRemaining -= delta;
        if (_dashRemaining < 1e-6) _dashRemaining = 0;
    }

    private void HandleRunPress()
    {
        ulong now = Time.GetTicksMsec();
        if (_lastRunPress is not ulong last || now - last > DoubleTapWindow * 1000)
        {
            _lastRunPress = now;
            return;
        }
        _lastRunPress = null;
        var input = playerInputComponent.Movement;
        Vector3 local = input == Vector2.Zero ? Vector3.Forward : new Vector3(input.X, 0, input.Y);
        Vector3 direction = Transform.Basis * local.Rotated(Vector3.Up, _cameraRotationY);
        direction.Y = 0;
        Stamina.RequestDash(direction.Normalized());
    }

    internal void BeginDash(Vector3 direction)
    {
        if (NoClip || AwaitingRespawn || (IsMultiplayerAuthority() && (!States.CanMove || !playerInputComponent.IsInputEnabled))) return;
        _dashDirection = direction;
        _dashRemaining = DashDuration;
    }

    private void CancelDash()
    {
        _lastRunPress = null;
        _dashRemaining = 0;
    }
}
