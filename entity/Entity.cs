using Godot;

public partial class Entity : CharacterBody3D
{
	[Export] public bool ApplyGravity = true;
	public enum Dispawn
	{
		Cant = 0,
		TimeAndDistance = 1,
		IfHasNotCollected = 2
	}

	internal EntityState StateData { get; } = new();
	public HealthComponent Health => StateData.Health;
	[Export] public Dispawn dispawn { get => StateData.dispawn; set => StateData.dispawn = value; }
	[Export] public string DisplayName { get => StateData.DisplayName; set => StateData.DisplayName = value; }
	[ExportGroup("AI")]
	[Export] public TaskData Task { get => StateData.Task; set => StateData.Task = value; }
	public Node3D CurrentTaskOwner { get => StateData.CurrentTaskOwner; set => StateData.CurrentTaskOwner = value; }
	public TaskData GetTask() => StateData.GetTask();
	public void RefreshDisplayName() => StateData.RefreshDisplayName();
	public override void _Ready() => StateData.Bind(this, OnDied);

	public virtual void OnDied()
	{
		WorldSaveStore.MarkEntityDead(this);
		QueueFree();
	}

	// Spawn candidates are not in the scene tree yet.
	public virtual bool can_spawn(NetworkManager world, Vector3 position) => true;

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
}
