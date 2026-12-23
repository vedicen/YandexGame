using Godot;

public partial class StaticEntity : StaticBody3D
{
	internal EntityState StateData { get; } = new();
	public HealthComponent Health => StateData.Health;
	[Export] public Entity.Dispawn dispawn { get => StateData.dispawn; set => StateData.dispawn = value; }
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
}
