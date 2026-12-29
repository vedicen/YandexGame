using Godot;

// The scene root transform offsets the visual only. Shapes and snap points
// are in placement coordinates, so existing saved origins remain valid.
[GlobalClass]
public partial class BuildingSource : InstanceSource
{
	[Export] public Shape3D[] Shapes { get; set; } = [];
	[Export] public Godot.Collections.Array<Transform3D> ShapePoses { get; set; } = new();
	[Export] public Vector3[] Connections { get; set; } = [];
	[Export] public Vector3 StartOffset { get; set; }
	[Export] public float MaxHealth { get; set; } = 50;
	[Export] public ToolType RequiredTool { get; set; }
	[Export] public Stack Drop { get; set; }
	[Export] public Texture2D BreakParticleTexture { get; set; }
}
