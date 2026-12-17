using Godot;

public abstract partial class CraftStation : interact_obj
{
    public override void interact(Player player)
    {
        if (player.InventoryUI != null && player.States.Transition(PlayerStateMachine.State.Inventory))
            player.InventoryUI.OpenStation(this);
    }
}
