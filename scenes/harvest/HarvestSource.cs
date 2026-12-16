using Godot;

[GlobalClass]
public partial class HarvestSource : MeshInstance3D
{
	[ExportGroup("Размещение")]
	[Export] public bool AlignToTerrain { get; set; }

	[ExportGroup("Добыча")]
	[Export] public Item Drop { get; set; }
	[Export(PropertyHint.Range, "1,999")] public int MinDrop { get; set; } = 1;
	[Export(PropertyHint.Range, "1,999")] public int MaxDrop { get; set; } = 1;

	[ExportGroup("Восстановление")]
	[Export(PropertyHint.Range, "0,365,0.1")] public float RegrowthDays { get; set; }
}
