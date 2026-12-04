public partial class AnimatedEnemy : AnimatedEntity
{
    public EnemyInventoryManager InventoryManager =>
        GetNodeOrNull<EnemyInventoryManager>("EnemyInventoryManager");
}
