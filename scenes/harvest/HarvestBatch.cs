using Godot;
using static HarvestSystem;

// One body per MultiMesh. Shape indices never change: felled owners are disabled.
public partial class HarvestBatch : PhysicalInstanceBatch, IHarvestBatch
{
	public string Key { get; private set; }
	internal ToolType RequiredTool { get; private set; }
	internal float Health { get; private set; }
	internal Item Drop { get; private set; }
	internal int MinDrop { get; private set; }
	internal int MaxDrop { get; private set; }
	internal PackedScene Stump { get; private set; }
	internal float RegrowthDays { get; private set; }
	private RegrowthRule _regrowthRule;
	protected HarvestSystem _system;
	private Texture2D _particleTexture;
	private int[] _attempts;
	private Transform3D[] _original;
	internal int[] Attempts => _attempts;
	private Aabb _bounds;
	Aabb IHarvestBatch.WorldBounds => GlobalTransform * _bounds;

	public void Configure(HarvestSystem system, string key, BaseHarvest source,
		int[] attempts, Godot.Collections.Array<Transform3D> original, int parts)
	{
		_system = system;
		Key = key;
		RequiredTool = source.RequiredTool;
		Health = source.Health;
		Drop = source.Drop;
		MinDrop = source.MinDrop;
		MaxDrop = source.MaxDrop;
		Stump = source.Stump;
		RegrowthDays = source.RegrowthDays;
		_regrowthRule = source.Rule;
		_particleTexture = source.BreakParticleTexture;
		_attempts = attempts;
		_original = new Transform3D[original.Count];
		original.CopyTo(_original, 0);
		if (_original.Length > 0) _bounds = new Aabb(_original[0].Origin, Vector3.Zero);
		foreach (var pose in _original) _bounds = _bounds.Expand(pose.Origin);
		Parts = parts;
	}

	public override void _Ready()
	{
		base._Ready();
		_system.Register(this);
	}

	public override void _ExitTree() => _system.Unregister(this);

	bool IHarvestBatch.CanRegrow(int attempt)
	{
		int index = System.Array.BinarySearch(_attempts, attempt);
		return index >= 0 && _regrowthRule.Allows(_system, ToGlobal(_original[index].Origin));
	}

	internal Vector3 WorldPosition(int attempt) =>
		ToGlobal(_original[System.Array.BinarySearch(_attempts, attempt)].Origin);

	internal int CountStandingNearby(Vector3 position, float radiusSquared, int limit)
	{
		var transform = GlobalTransform;
		int count = 0;
		for (int i = 0; i < _original.Length; i++)
		{
			var origin = transform * _original[i].Origin;
			if (position.DistanceSquaredTo(origin) <= radiusSquared &&
				_system.IsStanding(Key, _attempts[i]) && ++count >= limit)
				break;
		}
		return count;
	}

	internal bool TryHit(long shape, StaticBody3D stump, Tool tool, Vector3 attacker)
	{
		int index = stump == null ? SlotForShape(shape) : stump.GetMeta("index").AsInt32();
		if (index < 0 || index >= _attempts.Length || (RequiredTool != tool.ToolKind && tool.ToolKind != ToolType.AllTypes)) return false;
		// Jolt is flushing contact signals. Change shapes and spawn loot after the flush.
		CallDeferred(MethodName.ResolveHit, index, stump != null, tool, attacker);
		return true;
	}

	private void ResolveHit(int index, bool stump, Tool tool, Vector3 attacker)
	{
		if (IsInsideTree() && !IsQueuedForDeletion())
			_system.Hit(this, _attempts[index], stump, tool.ToolKind, tool.Damage, attacker);
	}

	protected bool HitStanding(int shape, ToolType toolKind, float damage, Vector3 attacker)
	{
		int index = SlotForShape(shape);
		return index >= 0 && index < _attempts.Length &&
			_system.Hit(this, _attempts[index], false, toolKind, damage, attacker);
	}

	void IHarvestBatch.Apply(Change change, Vector3 direction)
	{
		int index = System.Array.BinarySearch(_attempts, change.Attempt);
		if (index < 0) return;
		var original = _original[index];
		bool standing = change.Stage == Stage.Standing;
		SetEnabled(index, original, standing);
		ApplyVisuals(index, original, change.Stage, direction);
		if (direction != Vector3.Zero)
			Chips(ParticlePosition(original, change.Stage, direction));
	}

	protected virtual void ApplyVisuals(int index, Transform3D original, Stage stage, Vector3 direction) { }

	protected virtual Vector3 ParticlePosition(Transform3D original, Stage stage, Vector3 direction) =>
		original.Origin - direction * 0.55f;

	internal virtual Vector3 DropPosition(int attempt, Vector3 away) =>
		WorldPosition(attempt) - away * 0.9f + Vector3.Up * 0.25f;

	private void Chips(Vector3 position)
	{
		var chips = new CpuParticles3D
		{
			Position = position, OneShot = true, Amount = 12, Lifetime = 0.5,
			Direction = Vector3.Up, Spread = 85, InitialVelocityMin = 2, InitialVelocityMax = 4,
			Explosiveness = 1, AngularVelocityMax = 720,
			Mesh = new BoxMesh { Size = new Vector3(0.035f, 0.09f, 0.025f),
				Material = new StandardMaterial3D { AlbedoTexture = _particleTexture } }
		};
		AddChild(chips);
		chips.Finished += chips.QueueFree;
		chips.Restart();
	}
}
