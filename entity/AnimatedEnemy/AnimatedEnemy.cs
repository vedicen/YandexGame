using Godot;

public partial class AnimatedEnemy : AnimatedEntity
{
    public EnemyInventoryManager InventoryManager =>
        GetNodeOrNull<EnemyInventoryManager>("EnemyInventoryManager");

    public override void OnDied()
    {
        base.OnDied();
    }
}
