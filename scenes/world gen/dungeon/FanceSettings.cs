using Godot;

[GlobalClass]
public partial class FanceSettings : Resource
{
    [Export] public PackedScene Scene { get; set; }
    [Export(PropertyHint.Range, "0.25,20,0.05,or_greater,suffix:m")]
    public float Length { get; set; } = 2;
}
