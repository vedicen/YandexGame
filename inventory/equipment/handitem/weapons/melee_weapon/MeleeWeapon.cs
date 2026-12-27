using Godot;

public abstract partial class MeleeWeapon : Weapon
{
    [Export(PropertyHint.Range, "0,10,0.05,or_greater,suffix:s")]
    public double AttackTime { get; set; } = 1.0;

    /// <summary>Seconds from the start of the swing until the damage zone opens.</summary>
    [Export(PropertyHint.Range, "0,10,0.01,or_greater,suffix:s")]
    public double WindupTime { get; set; } = 0.24;

    [ExportGroup("Attack Animations")]
    [Export] public PackedScene Attack1AnimationScene { get; set; }
    [Export] public PackedScene Attack2AnimationScene { get; set; }

}
