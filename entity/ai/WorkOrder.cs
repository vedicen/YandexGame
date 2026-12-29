using Godot;

public enum TaskPriority { Lowest, Low, Medium, High, Highest }

[GlobalClass]
public partial class WorkOrder : Resource
{
    public enum Goal { Build, Deliver, Acquire }
    [Export] public Goal Objective { get; set; }
    [Export] public TaskPriority Priority { get; set; } = TaskPriority.Medium;
    [Export] public Item Item { get; set; }
    [Export] public int Amount { get; set; } = 1;
    [Export] public PackedScene Layout { get; set; }
    [Export] public Hammer Hammer { get; set; }
    [Export] public Godot.Collections.Array<Blueprint> Parts { get; set; } = new();
}
