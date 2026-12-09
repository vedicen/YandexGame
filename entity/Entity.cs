using Godot;
using System;

public partial class Entity : CharacterBody3D
{
	private Label3D _displayNameLabel;
	public HealthComponent Health { get; private set; }
	[Export] public bool ApplyGravity = true;
	private string _displayName = "";
	[Export]
	public string DisplayName
	{
		get => _displayName;
		set
		{
			_displayName = NicknameManager.Normalize(value);
			RefreshDisplayName();
		}
	}

    [ExportGroup("AI")]
    [Export] public TaskData Task { get; set; } = null;
    public Node3D CurrentTaskOwner;
	

	public TaskData GetTask()
	{
		return Task?.State == TaskData.TaskStates.Required ? Task : null;
	}

	protected virtual bool HandlesMovement => false;

	public override void _PhysicsProcess(double delta)
	{
		if (ApplyGravity)
		{
			Vector3 velocity = Velocity;
			Velocity = new Vector3(
				velocity.X,
				IsOnFloor() ? 0 : velocity.Y + GetGravity().Y * (float)delta,
				velocity.Z);
			if (!HandlesMovement)
				MoveAndSlide();
		}
		base._PhysicsProcess(delta);
	}

	public override void _Ready()
	{
		AddToGroup("entities");
		Health = GetNodeOrNull<HealthComponent>("HealthComponent");

		if (Health != null)
		{
			Health.Died += OnDied;
			Callable.From(CreateHealthHitboxIfNeeded).CallDeferred();
			CreateHealthBar();
			CreateDisplayNameLabel();
		}
	}

	private void CreateDisplayNameLabel()
	{
		_displayNameLabel = new Label3D
		{
			Name = "DisplayName",
			Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
			NoDepthTest = true,
			FontSize = 32,
			OutlineSize = 8,
			Position = new Vector3(0, 0.55f, 0)
		};
		Health.AddChild(_displayNameLabel);
		UpdateDisplayNameLabel();
	}

	private void UpdateDisplayNameLabel()
	{
		if (_displayNameLabel == null || Health == null)
			return;

		bool isLocalPlayer = this is Player player &&
			player.playerInputComponent?.HasInputAuthority == true;
		_displayNameLabel.Text = isLocalPlayer ? "" : DisplayName;
		_displayNameLabel.Visible = Health.ToDisplayName &&
			!isLocalPlayer &&
			!string.IsNullOrWhiteSpace(DisplayName);
	}

	public void RefreshDisplayName()
	{
		UpdateDisplayNameLabel();
		RefreshHealthBarDisplayName();
	}

	private void CreateHealthBar()
	{
		if ((!Health.HideHealthBar || Health.ToDisplayName) == false ||
			(this is Player player && player.playerInputComponent?.HasInputAuthority == true))
			return;

		PackedScene scene = GD.Load<PackedScene>("res://entity/components/WorldHealthBar.tscn");
		WorldHealthBar worldBar = scene?.Instantiate<WorldHealthBar>();
		if (worldBar == null)
		{
			GameLogger.Error("Entity", $"Entity '{Name}': could not load WorldHealthBar scene.");
			return;
		}

		Health.AddChild(worldBar);
		worldBar.Bind(Health, this);
	}

	private void RefreshHealthBarDisplayName()
	{
		if (Health == null)
			return;

		foreach (Node child in Health.GetChildren())
		{
			if (child is WorldHealthBar worldBar)
				worldBar.RefreshDisplayName();
		}
	}

	private void CreateHealthHitboxIfNeeded()
	{
		if (!GodotObject.IsInstanceValid(this) || IsQueuedForDeletion() ||
			Health == null || HasBoneHitbox(this))
			return;

		CollisionShape3D collisionShape = GetNodeOrNull<CollisionShape3D>("CollisionShape3D");
		if (collisionShape?.Shape == null)
			return;

		var hitbox = new BoneHitbox { Name = "HealthHitbox" };
		hitbox.Initialize(this, "body", collisionShape.Shape, collisionShape.Transform);
		AddChild(hitbox);
	}

	private static bool HasBoneHitbox(Node node)
	{
		foreach (Node child in node.GetChildren())
		{
			if (child is BoneHitbox || HasBoneHitbox(child))
				return true;
		}

		return false;
	}

	public virtual void OnDied()

	{
		WorldSaveStore.MarkEntityDead(this);
		QueueFree(); // Удаляем объект из сцены при смерти
		// Базовая логика смерти (например, проигрывание эффекта или QueueFree)
	}
}
