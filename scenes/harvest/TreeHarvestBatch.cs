using Godot;
using System.Collections.Generic;
using static HarvestSystem;

public partial class TreeHarvestBatch : HarvestBatch
{
	public const uint StumpLayer = 1u << 25;
	private readonly Dictionary<int, StaticBody3D> _stumps = new();
	private readonly Dictionary<int, Tween> _shakes = new();

	internal bool FellOnImpact(int shape, Vector3 attacker) =>
		HitStanding(shape, ToolType.Axe, Health, attacker);

	public override void _Ready()
	{
		AddToGroup("navigation_trunks");
		base._Ready();
	}

	internal override Vector3 DropPosition(int attempt, Vector3 away) =>
		WorldPosition(attempt) - away * 0.9f + Vector3.Up;

	protected override Vector3 ParticlePosition(Transform3D original, Stage stage, Vector3 direction) =>
		original.Origin + Vector3.Up * (stage == Stage.Removed ? 0.25f : 1f);

	protected override void ApplyVisuals(int index, Transform3D original, Stage stage, Vector3 direction)
	{
		if (_shakes.Remove(index, out var shake)) shake.Kill();
		if (_stumps.Remove(index, out var old)) old.QueueFree();
		if (stage == Stage.Stump)
		{
			var stump = new StaticBody3D { CollisionLayer = StumpLayer, CollisionMask = 0,
				Position = original.Origin };
			stump.SetMeta("index", index);
			stump.AddChild(Stump.Instantiate());
			stump.AddChild(new CollisionShape3D { Shape = new CylinderShape3D { Height = 1.7f, Radius = 0.6f },
				Position = Vector3.Up * 0.8f });
			AddChild(stump);
			_stumps[index] = stump;
		}
		if (direction == Vector3.Zero) return;
		Vector3 axis = Vector3.Up.Cross(direction).Normalized();
		if (stage == Stage.Standing)
		{
			var tween = CreateTween();
			_shakes[index] = tween;
			tween.TweenMethod(Callable.From<float>(t => Instances.SetInstanceTransform(index,
				original.RotatedLocal((original.Basis.Inverse() * axis).Normalized(),
					Mathf.Sin(t * Mathf.Tau) * 0.035f * (1 - t)))), 0f, 1f, 0.28);
			tween.TweenCallback(Callable.From(() => _shakes.Remove(index)));
		}
		else if (stage == Stage.Stump || Stump == null)
		{
			var falling = new MeshInstance3D { Mesh = Instances.Mesh, Transform = original };
			AddChild(falling);
			var tween = falling.CreateTween();
			tween.TweenMethod(Callable.From<float>(angle =>
				falling.Basis = original.Basis.Rotated(axis, angle)), 0f, Mathf.Pi / 2, 1.8)
				.SetTrans(Tween.TransitionType.Quart).SetEase(Tween.EaseType.In);
			tween.TweenProperty(falling, "position:y", original.Origin.Y - 4, 1.2).SetDelay(0.6);
			tween.TweenCallback(Callable.From(falling.QueueFree));
		}
	}
}
