using Godot;

[GlobalClass]
public partial class StatusEffect : Resource
{
    public enum Stacking { Refresh, Extend, Stack, Independent, Strongest }

    [Export] public string Id { get; set; } = "";
    [Export] public double Duration { get; set; } = 30;
    [Export] public Stacking StackMode { get; set; }
    [Export] public int MaxStacks { get; set; } = 1;
    [Export] public int Priority { get; set; }
    [Export] public Godot.Collections.Array<AttributeModifier> Modifiers { get; set; } = new();
    [Export] public double TickInterval { get; set; } = 1;
    // Positive heals, negative deals damage.
    [Export] public float HealthPerTick { get; set; }
}
