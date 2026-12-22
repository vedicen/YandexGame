using Godot;
using System;

public partial class Entity : CharacterBody3D
{
	public HealthComponent Health { get; private set; }
	[Export] public bool ApplyGravity = true;
	public enum Dispawn
	{
		Cant = 0,
		TimeAndDistance = 1,
		IfHasNotCollected = 2
	}

	private Dispawn _dispawn;
	[Export] public Dispawn dispawn
	{
		get => _dispawn;
		set
		{
			if (_dispawn != value) _secondsAway = 0;
			_dispawn = value;
		}
	}
	private const double DespawnDelay = 180;
	private double _secondsAway;

	internal void UpdateDespawn(bool nearby, double seconds)
	{
		if (nearby || dispawn == Dispawn.Cant)
		{
			_secondsAway = 0;
			return;
		}

		_secondsAway += seconds;
		if (_secondsAway < DespawnDelay) return;
		if (dispawn == Dispawn.IfHasNotCollected)
		{
			// EquipmentComponent stores the held item, backpack and armor in one array.
			foreach (var child in GetChildren())
			{
				if (child is not InventoryComponent inventory) continue;
				foreach (var stack in inventory.Slots)
					if (stack is { Item: not null, ItemCount: > 0, Collected: > 0 }) return;
			}
		}
		QueueFree();
	}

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

	// Spawn candidates are not in the scene tree yet.
	public virtual bool can_spawn(NetworkManager world, Vector3 position) => true;
	

	public TaskData GetTask()
	{
		return Task?.State == TaskData.TaskStates.Required ? Task : null;
	}

	protected virtual bool HandlesMovement => false;
	protected virtual void MoveEntity() => MoveAndSlide();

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
				MoveEntity();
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
		}
	}

	public void RefreshDisplayName()
	{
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
