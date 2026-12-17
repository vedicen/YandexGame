using Godot;

[GlobalClass]
public partial class CaveBiom : Resource
{
    [Export] public Texture2D SurfaceTexture { get; set; }
    [Export] public Color Tint { get; set; } = Colors.White;
    [Export(PropertyHint.Range, "0.01,2,0.01")] public float TextureScale { get; set; } = 0.05f;
    [Export] public Vector2 MagmaticityRange { get; set; } = new(0, 1);
    [Export(PropertyHint.Flags, "Level 1,Level 2,Level 3")] public int AllowedLevels { get; set; } = 7;
    [Export] public Godot.Collections.Array<CaveHarvest> GeneratedStructures { get; set; } = new();
}
