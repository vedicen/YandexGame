using Godot;

[GlobalClass]
public partial class InstanceSource : MeshInstance3D
{
	[ExportGroup("Размещение")]
	[Export] public bool AlignToTerrain { get; set; }
}
