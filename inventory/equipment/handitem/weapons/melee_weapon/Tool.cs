using Godot;

public enum ToolType
{
    None,
    Axe,
    Pickaxe,
    AllTypes
}

[GlobalClass]
public partial class Tool : MeleeWeapon
{
    [Export] public ToolType ToolKind { get; set; } = ToolType.None;
}
