using Godot;

public partial class PickUpObj : interact_obj
{
    [Export] public Stack Slot { get; set; }
    [Export] public bool AIGatherable { get; set; }
    public bool SettleOnSpawn { get; set; } = true;

    public override void _Ready()
    {
        base._Ready();
        SetPhysicsProcess(SettleOnSpawn && Multiplayer.IsServer());
        AddToGroup("pickups");
        Slot = Slot?.Copy();

        if (AIGatherable && Task == null)
        {
            Task = new TaskData
            {
                Type = TaskData.TaskTypes.Collect,
                RequiredSkills = new Godot.Collections.Array<TaskData.Skills>
                {
                    TaskData.Skills.Gathering
                }
            };
        }

        if (Slot?.Item != null)
            interaction_name = Slot.Item.DisplayName;

        if (Slot?.Item?.Model != null)
        {
            AddChild(Slot.Item.Model.Instantiate<Node3D>());
            AddChild(new OmniLight3D { LightColor = Slot.Item.LightColor,
                LightEnergy = Slot.Item.LightEnergy, OmniRange = 2, Position = new Vector3(0, 0.6f, 0) });
        }
    }
    public override void _PhysicsProcess(double delta)
    {
        SetPhysicsProcess(false);
        // Drops are positioned by their spawner after AddChild. Resolve the floor once,
        // on the server, without resting on the player who dropped the item.
        var start = GlobalPosition + Vector3.Up * 0.25f;
        using var ray = PhysicsRayQueryParameters3D.Create(start, start + Vector3.Down * 128f, 1);
        var excluded = new Godot.Collections.Array<Rid> { GetRid() };
        var world = GetParent() as NetworkManager;
        while (true)
        {
            ray.Exclude = excluded;
            var hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
            if (hit.Count == 0)
            {
                if (world?.TerrainGenerator?.Get("terrain").AsGodotObject() == null) return;
                float height = world.TerrainGenerator.Call("get_mob_floor", start).AsSingle();
                if (!float.IsFinite(height) || height > start.Y) return;
                GlobalPosition = new Vector3(start.X, height + 0.08f, start.Z);
                break;
            }
            if (hit["collider"].AsGodotObject() is CharacterBody3D or PickUpObj)
            {
                excluded.Add(hit["rid"].AsRid());
                continue;
            }
            GlobalPosition = hit["position"].AsVector3() + Vector3.Up * 0.08f;
            break;
        }
        world?.PublishPickup(this);
    }

    public override void interact(Player player) => InventoryService.Instance?.Send("pickup", player, GetPath());
}
