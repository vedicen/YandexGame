using Godot;

[GlobalClass]
public partial class BaseHarvest : MeshInstance3D
{
	[ExportGroup("Добыча")]
	[Export] public ToolType RequiredTool { get; set; } = ToolType.Axe;
	[Export] public float Health { get; set; } = 40;
	[Export] public Item Drop { get; set; }
	[Export] public int MinDrop { get; set; } = 3;
	[Export] public int MaxDrop { get; set; } = 4;

	[ExportGroup("Восстановление")]
	[Export] public PackedScene Stump { get; set; }
	[Export] public float RegrowthDays { get; set; }

	[ExportGroup("Эффекты")]
	[Export] public Texture2D BreakParticleTexture { get; set; }

	[ExportGroup("Поведение")]
	[Export] public CSharpScript BatchScript { get; set; } = GD.Load<CSharpScript>("res://scenes/harvest/HarvestBatch.cs");
}
