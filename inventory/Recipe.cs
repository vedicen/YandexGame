using Godot;

internal enum CraftKind { Pocket, Advanced, Smelting }

// Typed snapshot of a BaseCraft resource, shared by the UI and the server.
internal sealed record Recipe(string ResourcePath, CraftKind Kind, Item Result, int ResultCount,
    Godot.Collections.Array<Stack> Ingredients, int SmeltingTime)
{
    public bool AvailableAt(CraftStation station) => station switch
    {
        Furnace => Kind == CraftKind.Smelting,
        Workbench => Kind is CraftKind.Pocket or CraftKind.Advanced,
        null => Kind == CraftKind.Pocket,
        _ => false
    };
}
