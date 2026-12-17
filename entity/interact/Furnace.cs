using Godot;
using System;

public partial class Furnace : CraftStation
{
    internal const int SecondsPerLog = 30;
    internal WorldSaveStore.FurnaceData State { get; private set; } = new();
    internal bool Occupied => State.Count > 0;
    // Count and Collected are recipe batches, not individual output items.
    internal int Completed => State.Duration <= 0 ? 0 :
        (int)Math.Floor((State.Duration - State.Remaining) * State.Count / State.Duration);
    internal int Available => Completed - State.Collected;
    internal event Action Changed;

    public override void _Ready()
    {
        base._Ready();
        SetProcess(false);
    }

    internal void Apply(WorldSaveStore.FurnaceData state)
    {
        State = state ?? new();
        SetProcess(State.Remaining > 0);
        Changed?.Invoke();
    }

    internal void StartOrder(Recipe recipe, int amount, int logs)
    {
        int duration = recipe.SmeltingTime * amount;
        Apply(new WorldSaveStore.FurnaceData
        {
            Recipe = recipe.ResourcePath, Count = amount, Duration = duration, Remaining = duration,
            Fuel = State.Fuel + logs * SecondsPerLog - duration
        });
    }

    internal void CollectReady()
    {
        State.Collected = Completed;
        if (State.Collected == State.Count)
            Apply(new WorldSaveStore.FurnaceData { Fuel = State.Fuel });
        else
            Changed?.Invoke();
    }

    public override void _Process(double delta)
    {
        if (State.Remaining <= 0) return;
        int previous = Completed;
        State.Remaining = Math.Max(0, State.Remaining - delta);
        if (State.Remaining == 0) SetProcess(false);
        if (Completed == previous) return;
        Changed?.Invoke();
        if (InventoryService.Instance?.IsServer == true) InventoryService.Instance.Publish(false);
    }
}
