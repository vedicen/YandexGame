using Godot;
using System.Collections.Generic;
using System.Linq;

public partial class NetworkManager
{
    internal IEnumerable<PickUpObj> LooseItems => _pickups.Values;
    internal IEnumerable<Chest> Stores => _buildings.Values.OfType<Chest>()
        .Where(c => IsInstanceValid(c) && !c.IsQueuedForDeletion() && !c.DeadLoot);
    internal readonly Dictionary<(Node, int), WorkerPlanner> Claims = new();
    internal enum Command { House, Logs, Status, Cancel }

    internal static bool CanCommand(Player player, AnimatedEnemy mob) =>
        IsInstanceValid(player) && !player.AwaitingRespawn && player.Health?.CurrentHealth > 0 &&
        IsInstanceValid(mob) && !mob.IsQueuedForDeletion() && mob.Health?.CurrentHealth > 0 &&
        mob.Race != TaskData.Races.None && mob.Race == player.Race &&
        mob.GlobalPosition.DistanceSquaredTo(player.GlobalPosition) <= 9 &&
        mob.IsInGroup("commandable");

    internal void Order(AnimatedEnemy mob, Command command)
    {
        if (Multiplayer.IsServer()) IssueOrder(1, mob.Name, command);
        else RpcId(1, nameof(RequestOrder), mob.Name.ToString(), (int)command);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void RequestOrder(string name, int command)
    {
        if (Multiplayer.IsServer() && System.Enum.IsDefined((Command)command))
            IssueOrder(Multiplayer.GetRemoteSenderId(), name, (Command)command);
    }

    private void IssueOrder(int peer, string name, Command command)
    {
        var player = PlayersContainer.GetNodeOrNull<Player>(peer.ToString());
        if (string.IsNullOrEmpty(name) || name.ValidateNodeName() != name ||
            EnemiesContainer.GetNodeOrNull<AnimatedEnemy>(name) is not { } mob ||
            mob.GetParent() != EnemiesContainer || !CanCommand(player, mob)) return;
        var work = mob.GetNode<EnemyAIComponent>("EnemyAIComponent").Work;
        string reply = command switch
        {
            Command.House => work.Enqueue(this, GD.Load<WorkOrder>("res://entity/ai/BuildHouse.tres")),
            Command.Logs => work.Enqueue(this, GD.Load<WorkOrder>("res://entity/ai/DeliverWood.tres")),
            Command.Cancel => work.Cancel(),
            _ => work.Status
        };
        if (peer == 1) ShowOrderReply(reply);
        else RpcId(peer, nameof(ShowOrderReply), reply);
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    private void ShowOrderReply(string reply)
    {
        PlayersContainer.GetNodeOrNull<Player>($"{Multiplayer.GetUniqueId()}")?
            .GetNodeOrNull<PlayerInteractionController>("InteractionController")?.ShowReply(reply);
    }
}
