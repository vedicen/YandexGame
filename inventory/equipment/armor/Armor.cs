using Godot;

public enum ArmorSlot
{
    Helmet,
    Chest,
    Boots
}

public abstract partial class Armor : VisualStuff
{
    public abstract ArmorSlot Kind { get; }
    [Export(PropertyHint.Range, "0,100,0.1,or_greater")] public float Defense { get; set; }

    [Export] public Godot.Collections.Array<ArmorAttachment> Attachments { get; set; } = new();
}
