using Godot;
using Dispawn = Entity.Dispawn;

internal static class EntityBody
{
	public static EntityState State(this PhysicsBody3D body) => body switch
	{
		Entity actor => actor.StateData,
		StaticEntity prop => prop.StateData,
		_ => null
	};
}

// Shared gameplay state, independent of how the body moves.
internal sealed class EntityState
{
	private PhysicsBody3D _body;
	public HealthComponent Health { get; private set; }
	private Dispawn _dispawn;
	public Dispawn dispawn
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
			foreach (var child in _body.GetChildren())
			{
				if (child is not InventoryComponent inventory) continue;
				foreach (var stack in inventory.Slots)
					if (stack is { Item: not null, ItemCount: > 0, Collected: > 0 }) return;
			}
		}
		_body.QueueFree();
	}

	private string _displayName = "";
	public string DisplayName
	{
		get => _displayName;
		set
		{
			_displayName = NicknameManager.Normalize(value);
			RefreshDisplayName();
		}
	}

	public TaskData Task { get; set; }
	public Node3D CurrentTaskOwner;
	public TaskData GetTask()
	{
		return Task?.State == TaskData.TaskStates.Required ? Task : null;
	}

	public void Bind(PhysicsBody3D body, HealthComponent.DiedEventHandler onDied)
	{
		_body = body;
		_body.AddToGroup("entities");
		Health = _body.GetNodeOrNull<HealthComponent>("HealthComponent");

		if (Health != null)
		{
			Health.Died += onDied;
			Callable.From(CreateHealthHitboxIfNeeded).CallDeferred();
			CreateHealthBar();
		}
	}

	private void CreateHealthBar()
	{
		if ((!Health.HideHealthBar || Health.ToDisplayName) == false ||
			(_body is Player player && player.playerInputComponent?.HasInputAuthority == true))
			return;

		PackedScene scene = GD.Load<PackedScene>("res://entity/components/WorldHealthBar.tscn");
		WorldHealthBar worldBar = scene?.Instantiate<WorldHealthBar>();
		if (worldBar == null)
		{
			GameLogger.Error("Entity", $"Entity '{_body.Name}': could not load WorldHealthBar scene.");
			return;
		}

		Health.AddChild(worldBar);
		worldBar.Bind(Health, _body);
	}

	public void RefreshDisplayName()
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
		if (!GodotObject.IsInstanceValid(_body) || _body.IsQueuedForDeletion() ||
			Health == null || HasBoneHitbox(_body))
			return;

		CollisionShape3D collisionShape = _body.GetNodeOrNull<CollisionShape3D>("CollisionShape3D");
		if (collisionShape?.Shape == null)
			return;

		var hitbox = new BoneHitbox { Name = "HealthHitbox" };
		hitbox.Initialize(_body, "body", collisionShape.Shape, collisionShape.Transform);
		_body.AddChild(hitbox);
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
}
