using Godot;

public partial class Buvol : AnimatedEnemy
{
    public override bool can_spawn(NetworkManager world, Vector3 position) =>
        world.Harvest.HasStandingTrees(position, radius: 7f, required: 2);
}
