using Godot;

public partial class EnemyAIComponent : Node
{
    [Export] public Area3D DetectionArea { get; set; }
    [Export] public double RescanInterval { get; set; } = 0.5;
    private AnimatedEntity _owner;
    private NavigationAgent3D _navigationAgent;
    private EnemyCombatAIComponent _combatAI;
    private AnimatedEntity _target;
    private double _rescanTimer;
    private bool _wandering;
    private double _idleTimer;
    internal WorkerPlanner Work { get; private set; }

    public override void _Ready()
    {
        _owner = GetParent<AnimatedEntity>();
        _navigationAgent = _owner.GetNodeOrNull<NavigationAgent3D>("NavigationAgent3D");
        _combatAI = _owner.GetNodeOrNull<EnemyCombatAIComponent>("EnemyCombatAIComponent");
        ResetWander();
        if (_owner is AnimatedEnemy enemy)
        {
            Work = new WorkerPlanner(enemy, _navigationAgent);
            enemy.AddToGroup("commandable");
        }
        if (DetectionArea == null) return;
        DetectionArea.BodyEntered += OnBodyEntered;
        DetectionArea.BodyExited += OnBodyExited;
    }

    public override void _ExitTree()
    {
        Work?.Pause();
        if (!IsInstanceValid(DetectionArea)) return;
        DetectionArea.BodyEntered -= OnBodyEntered;
        DetectionArea.BodyExited -= OnBodyExited;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!Multiplayer.IsServer() || !Alive(_owner)) return;
        _rescanTimer -= delta;
        if (_rescanTimer <= 0)
        {
            _rescanTimer = RescanInterval;
            _combatAI?.TryRegenerate();
            RescanTargets();
        }
        if (_target != null)
        {
            if (Alive(_target) && _combatAI.CanTarget(_target))
            {
                _combatAI.ProcessTarget(_target, delta);
                return;
            }
            EndCombat();
        }
        if (Work?.Busy == true && GetTree().CurrentScene is NetworkManager world)
        {
            if (_wandering) ResetWander();
            Work.Tick(world, delta);
        }
        else ProcessIdle(delta);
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
            // Abandon blocked routes even if the navigation mesh still shows a path.
            _idleTimer = _wandering ? 15.0 : GD.RandRange(1.0, 2.0);
        }
        if (_wandering)
        {
            var direction = PathDirection(_navigationAgent, _owner.GlobalPosition, _navigationAgent.TargetPosition);
            if (_idleTimer > 0 && !direction.IsZeroApprox() && _navigationAgent.IsTargetReachable())
            {
                direction = direction.Normalized();
                _owner.Velocity = direction * (_owner.Attributes.MoveSpeed * 0.5f) + Vector3.Up * _owner.Velocity.Y;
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
        var map = _navigationAgent.GetNavigationMap();
        if (!map.IsValid || NavigationServer3D.MapGetIterationId(map) == 0) return false;
        var origin = _owner.GlobalPosition;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var offset = Vector3.Forward.Rotated(Vector3.Up, GD.Randf() * Mathf.Tau) * (7f + GD.Randf() * 3f);
            var goal = NavigationServer3D.MapGetClosestPoint(map, origin + offset);
            if (goal.DistanceTo(origin + offset) > 2f) continue;
            _navigationAgent.TargetPosition = goal - Vector3.Up * _navigationAgent.PathHeightOffset;
            return true;
        }
        return false;
    }

    private static bool Alive(Entity actor) => IsInstanceValid(actor) && !actor.IsQueuedForDeletion() &&
        (actor.Health == null || actor.Health.CurrentHealth > 0);

    private void OnBodyEntered(Node3D body)
    {
        if (body is AnimatedEntity) _rescanTimer = 0;
    }

    private void OnBodyExited(Node3D body)
    {
        if (body is not AnimatedEntity actor || !Multiplayer.IsServer()) return;
        _combatAI?.ForgetAttacker(actor);
        if (actor == _target) EndCombat();
    }

    internal void OnAttacked(AnimatedEntity attacker)
    {
        if (!Multiplayer.IsServer() || _combatAI?.TryProvoke(attacker) != true) return;
        if (_target != null && _target != attacker) EndCombat();
        _rescanTimer = 0;
    }

    private void EndCombat()
    {
        _target = null;
        _combatAI.StopCombat();
        StopMoving();
        _rescanTimer = 0;
    }

    private void RescanTargets()
    {
        if (_target != null || _combatAI == null || DetectionArea == null) return;
        float nearest = float.PositiveInfinity;
        foreach (var body in DetectionArea.GetOverlappingBodies())
        {
            if (body is not AnimatedEntity actor || !Alive(actor) || !_combatAI.CanTarget(actor)) continue;
            float distance = _combatAI.IsAttacker(actor) ? -1 : _owner.GlobalPosition.DistanceSquaredTo(actor.GlobalPosition);
            if (distance >= nearest) continue;
            nearest = distance;
            _target = actor;
        }
        if (_target == null) return;
        ResetWander();
        Work?.Pause();
        if (_navigationAgent != null) _navigationAgent.TargetPosition = _target.GlobalPosition;
    }

    internal static Vector3 PathDirection(NavigationAgent3D agent, Vector3 origin, Vector3 goal)
    {
        if (agent == null || NavigationServer3D.MapGetIterationId(agent.GetNavigationMap()) == 0)
            return Vector3.Zero;
        if (agent.TargetPosition.DistanceSquaredTo(goal) > 0.25f)
            agent.TargetPosition = goal;
        var next = agent.GetNextPathPosition();
        if (agent.IsNavigationFinished() || agent.GetCurrentNavigationPathIndex() < 0)
            return Vector3.Zero;
        return (next - origin) with { Y = 0 };
    }

    private void StopMoving()
    {
        _owner.Velocity = Vector3.Up * _owner.Velocity.Y;
        if (string.IsNullOrEmpty(_owner.ReplicatedAttack)) _owner.PlayIdle();
    }
}
