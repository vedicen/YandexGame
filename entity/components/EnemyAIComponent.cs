using Godot;
using System.Collections.Generic;

public partial class EnemyAIComponent : Node
{
    [Export] public Area3D DetectionArea { get; set; }
    private float MoveSpeed => _owner.Attributes.MoveSpeed;
    [Export] public float CollectionRange { get; set; } = 1.25f;
    // Сколько мс игнорировать предмет после неудачного подбора
    [Export] public int PickupRetryDelayMs { get; set; } = 5000;
    [Export] public double RescanInterval { get; set; } = 0.5;

    // Приоритеты задач: чем больше число, тем важнее.
    // Новая задача прерывает текущую, только если её приоритет СТРОГО выше.
    [ExportGroup("Priorities")]
    [Export] public int KillPriority { get; set; } = 100;
    [Export] public int CollectPriority { get; set; } = 10;
    [Export] public int LootPriority { get; set; } = 20;
    [Export] public int RepairPriority { get; set; } = 5;

    private readonly record struct Candidate(PhysicsBody3D Target, TaskData.TaskTypes Type,
        int Priority, bool IsAttacker, float DistanceSquared, TaskData Work)
    {
        // Preserve the original Kill → Collect → Loot order on exact ties.
        private int TieOrder => Type switch
        {
            TaskData.TaskTypes.Kill => 0,
            TaskData.TaskTypes.Collect => 1,
            _ => 2
        };

        public bool IsBetterThan(Candidate other)
        {
            if (Priority != other.Priority) return Priority > other.Priority;
            if (IsAttacker != other.IsAttacker) return IsAttacker;
            if (DistanceSquared != other.DistanceSquared) return DistanceSquared < other.DistanceSquared;
            return TieOrder < other.TieOrder;
        }
    }

    private AnimatedEntity _owner;
    private NavigationAgent3D _navigationAgent;
    private EnemyCombatAIComponent _combatAI;
    private double _rescanTimer;
    private AITask _activeTask;
    private bool _wandering;
    private double _idleTimer;

    private readonly List<AITask> _tasks = new();
    private readonly Dictionary<PhysicsBody3D, ulong> _ignoredUntilMsec = new();

    public IReadOnlyList<AITask> Tasks => _tasks;

    public int GetPriority(TaskData.TaskTypes type) => type switch
    {
        TaskData.TaskTypes.Kill => KillPriority,
        TaskData.TaskTypes.Collect => CollectPriority,
        TaskData.TaskTypes.Loot => LootPriority,
        TaskData.TaskTypes.Repair => RepairPriority,
        _ => int.MinValue
    };

    public override void _Ready()
    {
        _owner = GetParent() as AnimatedEntity;
        if (_owner == null)
        {
            GameLogger.Error("EnemyAIComponent", "EnemyAIComponent must be a child of AnimatedEntity.");
            return;
        }

        if (DetectionArea == null)
        {
            GameLogger.Error("EnemyAIComponent", "DetectionArea is not assigned.");
            return;
        }

        _navigationAgent = _owner.GetNodeOrNull<NavigationAgent3D>("NavigationAgent3D");
        _combatAI = _owner.GetNodeOrNull<EnemyCombatAIComponent>("EnemyCombatAIComponent");
        if (_combatAI == null)
            GameLogger.Error("EnemyAIComponent", $"Enemy '{_owner.Name}' requires an EnemyCombatAIComponent child.");
        if (_navigationAgent == null)
            GameLogger.Warning("EnemyAIComponent", $"Enemy '{_owner.Name}' has no NavigationAgent3D.");

        DetectionArea.BodyEntered += OnBodyEntered;
        DetectionArea.BodyExited += OnBodyExited;
        ResetWander();
    }

    public override void _ExitTree()
    {
        if (DetectionArea != null && IsInstanceValid(DetectionArea))
        {
            DetectionArea.BodyEntered -= OnBodyEntered;
            DetectionArea.BodyExited -= OnBodyExited;
        }

        ReleaseActiveTask(completed: false);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_owner == null || DetectionArea == null || !IsServerAuthority())
            return;

        // Мёртвый враг ничего не делает
        if (!IsAlive(_owner))
        {
            ReleaseActiveTask(completed: false);
            return;
        }

        _rescanTimer -= delta;
        if (_rescanTimer <= 0.0)
        {
            _rescanTimer = RescanInterval;
            RescanTargets();
        }

        if (_activeTask == null)
        {
            ProcessIdle(delta);
            return;
        }

        if (!IsTaskTargetValid(_activeTask))
        {
            ReleaseActiveTask(completed: false);
            StopMoving();
            return;
        }

        ProcessActiveTask(delta);
    }

    private void ResetWander()
    {
        _wandering = false;
        _idleTimer = GD.RandRange(5.0, 12.0);
    }

    private void ProcessIdle(double delta)
    {
        if (_navigationAgent == null || _owner is NPC { IsTrading: true } ||
            !string.IsNullOrEmpty(_owner.ReplicatedAttack))
        {
            if (_wandering) ResetWander();
            StopMoving();
            return;
        }

        _idleTimer -= delta;
        if (!_wandering && _idleTimer <= 0)
        {
            _wandering = TryStartWalk();
            // Abandon a blocked route even if the navigation mesh still shows a path.
            _idleTimer = _wandering ? 15.0 : GD.RandRange(1.0, 2.0);
        }

        if (_wandering)
        {
            Vector3 direction = PathDirection(_navigationAgent, _owner.GlobalPosition, _navigationAgent.TargetPosition);
            if (_idleTimer > 0 && direction.LengthSquared() > 0.001f && _navigationAgent.IsTargetReachable())
            {
                direction = direction.Normalized();
                _owner.Velocity = direction * (MoveSpeed * 0.5f) + Vector3.Up * _owner.Velocity.Y;
                _owner.FaceMoveDirection(direction);
                _owner.PlayWalk();
                return;
            }
            ResetWander();
        }
        StopMoving();
    }

    private bool TryStartWalk()
    {
        Rid map = _navigationAgent.GetNavigationMap();
        if (!map.IsValid || NavigationServer3D.MapGetIterationId(map) == 0) return false;

        Vector3 origin = _owner.GlobalPosition;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            float angle = GD.Randf() * Mathf.Tau;
            Vector3 offset = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * (5f + GD.Randf() * 5f);
            Vector3 goal = NavigationServer3D.MapGetClosestPoint(map, origin + offset);
            float distance = ((goal - origin) with { Y = 0 }).Length();
            if (distance < 7f || distance > 15f) continue;

            // GetFinalPosition includes the agent's height correction above the mesh.
            _navigationAgent.TargetPosition = goal - Vector3.Up * _navigationAgent.PathHeightOffset;
            return true;
        }
        return false;
    }

    private void OnBodyEntered(Node3D body)
    {
        // Several bodies can enter during a single physics step.
        if (body is Entity or StaticEntity) _rescanTimer = 0;
    }

    internal void OnAttacked(AnimatedEntity attacker)
    {
        if (!IsServerAuthority() || _combatAI?.TryProvoke(attacker) != true)
            return;

        if (_activeTask?.Data.Type == TaskData.TaskTypes.Kill && _activeTask.Target != attacker)
            ReleaseActiveTask(completed: false);
        _rescanTimer = 0;
    }

    private void OnBodyExited(Node3D body)
    {
        if (body is not AnimatedEntity target || !IsServerAuthority())
            return;
        _combatAI?.ForgetAttacker(target);
        if (_activeTask?.Data.Type != TaskData.TaskTypes.Kill ||
            !ReferenceEquals(_activeTask.Target, target))
            return;

        ReleaseActiveTask(completed: false);
        StopMoving();
    }

    private void RescanTargets()
    {
        int activePriority = _activeTask == null ? int.MinValue : GetPriority(_activeTask.Data.Type);
        if (_activeTask != null && activePriority >= KillPriority &&
            activePriority >= CollectPriority && activePriority >= LootPriority)
            return;

        Candidate? best = null;
        Vector3 origin = _owner.GlobalPosition;
        foreach (var body in DetectionArea.GetOverlappingBodies())
        {
            if (body is not PhysicsBody3D target || target.State() == null || ReferenceEquals(target, _owner) || target.IsQueuedForDeletion())
                continue;

            TaskData work = null;
            TaskData.TaskTypes type;
            if (target is AnimatedEntity actor)
            {
                if (!IsAlive(actor) || _combatAI?.CanTarget(actor) != true) continue;
                type = TaskData.TaskTypes.Kill;
            }
            else
            {
                work = AvailableWork(target);
                if (work == null) continue;
                type = work.Type;
            }

            int priority = GetPriority(type);
            if (_activeTask != null && priority <= activePriority) continue;
            var next = new Candidate(target, type, priority, _combatAI?.IsAttacker(target) == true,
                origin.DistanceSquaredTo(target.GlobalPosition), work);
            if (best == null || next.IsBetterThan(best.Value)) best = next;
        }

        if (best is not Candidate candidate) return;
        if (_activeTask != null) ReleaseActiveTask(completed: false);
        if (candidate.Type == TaskData.TaskTypes.Kill)
        {
            AssignKillTask((AnimatedEntity)candidate.Target);
            return;
        }
        candidate.Target.State().CurrentTaskOwner = _owner;
        candidate.Work.State = TaskData.TaskStates.InProgress;
        SetActiveTask(new AITask(candidate.Target, candidate.Work));
        GameLogger.Info("EnemyAIComponent", $"{_owner.Name} accepted {candidate.Type} task from {candidate.Target.Name}");
    }

    private TaskData AvailableWork(PhysicsBody3D target)
    {
        if (target is not (PickUpObj { AIGatherable: true } or Chest) ||
            target.State().CurrentTaskOwner != null || IsIgnored(target)) return null;
        TaskData data = target.State().GetTask();
        if (data == null || !HasRequiredSkills(data)) return null;
        return target switch
        {
            PickUpObj when data.Type == TaskData.TaskTypes.Collect && HasRequiredRace(data) => data,
            Chest chest when data.Type == TaskData.TaskTypes.Loot && IsForeignChest(data)
                && !chest.IsInventoryEmpty() => data,
            _ => null
        };
    }

    private void AssignKillTask(AnimatedEntity target)
    {
        var data = new TaskData
        {
            Type = TaskData.TaskTypes.Kill,
            State = TaskData.TaskStates.InProgress
        };

        SetActiveTask(new AITask(target, data));
        GameLogger.Info("EnemyAIComponent", $"{_owner.Name} assigned kill task for {target.Name}");
    }

    private void SetActiveTask(AITask task)
    {
        ResetWander();
        _activeTask = task;
        _tasks.Clear();
        _tasks.Add(task);

        if (_navigationAgent != null)
            _navigationAgent.TargetPosition = task.Target.GlobalPosition;
    }

    private void ReleaseActiveTask(bool completed)
    {
        if (_activeTask == null)
            return;
        _combatAI?.StopCombat();

        PhysicsBody3D target = _activeTask.Target;
        TaskData data = _activeTask.Data;
        bool isOwnedTask =
            data.Type == TaskData.TaskTypes.Collect ||
            data.Type == TaskData.TaskTypes.Loot;

        if (IsInstanceValid(target) && isOwnedTask)
        {
            if (ReferenceEquals(target.State().CurrentTaskOwner, _owner))
                target.State().CurrentTaskOwner = null;

            data.State = completed
                ? TaskData.TaskStates.Completed
                : TaskData.TaskStates.Required;
        }

        _activeTask = null;
        _tasks.Clear();
    }

    private void ProcessActiveTask(double delta)
    {
        PhysicsBody3D target = _activeTask.Target;
        bool isKill = _activeTask.Data.Type == TaskData.TaskTypes.Kill;
        if (isKill)
        {
            if (target is AnimatedEntity combatTarget)
                _combatAI?.ProcessTarget(combatTarget, delta);
            else
                StopMoving();
            return;
        }

        Vector3 offset = target.GlobalPosition - _owner.GlobalPosition;
        Vector3 horizontalOffset = new(offset.X, 0.0f, offset.Z);
        bool isLoot = _activeTask.Data.Type == TaskData.TaskTypes.Loot;

        float range = CollectionRange;

        if (horizontalOffset.Length() <= range)
        {
            StopMoving();
            _owner.FaceMoveDirection(horizontalOffset);

            if (isLoot)
                LootChest(target);
            else if (_activeTask.Data.Type == TaskData.TaskTypes.Collect)
                CompleteCollectionTask(target);

            return;
        }

        Vector3 direction = PathDirection(_navigationAgent, _owner.GlobalPosition, target.GlobalPosition);
        if (direction.LengthSquared() < 0.001f)
        {
            StopMoving();
            return;
        }

        direction = direction.Normalized();
        _owner.Velocity = new Vector3(
            direction.X * MoveSpeed,
            _owner.Velocity.Y,
            direction.Z * MoveSpeed);
        _owner.FaceMoveDirection(direction);

        _owner.PlayRunForEquippedWeapon();
    }

    private void CompleteCollectionTask(PhysicsBody3D target)
    {
        if (target is not PickUpObj pickup)
        {
            GameLogger.Error("EnemyAIComponent", $"Collection task target '{target.Name}' is not a PickUpObj.");
            ReleaseActiveTask(completed: false);
            return;
        }

        InventoryService inventoryService = InventoryService.Instance;
        if (inventoryService == null)
        {
            GameLogger.Error("EnemyAIComponent", "Cannot collect item: InventoryService is unavailable.");
            ReleaseActiveTask(completed: false);
            return;
        }

        // Имя берём заранее: после подбора объект может быть уже освобождён
        string targetName = target.Name;

        if (!inventoryService.PickupForEntity(_owner, pickup))
        {
            // Инвентарь полон и т.п. — отпускаем и временно игнорируем предмет
            _ignoredUntilMsec[target] = Time.GetTicksMsec() + (ulong)PickupRetryDelayMs;
            ReleaseActiveTask(completed: false);
            return;
        }

        ReleaseActiveTask(completed: true);
        GameLogger.Info("EnemyAIComponent", $"{_owner.Name} collected {targetName}");
    }

    private void LootChest(PhysicsBody3D target)
    {
        if (target is not Chest chest || chest.IsInventoryEmpty())
        {
            ReleaseActiveTask(completed: true);
            return;
        }

        InventoryService inventoryService = InventoryService.Instance;
        if (inventoryService == null)
        {
            GameLogger.Error("EnemyAIComponent", "Cannot loot chest: InventoryService is unavailable.");
            IgnoreAndReleaseLootTask(chest);
            return;
        }

        string chestName = chest.Name;
        if (!inventoryService.LootChestForEntity(_owner, chest))
        {
            IgnoreAndReleaseLootTask(chest);
            return;
        }

        if (chest.IsInventoryEmpty())
        {
            ReleaseActiveTask(completed: true);
            GameLogger.Info("EnemyAIComponent", $"{_owner.Name} looted {chestName}");
        }
    }

    private void IgnoreAndReleaseLootTask(Chest chest)
    {
        _ignoredUntilMsec[chest] = Time.GetTicksMsec() + (ulong)PickupRetryDelayMs;
        ReleaseActiveTask(completed: false);
    }

    private bool IsForeignChest(TaskData data) =>
        data.RequiredRace == TaskData.Races.None ||
        (_owner.Race != TaskData.Races.None && data.RequiredRace != _owner.Race);

    private bool IsIgnored(PhysicsBody3D target)
    {
        if (!_ignoredUntilMsec.TryGetValue(target, out ulong until))
            return false;

        if (Time.GetTicksMsec() >= until || !IsInstanceValid(target))
        {
            _ignoredUntilMsec.Remove(target);
            return false;
        }

        return true;
    }

    internal static Vector3 PathDirection(NavigationAgent3D agent, Vector3 origin, Vector3 goal)
    {
        if (agent == null || NavigationServer3D.MapGetIterationId(agent.GetNavigationMap()) == 0)
            return Vector3.Zero;
        if (agent.TargetPosition.DistanceSquaredTo(goal) > 0.25f)
            agent.TargetPosition = goal;
        // A pending bake or an unreachable target must never trigger straight-line pursuit.
        var next = agent.GetNextPathPosition();
        if (agent.IsNavigationFinished() || agent.GetCurrentNavigationPathIndex() < 0)
            return Vector3.Zero;
        return (next - origin) with { Y = 0 };
    }

    private bool IsTaskTargetValid(AITask task)
    {
        if (task == null || !IsInstanceValid(task.Target) || task.Target.IsQueuedForDeletion())
            return false;

        if (task.Data.Type == TaskData.TaskTypes.Kill)
            return task.Target is AnimatedEntity actor && IsAlive(actor) && _combatAI?.CanTarget(actor) == true;

        return task.Data.State == TaskData.TaskStates.InProgress &&
            (task.Data.Type == TaskData.TaskTypes.Collect ||
             task.Data.Type == TaskData.TaskTypes.Loot && task.Target is Chest);
    }

    private static bool IsAlive(Entity entity) =>
        entity.Health == null || entity.Health.CurrentHealth > 0.0f;

    private void StopMoving()
    {
        _owner.Velocity = new Vector3(0.0f, _owner.Velocity.Y, 0.0f);

        // Не перебиваем анимацию атаки
        if (string.IsNullOrEmpty(_owner.ReplicatedAttack))
            _owner.PlayIdle();
    }

    private bool HasRequiredRace(TaskData data) =>
        data.RequiredRace == TaskData.Races.None || _owner.Race == data.RequiredRace;

    private bool HasRequiredSkills(TaskData data)
    {
        if (data.RequiredSkills == null || data.RequiredSkills.Count == 0)
            return true;

        if (_owner.Skills == null)
            return false;

        foreach (TaskData.Skills skill in data.RequiredSkills)
        {
            if (!_owner.Skills.Contains(skill))
                return false;
        }

        return true;
    }

    private bool IsServerAuthority() =>
        !Multiplayer.HasMultiplayerPeer() || Multiplayer.IsServer();
}
