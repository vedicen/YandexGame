using Godot;

[GlobalClass]
public partial class HarvestData : Resource
{
	[Export] public ToolType RequiredTool { get; set; } = ToolType.Axe;
	[Export] public float Health { get; set; } = 40;
	[Export] public Item Drop { get; set; }
	[Export] public int MinDrop { get; set; } = 3;
	[Export] public int MaxDrop { get; set; } = 4;
	[Export] public PackedScene Stump { get; set; }
	[Export] public float RegrowthDays { get; set; } = 3;
	[Export] public bool Falls { get; set; } = true;
}
