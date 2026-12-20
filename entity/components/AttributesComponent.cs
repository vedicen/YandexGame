using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public enum Stat { Strength, Constitution, MoveSpeed, MaxHealth, HealthRegen, Defense, FallDamageMultiplier }
public enum ModifierOperation { Flat, Percent, Multiply }

public partial class AttributesComponent : Node
{
    [Export] public float BaseStrength { get; set; } = 10;
    [Export] public float BaseConstitution { get; set; } = 2;
    [Export] public float BaseMoveSpeed { get; set; } = 5;
    [Export] public float BaseMaxHealth { get; set; } = 100;
    [Export] public float BaseHealthRegen { get; set; }
    [Export] public float BaseDefense { get; set; }
    [Export(PropertyHint.Range, "0,2,0.01,or_greater")] public float BaseFallDamageMultiplier { get; set; } = 0.7f;

    public sealed record Modifier(string Source, Stat Stat, ModifierOperation Operation, float Value);
    private readonly Dictionary<(string, Stat), Modifier> _persistent = new();
    private readonly Dictionary<ArmorSlot, float> _armor = new();
    private readonly List<Modifier> _effects = new();
    private readonly float[] _values = new float[Enum.GetValues<Stat>().Length];
    private HealthComponent _health;
    private double _regenTime;
    internal event Action Changed;

    public float Strength => GetValue(Stat.Strength);
    public float Constitution => GetValue(Stat.Constitution);
    public float MoveSpeed => GetValue(Stat.MoveSpeed);
    public float MaxHealth => GetValue(Stat.MaxHealth);
    public float HealthRegen => GetValue(Stat.HealthRegen);
    public float Defense => GetValue(Stat.Defense);
    public float FallDamageMultiplier => GetValue(Stat.FallDamageMultiplier);
    public float GetValue(Stat stat) => _values[(int)stat];

    internal void Initialize(HealthComponent health)
    {
        _health = health;
        Recalculate();
        _health.SetMaximum(MaxHealth, true);
        _health.Died += () => _regenTime = 0;
    }

    // A source owns only its own contribution, e.g. "level", "quest:1" or "command".
    public void SetModifier(string source, Stat stat, ModifierOperation operation, float value)
    {
        if (!Multiplayer.IsServer() || string.IsNullOrEmpty(source) || !float.IsFinite(value)) return;
        _persistent[(source, stat)] = new Modifier(source, stat, operation, value);
        Recalculate();
    }

    public void RemoveModifier(string source, Stat stat)
    {
        if (Multiplayer.IsServer() && _persistent.Remove((source, stat))) Recalculate();
    }

    internal List<Modifier> Capture() => _persistent.Values.ToList();

    internal void Restore(List<Modifier> modifiers)
    {
        _persistent.Clear();
        if (modifiers != null)
            foreach (var mod in modifiers)
                if (mod != null && Enum.IsDefined(mod.Stat) && Enum.IsDefined(mod.Operation))
                    _persistent[(mod.Source, mod.Stat)] = mod;
        Recalculate();
    }

    internal void SetArmor(ArmorSlot slot, float defense)
    {
        if (!Multiplayer.IsServer() || _armor.GetValueOrDefault(slot) == defense) return;
        _armor[slot] = defense;
        Recalculate();
    }

    internal void SetEffects(IEnumerable<Modifier> modifiers)
    {
        _effects.Clear();
        _effects.AddRange(modifiers);
        Recalculate();
    }

    private void Recalculate()
    {
        Span<double> flat = stackalloc double[] { BaseStrength, BaseConstitution, BaseMoveSpeed,
            BaseMaxHealth, BaseHealthRegen, BaseDefense + _armor.Values.Sum(), BaseFallDamageMultiplier };
        Span<double> percent = stackalloc double[flat.Length];
        Span<double> factor = stackalloc double[flat.Length];
        percent.Clear();
        factor.Fill(1);
        foreach (var modifier in _persistent.Values.Concat(_effects))
        {
            int i = (int)modifier.Stat;
            switch (modifier.Operation)
            {
                case ModifierOperation.Flat: flat[i] += modifier.Value; break;
                case ModifierOperation.Percent: percent[i] += modifier.Value; break;
                case ModifierOperation.Multiply: factor[i] *= modifier.Value; break;
            }
        }
        for (int i = 0; i < flat.Length; i++)
        {
            double value = flat[i] * Math.Max(0, 1 + percent[i] / 100) * factor[i];
            _values[i] = (float)Math.Clamp(value, i == (int)Stat.MaxHealth ? 1 : 0, float.MaxValue);
        }
        _health.SetMaximum(MaxHealth);
        if (HealthRegen <= 0) _regenTime = 0;
        SetPhysicsProcess(HealthRegen > 0 && Multiplayer.IsServer());
        Changed?.Invoke();
    }

    internal float[] Snapshot() => (float[])_values.Clone();

    internal void ApplySnapshot(float[] values)
    {
        values.CopyTo(_values, 0);
        _health.SetMaximum(MaxHealth);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_health.CurrentHealth <= 0) return;
        _regenTime += delta;
        while (_regenTime + 1e-8 >= 5)
        {
            _regenTime -= 5;
            if (_health.CurrentHealth < MaxHealth) _health.Heal(HealthRegen);
        }
    }
}
