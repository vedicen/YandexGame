using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using static InventoryService;

// Only the next concrete action is committed. After an action (or combat)
// all requirements are evaluated against the current world again.
internal sealed class WorkerPlanner(AnimatedEnemy actor, NavigationAgent3D agent)
{
    private sealed record Part(Blueprint Plan, Vector3 Point, float Yaw, Vector3 Stand);
    private sealed class Job(WorkOrder order, Vector3 origin)
    {
        internal readonly WorkOrder Order = order;
        internal readonly Vector3 Origin = origin;
        internal Part[] Parts;
        internal string Destination;
        internal string Furnace;
        internal int Progress;
        internal double Retry;
    }

    private sealed record Step(Vector3 Point, float Reach, Action Execute, Node Source, int Attempt);
    private readonly List<Job> _jobs = new();
    private readonly Dictionary<(Node, int), double> _blocked = new();
    private NetworkManager _world;
    private Job _job;
    private Step _step;
    private OverlandRoute _route;
    private Vector3 _waypoint;
    private double _clock, _next, _stalled;
    private float _bestDistance;
    private InventoryComponent Bag => actor.Inventory;
    private Vector3 Here => actor.GlobalPosition;
    internal bool Busy => _jobs.Count > 0;
    internal bool UsingTool { get; private set; }
    internal string Status { get; private set; } = "Нет поручений";

    internal List<WorldSaveStore.WorkData> Capture() => !Busy ? null : _jobs.Select(j =>
        new WorldSaveStore.WorkData(j.Order.ResourcePath, j.Origin.X, j.Origin.Y, j.Origin.Z,
            j.Progress, j.Destination, j.Furnace)).ToList();

    internal void Restore(List<WorldSaveStore.WorkData> saved)
    {
        Cancel();
        foreach (var data in saved)
        {
            if (!ResourceLoader.Exists(data.Order) || GD.Load<WorkOrder>(data.Order) is not { } order) continue;
            var job = new Job(order, new Vector3(data.X, data.Y, data.Z))
                { Progress = Math.Max(0, data.Progress), Destination = data.Destination, Furnace = data.Furnace };
            if (order.Objective == WorkOrder.Goal.Build) job.Parts = Layout(job);
            Add(job);
        }
    }

    internal string Enqueue(NetworkManager world, WorkOrder order)
    {
        _world = world;
        if (_jobs.Any(j => j.Order == order)) return Status;
        var job = new Job(order, Here);
        if (order.Objective == WorkOrder.Goal.Build)
        {
            if (!FindSite(world, out var site)) return "Нет ровной площадки рядом";
            job = new Job(order, site);
            job.Parts = Layout(job);
            if (job.Parts.Length == 0) return "Не хватает чертежей дома";
        }
        if (order.Objective == WorkOrder.Goal.Deliver)
        {
            job.Destination = Stores().FirstOrDefault()?.Name.ToString();
            if (job.Destination == null) return "Сначала постройте сундук своей расы";
        }
        Add(job);
        return Status = order.Objective == WorkOrder.Goal.Build ? "Построю деревянный дом" :
            $"Принято: {actor.Tr(order.Item.DisplayName)} × {order.Amount}";
    }

    private void Add(Job job)
    {
        if (!Busy) actor.AddToGroup("active_workers");
        _jobs.Add(job);
        if (_job == null || job.Order.Priority > _job.Order.Priority)
        {
            Release();
            Stop();
        }
    }

    private bool FindSite(NetworkManager world, out Vector3 site)
    {
        for (int i = 0; i < 32; i++)
        {
            var p = Here + Vector3.Forward.Rotated(Vector3.Up, i * 2.4f) * (6 + i * 0.4f);
            p.Y = Floor(p);
            if (!float.IsFinite(p.Y) || p.Y <= world.TerrainGenerator.Get("sea_level").AsSingle()) continue;
            bool flat = true;
            for (int x = -4; x <= 4 && flat; x += 2)
            for (int z = -3; z <= 3; z += 3)
                if (!(Mathf.Abs(Floor(p + new Vector3(x, 0, z)) - p.Y) <= 0.45f)) flat = false;
            if (!flat || world.Blocks.Instances.Any(b => b.Pose.Origin.DistanceSquaredTo(p) < 20) ||
                world.BuildingsContainer.GetChildren().OfType<Chest>().Any(c => c.GlobalPosition.DistanceSquaredTo(p) < 20))
                continue;
            // Leave room for a worker to walk around the finished walls.
            using var shape = new BoxShape3D { Size = new Vector3(9, 2.4f, 7) };
            using var query = new PhysicsShapeQueryParameters3D
            {
                Shape = shape, Transform = new Transform3D(Basis.Identity, p + Vector3.Up * 1.8f)
            };
            if (actor.GetWorld3D().DirectSpaceState.IntersectShape(query, 1).Count != 0) continue;
            site = p;
            return true;
        }
        site = default;
        return false;
    }

    private static Part[] Layout(Job job)
    {
        var parts = new List<Part>();
        foreach (var block in CampGenerator.Expand(new(job.Order.Layout, job.Origin, 0, "work")))
        {
            string kind = block.Scene.ResourcePath.GetFile().GetBaseName() switch
            {
                "platform" => "WoodenPlatform", "stayers" => "WoodenStairs",
                "StoneWall" => "WoodenWall", "StoneWindow" => "WoodenWindow",
                var name => name
            };
            var plan = job.Order.Parts.FirstOrDefault(b => b.BuildingScene.ResourcePath.GetFile() == kind + ".tscn");
            if (plan == null || !job.Order.Hammer.Blueprints.Contains(plan)) return [];
            // Work from outside the footprint, including when fitting the roof.
            // The side walls face along X, the other pieces are reached from Z.
            var outward = kind is "WoodenWall" or "WoodenWindow"
                ? Vector3.Back.Rotated(Vector3.Up, block.Yaw)
                : Vector3.Back * Mathf.Sign(block.Position.Z - job.Origin.Z);
            float clearance = kind is "WoodenWall" or "WoodenWindow" ? 1.15f : 1.85f;
            parts.Add(new Part(plan, block.Position, block.Yaw, block.Position + outward * clearance));
        }
        return parts.OrderBy(p => p.Point.Y).ToArray();
    }

    internal string Cancel()
    {
        _jobs.Clear();
        _job = null;
        actor.RemoveFromGroup("active_workers");
        Pause();
        return Status = "Поручения сняты";
    }

    private void Release()
    {
        if (_step?.Source != null) _world.Claims.Remove((_step.Source, _step.Attempt));
        if (actor.HasMeta("work_destination")) actor.RemoveMeta("work_destination");
        _route = null;
        _step = null;
    }

    internal void Pause()
    {
        Release();
        if (!UsingTool) return;
        UsingTool = false;
        if (actor.IsInsideTree() && !actor.IsQueuedForDeletion() && actor.InventoryManager?.IsInsideTree() == true)
            actor.InventoryManager?.ReevaluateEquipment();
    }

    private void Stop()
    {
        actor.Velocity = Vector3.Up * actor.Velocity.Y;
        if (string.IsNullOrEmpty(actor.ReplicatedAttack)) actor.PlayIdle();
    }

    internal void Tick(NetworkManager world, double delta)
    {
        _clock += delta;
        if (_clock < _next) return;
        _world = world;
        if (_step == null)
        {
            Stop();
            _job = _jobs.Where(j => j.Retry <= _clock).MaxBy(j => j.Order.Priority);
            _next = _clock + 0.2;
            if (_job == null) return;
            foreach (var key in _blocked.Where(e => e.Value <= _clock).Select(e => e.Key).ToArray())
                _blocked.Remove(key);
            Plan();
            return;
        }
        var step = _step;
        if (step.Source != null && (!GodotObject.IsInstanceValid(step.Source) ||
            !step.Source.IsInsideTree() || step.Source.IsQueuedForDeletion()))
        {
            Release();
            Stop();
            return;
        }
        if (_route is { Ready: false })
        {
            _route.Advance();
            if (_route.Failed)
            {
                if (step.Source != null) _blocked[(step.Source, step.Attempt)] = _clock + 90;
                Release();
                Wait("Не нашёл сухопутный путь");
                return;
            }
            if (!_route.Ready) return;
            actor.SetMeta("work_destination", _route.Destination);
        }
        var goal = _route?.Destination ?? step.Point;
        var offset = goal - Here;
        float distance = offset.Length();
        if (distance <= step.Reach)
        {
            Stop();
            Release();
            if ((offset with { Y = 0 }).LengthSquared() > 0.001f)
                actor.FaceMoveDirection((offset with { Y = 0 }).Normalized());
            _next = _clock + 0.25;
            step.Execute();
            return;
        }
        var waypoint = _route?.Waypoint(Here) ?? goal;
        if (_waypoint != waypoint)
        {
            _waypoint = waypoint;
            _bestDistance = float.PositiveInfinity;
        }
        offset = waypoint - Here;
        distance = offset.Length();
        if (distance < _bestDistance - 0.3f)
        {
            _stalled = 0;
            _bestDistance = distance;
        }
        _stalled += delta;
        var direction = EnemyAIComponent.PathDirection(agent, Here, waypoint);
        // Outside a baked navigation tile, walk using the server height field.
        if (direction.IsZeroApprox() || _stalled > 2)
        {
            direction = (offset with { Y = 0 }).Normalized();
            if (_stalled > 0.8) direction = direction.Rotated(Vector3.Up, 1.1f);
            float ground = Floor(Here + direction * 1.5f);
            if (!float.IsFinite(ground) || ground <= world.TerrainGenerator.Get("sea_level").AsSingle() ||
                Mathf.Abs(ground - Floor(Here)) > 1.5f) direction = Vector3.Zero;
        }
        if (_stalled > 6)
        {
            if (step.Source != null) _blocked[(step.Source, step.Attempt)] = _clock + 60;
            Release();
            Stop();
            Wait("Путь перекрыт, ищу другой способ");
            return;
        }
        direction = direction.Normalized();
        actor.Velocity = direction * actor.Attributes.MoveSpeed + Vector3.Up * actor.Velocity.Y;
        if (!direction.IsZeroApprox()) actor.FaceMoveDirection(direction);
        actor.PlayRunForEquippedWeapon();
    }

    private float Floor(Vector3 p) => _world.TerrainGenerator.Call("get_mob_floor", p).AsSingle();
    private bool Available(Node node, int attempt = -1) =>
        !_world.Claims.ContainsKey((node, attempt)) && !_blocked.ContainsKey((node, attempt));

    private void Go(string text, Vector3 point, Action execute, Node source = null, int attempt = -1, float reach = 2.2f, int biomes = 0)
    {
        Status = text;
        if (source != null) _world.Claims[(source, attempt)] = this;
        _step = new Step(point, reach, execute, source, attempt);
        if (biomes != 0 || Here.DistanceTo(point) > 28)
            _route = new OverlandRoute(_world.TerrainGenerator, Here, point, biomes);
        _bestDistance = float.PositiveInfinity;
        _stalled = 0;
    }

    private void Wait(string reason)
    {
        Status = reason;
        _job.Retry = _clock + 5;
    }

    private void Finish()
    {
        _jobs.Remove(_job);
        _job = null;
        if (!Busy) actor.RemoveFromGroup("active_workers");
        Pause();
        Status = "Поручение выполнено";
    }

    private IEnumerable<Chest> Stores() => _world.Stores.Where(c => c.OwnerRace == actor.Race &&
        actor.Race != TaskData.Races.None).OrderBy(c => c.GlobalPosition.DistanceSquaredTo(Here));

    private void Plan()
    {
        var job = _job;
        var order = job.Order;
        if (order.Objective == WorkOrder.Goal.Build)
        {
            if (job.Progress >= job.Parts.Length) { Finish(); return; }
            if (actor.EquippedHandItem != order.Hammer && CountItem(Bag, order.Hammer) == 0)
            {
                Acquire(order.Hammer, 1, []);
                return;
            }
            var part = job.Parts[job.Progress];
            foreach (var group in job.Parts.Skip(job.Progress).SelectMany(p => p.Plan.Costs).GroupBy(c => c.Item))
            {
                int amount = group.Sum(c => c.ItemCount);
                if (CountItem(Bag, group.Key) >= amount) continue;
                Acquire(group.Key, amount, []);
                return;
            }
            if (!Equip(order.Hammer)) return;
            var stand = part.Stand;
            stand.Y = Floor(stand) + 1;
            if (!stand.IsFinite()) { Wait("Нет опоры рядом с деталью"); return; }
            Go($"Строю дом: {job.Progress}/{job.Parts.Length}", stand, () =>
            {
                if (!Equip(order.Hammer)) return;
                actor.FaceMoveDirection(((part.Point - Here) with { Y = 0 }).Normalized());
                if (Instance.TryBuild(actor, part.Plan, part.Point, part.Yaw))
                {
                    job.Progress++;
                    _next = _clock + 0.6;
                }
                else Wait("Не удалось поставить часть дома");
            }, reach: 0.32f);
            return;
        }
        int owned = CountItem(Bag, order.Item);
        if (order.Objective == WorkOrder.Goal.Acquire)
        {
            if (owned >= order.Amount) Finish();
            else Acquire(order.Item, order.Amount, []);
            return;
        }
        int left = order.Amount - job.Progress;
        if (left <= 0) { Finish(); return; }
        var store = Stores().FirstOrDefault(c => c.Name == job.Destination);
        if (store == null || !store.Inventory.CanAdd(order.Item, 1)) { Wait("Сундук недоступен или заполнен"); return; }
        if (owned < left && Bag.CanAdd(order.Item, 1)) { Acquire(order.Item, left, []); return; }
        if (owned == 0) { Wait("Рюкзак заполнен"); return; }
        if (!Available(store)) { Wait("Сундук занят"); return; }
        Go($"Доставка: {job.Progress}/{order.Amount}", store.GlobalPosition, () =>
        {
            if (store.OwnerRace == actor.Race)
                job.Progress += Instance.MoveGoods(Bag, store.Inventory, order.Item, left);
        }, store);
    }

    private bool Equip(HandItem tool, HashSet<Item> ancestors = null)
    {
        if (!actor.CanUseHandItem(tool)) { Wait("Не могу держать инструмент"); return false; }
        UsingTool = true;
        if (actor.EquippedHandItem == tool) return true;
        for (int i = Bag.FirstItemSlot; i < Bag.ItemSlotEnd; i++)
            if (Bag.Slots[i]?.Item == tool)
            {
                if (!actor.TryEquipHandItemFromInventory(i)) { Wait("Не могу экипировать инструмент"); return false; }
                Instance.Publish();
                return true;
            }
        Acquire(tool, 1, ancestors ?? []);
        return false;
    }

    private void Acquire(Item item, int amount, HashSet<Item> ancestors)
    {
        if (!ancestors.Add(item)) { Wait("Замкнутая цепочка рецептов"); return; }
        int need = amount - CountItem(Bag, item);
        string label = actor.Tr(item.DisplayName);
        var loose = _world.LooseItems.Where(p => GodotObject.IsInstanceValid(p) && !p.IsQueuedForDeletion() &&
            p.Slot?.Item == item && Available(p)).MinBy(p => Here.DistanceSquaredTo(p.GlobalPosition));
        if (loose != null)
        {
            Go($"Подбираю: {label}", loose.GlobalPosition, () =>
            {
                if (loose.Slot?.Item != item || !Instance.PickupForEntity(actor, loose))
                    _blocked[(loose, -1)] = _clock + 10;
            }, loose);
            return;
        }
        var chest = Stores().FirstOrDefault(c => c.Name != _job.Destination && Available(c) && CountItem(c.Inventory, item) > 0);
        if (chest != null)
        {
            Go($"Иду на склад: {label}", chest.GlobalPosition, () =>
            {
                if (chest.OwnerRace == actor.Race && Instance.MoveGoods(chest.Inventory, Bag, item, need) == 0)
                    _blocked[(chest, -1)] = _clock + 5;
            }, chest);
            return;
        }
        if (TryCraft(item, ancestors)) return;
        var (source, attempt, point) = _world.Harvest.Nearest(item, Here, Available);
        if (source is PickupHarvestBatch pickup)
        {
            Go($"Собираю: {label}", point, () => _world.Harvest.CollectFor(actor, pickup, attempt), source, attempt);
            return;
        }
        if (source is HarvestBatch batch)
        {
            var tool = Instance.RecipesAt(null).Select(r => r.Result).OfType<Tool>()
                .FirstOrDefault(t => t.ToolKind == batch.RequiredTool);
            if (tool == null) { Wait("Нет подходящего инструмента"); return; }
            if (!Equip(tool, ancestors)) return;
            Go($"Добываю: {label} · нужно ещё {need}", point, () =>
            {
                if (actor.EquippedHandItem != tool) return;
                if (_world.Harvest.Hit(batch, attempt, false, tool.ToolKind, tool.Damage, Here))
                {
                    actor.PlayAttack1();
                    _next = _clock + Math.Max(0.3, tool.AttackTime);
                }
            }, source, attempt);
            return;
        }
        int mask = _world.TerrainGenerator.Call("work_biomes", item).AsInt32();
        if (mask == 0) { Wait($"Нет доступного источника: {label}"); return; }
        Go($"Разведка: {label}", Here, () => { }, biomes: mask);
    }

    private bool TryCraft(Item item, HashSet<Item> ancestors)
    {
        var recipe = Instance.RecipesAt(null).FirstOrDefault(r => r.Result == item);
        CraftStation station = null;
        var job = _job;
        if (recipe == null)
        {
            foreach (var candidate in _world.BuildingsContainer.GetChildren().OfType<CraftStation>()
                .Where(c => !c.IsQueuedForDeletion() && Available(c))
                .OrderBy(c => c.Name == job.Furnace ? -1 : Here.DistanceSquaredTo(c.GlobalPosition)))
            {
                var match = Instance.RecipesAt(candidate).FirstOrDefault(r => r.Result == item);
                if (match == null) continue;
                if (candidate is Furnace { Occupied: true } oven)
                {
                    if (oven.Name != job.Furnace || oven.State.Recipe != match.ResourcePath) continue;
                    if (oven.Available == 0) Wait("Жду окончания плавки");
                    else Go("Забираю из печи", oven.GlobalPosition, () =>
                    {
                        Instance.ExecuteCraft(Bag, match, 1, oven, true);
                        if (!oven.Occupied) job.Furnace = null;
                    }, oven);
                    return true;
                }
                station = candidate;
                recipe = match;
                break;
            }
        }
        if (recipe == null) return false;
        Instance.MaxCrafts(Bag, recipe, station, out var costs);
        foreach (var cost in costs)
            if (cost.Owned < cost.Total(1))
            {
                Acquire(cost.Item, cost.Total(1), ancestors);
                return true;
            }
        if (CheckCraft(Bag, recipe, costs, 1) != CraftStatus.Ready) Wait("Рюкзак заполнен");
        else
        {
            Status = $"Создаю: {actor.Tr(item.DisplayName)}";
            if (station == null) Instance.ExecuteCraft(Bag, recipe, 1, null, false);
            else Go(Status, station.GlobalPosition, () =>
            {
                if (station is Furnace { Occupied: true }) return;
                Instance.ExecuteCraft(Bag, recipe, 1, station, false);
                if (station is Furnace { Occupied: true }) job.Furnace = station.Name;
            }, station);
        }
        return true;
    }
}
