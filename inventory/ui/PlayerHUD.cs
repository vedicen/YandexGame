using Godot;

public partial class PlayerHUD : Control
{
    [Export] public PackedScene HotbarSlotScene { get; set; }

    public Player Player { get; set; }

    private ResourceBar _healthBar;
    private ResourceBar _staminaBar;
    private Label _healthText;

    public override void _Ready()
    {
        _healthBar = GetNode<ResourceBar>("TopRight/HealthBar");
        _staminaBar = GetNode<ResourceBar>("TopRight/StaminaBar");
        _healthText = GetNode<Label>("TopRight/HealthBar/HealthText");
        Player.Health.HealthChanged += UpdateHealth;
        Player.States.Changed += OnPlayerStateChanged;
        OnPlayerStateChanged(Player.States.Current);
        UpdateHealth(Player.Health.CurrentHealth, Player.Health.MaxHealth);

        HBoxContainer bar = GetNode<HBoxContainer>("BottomCenter/Hotbar");
        for (int i = 0; i < 4; i++)
        {
            HotbarSlot slot = HotbarSlotScene.Instantiate<HotbarSlot>();
            slot.HideWhenEmpty = true;
            bar.AddChild(slot);
            slot.Bind(Player, i);
        }
    }

    public override void _ExitTree()
    {
        if (Player != null && GodotObject.IsInstanceValid(Player?.Health))
        {
            Player.Health.HealthChanged -= UpdateHealth;
            if (GodotObject.IsInstanceValid(Player.States))
                Player.States.Changed -= OnPlayerStateChanged;
        }
    }

    private void OnPlayerStateChanged(PlayerStateMachine.State state) =>
        Visible = state == PlayerStateMachine.State.Locomotion;

    public override void _Process(double delta)
    {
        var health = Player.Health;
        _healthBar.UpdateBar(health.CurrentHealth, health.MaxHealth, Player.Attributes.RegenPreview(delta));
        var stamina = Player.Stamina;
        _staminaBar.UpdateBar(stamina.Charges, stamina.Capacity, stamina.Progress, stamina.Capacity);
    }

    private void UpdateHealth(float current, float maximum)
    {
        _healthText.Text = $"{Mathf.CeilToInt(current)} / {Mathf.CeilToInt(maximum)}";
    }
}
