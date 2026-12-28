using Godot;

[GlobalClass]
public partial class HarvestSource : InstanceSource
{
	[ExportGroup("Добыча")]
	[Export] public Item Drop { get; set; }
	[Export(PropertyHint.Range, "1,999")] public int MinDrop { get; set; } = 1;
	[Export(PropertyHint.Range, "1,999")] public int MaxDrop { get; set; } = 1;

	[ExportGroup("Восстановление")]
	[Export(PropertyHint.Range, "0,365,0.1")] public float RegrowthDays { get; set; }
	[Export(PropertyHint.Range, "0,100,1")] public int RequiredStandingTrees { get; set; }
	[Export(PropertyHint.Range, "0.1,100,0.1")] public float TreeSearchRadius { get; set; } = 10f;

	// Terrain generation frees the scene template after configuring each batch.
	internal RegrowthRule Rule => new(RequiredStandingTrees, TreeSearchRadius);
}

internal readonly record struct RegrowthRule(int RequiredTrees, float Radius)
{
	public bool Allows(HarvestSystem system, Vector3 position) =>
		RequiredTrees <= 0 || system.HasStandingTrees(position, Radius, RequiredTrees);
}
