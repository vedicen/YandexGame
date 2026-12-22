using Godot;

[GlobalClass]
public partial class LightingProfile : Resource
{
	[Export] public Color SunColor { get; set; } = Colors.White;
	[Export(PropertyHint.Range, "0,4,0.01")] public float SunEnergy { get; set; } = 1f;
	[Export] public Color SkyTop { get; set; }
	[Export] public Color Horizon { get; set; }
	[Export(PropertyHint.Range, "0,4,0.01")] public float SkyEnergy { get; set; } = 1f;
	[Export(PropertyHint.Range, "0,4,0.01")] public float FogEnergy { get; set; } = 1f;
}
