using Godot;

public partial class Player
{
    [Export] public PackedScene DeathScreenScene { get; set; }
    internal const int RespawnDelay = 9;
    public bool AwaitingRespawn { get; private set; }
    internal Vector3 RespawnPosition { get; private set; }
    private Transform3D _cameraLocal;
    private DeathScreen _deathScreen;

    public override void OnDied()
    {
        if (AwaitingRespawn) return;
        AwaitingRespawn = true;
        var world = GetTree().CurrentScene as NetworkManager;
        RespawnPosition = world?.FreshSpawnPosition(GetMultiplayerAuthority()) ?? GlobalPosition;
        SetPhysicsProcess(false);
        SetProcess(false);
        SetProcessInput(false);
        if (playerInputComponent.HasInputAuthority)
        {
            CloseConsole();
            if (_pauseMenu?.IsOpen == true) _pauseMenu.Toggle();
            if (States.Current is PlayerStateMachine.State.Inventory or PlayerStateMachine.State.Chest
                or PlayerStateMachine.State.Trading) CloseInventory();
            _buildMenu?.Hide();
            _buildingController.Clear();
            _bowController.Cancel();
            playerInputComponent.SetInputEnabled(false);
            GetNode<Control>("UI").Hide();
            _cameraLocal = _camera.Transform;
            _camera.GetParent().ProcessMode = ProcessModeEnum.Disabled;
            _camera.TopLevel = true;
            _deathScreen.Play();
        }
        States.Transition(PlayerStateMachine.State.Disabled);
        PlayDeathAnimation();
        PlayDeathDissolve();
        if (Multiplayer.IsServer()) world?.ScheduleRespawn(this);
    }

    internal void Respawn(Vector3 position)
    {
        GlobalPosition = position;
        Velocity = Vector3.Zero;
        AwaitingRespawn = false;
        Health.SetReplicatedHealth(Health.MaxHealth);
        ResumeAnimation();
        PlayAppearanceDissolve();
        States.Transition(PlayerStateMachine.State.Locomotion);
        SetProcess(true);
        SetProcessInput(true);
        if (playerInputComponent.HasInputAuthority)
        {
            _camera.TopLevel = false;
            _camera.Transform = _cameraLocal;
            _camera.GetParent().ProcessMode = ProcessModeEnum.Inherit;
            _deathScreen.Reset();
            GetNode<Control>("UI").Show();
            playerInputComponent.SetInputEnabled(true);
            SetPhysicsProcess(true);
        }
        ResetPhysicsInterpolation();
    }

}
