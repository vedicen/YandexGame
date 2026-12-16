using Godot;

[GlobalClass]
public partial class BaseHarvest : HarvestSource
{
	[ExportGroup("Разрушение")]
	[Export] public ToolType RequiredTool { get; set; } = ToolType.Axe;
	[Export] public float Health { get; set; } = 40;
	[Export] public PackedScene Stump { get; set; }

	[ExportGroup("Эффекты")]
	[Export] public Texture2D BreakParticleTexture { get; set; }

	[ExportGroup("Поведение")]
	[Export] public CSharpScript BatchScript { get; set; } = GD.Load<CSharpScript>("res://scenes/harvest/HarvestBatch.cs");
}
