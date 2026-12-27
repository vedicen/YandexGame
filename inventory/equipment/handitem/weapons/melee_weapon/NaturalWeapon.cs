using Godot;

[GlobalClass]
public partial class NaturalWeapon : MeleeWeapon
{
    [Export] public bool AttachToHand { get; set; } = true;
    [Export(PropertyHint.Range, "0.1,5,0.05,suffix:m")]
    public float AttackRange { get; set; } = 1.1f;
}
