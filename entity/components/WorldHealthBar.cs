using Godot;

public partial class WorldHealthBar : Node3D
{
    private HealthComponent _health;
    private PhysicsBody3D _entity;
    private ProgressBar _bar;
    private Sprite3D _sprite;
    private Label _nameLabel;

    public override void _Ready()
    {
        SubViewport viewport = GetNode<SubViewport>("Viewport");
        _sprite = GetNode<Sprite3D>("Sprite");
        _sprite.Texture = viewport.GetTexture();
        _bar = GetNode<ProgressBar>("Viewport/HealthBar");
        _nameLabel = GetNode<Label>("Viewport/NameLabel");
        _nameLabel.AutoTranslateMode = AutoTranslateModeEnum.Disabled;
        _sprite.Visible = false;
    }

    public void Bind(HealthComponent health, PhysicsBody3D entity)
    {
        _health = health;
        _entity = entity;
        if (_bar == null)
            Callable.From(UpdateFromHealth).CallDeferred();
        _health.HealthChanged += UpdateHealth;
        UpdateHealth(_health.CurrentHealth, _health.MaxHealth);
        RefreshDisplayName();
    }

    public override void _ExitTree()
    {
        if (_health != null && GodotObject.IsInstanceValid(_health))
            _health.HealthChanged -= UpdateHealth;
    }

    private void UpdateFromHealth()
    {
        if (_health != null && GodotObject.IsInstanceValid(_health))
            UpdateHealth(_health.CurrentHealth, _health.MaxHealth);
    }

    private void UpdateHealth(float current, float maximum)
    {
        if (_bar == null)
            return;
        _bar.MaxValue = maximum;
        _bar.Value = current;
        if (!_health.HideHealthBar && current < maximum)
            _sprite.Visible = true;
        else if (_health.HideHealthBar)
            RefreshDisplayName();
    }

    public void RefreshDisplayName()
    {
        if (_nameLabel == null)
            return;

        bool isLocalPlayer = _entity is Player player &&
            player.playerInputComponent?.HasInputAuthority == true;
        bool canShowName = _health?.ToDisplayName == true &&
            !isLocalPlayer &&
            _entity != null &&
            NicknameManager.IsValidNickname(_entity.State().DisplayName);

        _nameLabel.Text = canShowName ? _entity.State().DisplayName : "";
        _nameLabel.Visible = canShowName;
        _sprite.Visible = canShowName || (!_health.HideHealthBar && _health.CurrentHealth < _health.MaxHealth);
    }
}
