using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class StatusEffectsComponent : Node
{
    public sealed record State(string Path, double Remaining, double UntilTick, int Stacks);
    private sealed class Active(StatusEffect effect, double remaining)
    {
        public readonly StatusEffect Effect = effect;
        public double Remaining = remaining;
        public double UntilTick = effect.TickInterval;
        public int Stacks = 1;
    }

    private readonly List<Active> _active = new();
    private AnimatedEntity _entity;

    internal void Initialize(AnimatedEntity entity)
    {
        _entity = entity;
        SetPhysicsProcess(false);
        entity.Health.Died += () => Clear();
    }

    internal bool IsActive(string id) => _active.Exists(a => a.Effect.Id == id);

    public bool Apply(StatusEffect effect, double duration = 0)
    {
        if (!Multiplayer.IsServer() || _entity.Health.CurrentHealth <= 0 ||
            effect == null || string.IsNullOrEmpty(effect.Id) || effect.TickInterval <= 0) return false;
        if (duration == 0) duration = effect.Duration;
        if (!double.IsFinite(duration) || duration <= 0) return false;
        var existing = _active.Find(a => a.Effect.Id == effect.Id);
        if (existing == null || effect.StackMode == StatusEffect.Stacking.Independent)
            _active.Add(new Active(effect, duration));
        else if (effect.StackMode == StatusEffect.Stacking.Extend)
            existing.Remaining += duration;
        else
        {
            if (effect.StackMode == StatusEffect.Stacking.Strongest && existing.Effect.Priority > effect.Priority)
                return false;
            var next = new Active(effect, duration);
            if (effect.StackMode == StatusEffect.Stacking.Stack)
                next.Stacks = Math.Min(existing.Stacks + 1, Math.Max(1, effect.MaxStacks));
            _active[_active.IndexOf(existing)] = next;
        }
        UpdateModifiers();
        return true;
    }

    public void Clear(string id = "")
    {
        if (!Multiplayer.IsServer()) return;
        if (_active.RemoveAll(a => id == "" || a.Effect.Id == id) != 0) UpdateModifiers();
    }

    private IEnumerable<AttributesComponent.Modifier> Modifiers()
    {
        foreach (var active in _active)
            foreach (var mod in active.Effect.Modifiers)
                for (int i = 0; i < active.Stacks; i++)
                    yield return new(active.Effect.Id, mod.Attribute, mod.Operation, mod.Value);
    }

    private void UpdateModifiers()
    {
        SetPhysicsProcess(_active.Count > 0);
        if (Multiplayer.IsServer()) _entity.Attributes.SetEffects(Modifiers());
    }

    public override void _PhysicsProcess(double delta)
    {
        bool expired = false;
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var active = _active[i];
            var effect = active.Effect;
            active.UntilTick -= Math.Min(delta, active.Remaining);
            active.Remaining -= delta;
            while (active.UntilTick <= 1e-8 && effect.HealthPerTick != 0 && Multiplayer.IsServer())
            {
                active.UntilTick += effect.TickInterval;
                float amount = effect.HealthPerTick * active.Stacks;
                var hp = _entity.Health;
                if (amount > 0 && hp.CurrentHealth < hp.MaxHealth) hp.Heal(amount);
                if (amount < 0) hp.TakeDirectDamage(-amount);
                if (hp.CurrentHealth <= 0) return; // Died clears the list.
            }
            if (active.Remaining > 1e-8) continue;
            _active.RemoveAt(i);
            expired = true;
        }
        if (expired) UpdateModifiers();
    }

    internal List<State> Capture() => _active.Select(a =>
        new State(a.Effect.ResourcePath, a.Remaining, a.UntilTick, a.Stacks)).ToList();

    internal void Restore(List<State> states)
    {
        _active.Clear();
        if (states != null)
            foreach (var state in states)
                if (state is { Remaining: > 0, Path: not null } && state.Path.StartsWith("res://") &&
                    ResourceLoader.Exists(state.Path) && GD.Load<StatusEffect>(state.Path) is { TickInterval: > 0 } effect)
                    _active.Add(new Active(effect, state.Remaining)
                    {
                        UntilTick = Math.Clamp(state.UntilTick, 0, effect.TickInterval),
                        Stacks = Math.Clamp(state.Stacks, 1, Math.Max(1, effect.MaxStacks))
                    });
        UpdateModifiers();
    }

    internal string[] Describe() => _active.Select(a =>
        $"{a.Effect.Id} ×{a.Stacks} ({Math.Ceiling(a.Remaining)})").ToArray();
}
