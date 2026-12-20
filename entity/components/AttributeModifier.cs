using Godot;

[GlobalClass]
public partial class AttributeModifier : Resource
{
    [Export] public Stat Attribute { get; set; }
    [Export] public ModifierOperation Operation { get; set; }
    [Export] public float Value { get; set; }
}
