public partial class AnimatedEnemy : AnimatedEntity
{
    public EnemyInventoryManager InventoryManager =>
        GetNodeOrNull<EnemyInventoryManager>("EnemyInventoryManager");

    internal bool CanUseWeapon(Weapon weapon) =>
        weapon?.Model != null && CanUseHandItem(weapon) &&
        (weapon is MeleeWeapon || weapon is RangedWeapon { HasValidConfiguration: true } ranged &&
            HasProjectileInInventory(ranged.RequiredProjectile));
}
