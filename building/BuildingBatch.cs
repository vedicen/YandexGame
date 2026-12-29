using Godot;
using System.Collections.Generic;

internal sealed record BlockDefinition(string Path, Mesh Mesh, Material Material, Transform3D Visual,
	Shape3D[] Shapes, Transform3D[] ShapePoses, Vector3[] Connections, float MaxHealth,
	ToolType RequiredTool, Stack Drop, Texture2D BreakParticleTexture);

internal sealed class BuildingInstance(string id, BuildingBatch batch, Transform3D pose, float health)
{
	internal readonly string Id = id;
	internal readonly BuildingBatch Batch = batch;
	internal Transform3D Pose = pose;
	internal readonly Vector3 BatchOrigin = pose.Origin;
	internal float Health = health;
	internal int Slot;
}

public partial class BuildingBatch : PhysicalInstanceBatch
{
	internal BlockDefinition Definition { get; private set; }
	private BuildingSystem _system;
	private readonly List<BuildingInstance> _blocks = new();

	internal void Configure(BuildingSystem system, BlockDefinition definition)
	{
		_system = system;
		Definition = definition;
		Parts = definition.Shapes.Length;
	}

	internal void Add(BuildingInstance block)
	{
		block.Slot = _blocks.Count;
		if (_blocks.Count == Instances.InstanceCount)
		{
			// Changing InstanceCount clears the GPU buffer.
			Instances.InstanceCount = Mathf.Max(4, _blocks.Count * 2);
			foreach (var existing in _blocks) WriteVisual(existing);
		}
		_blocks.Add(block);
		for (int part = 0; part < Parts; part++)
		{
			uint owner = CreateShapeOwner(this);
			ShapeOwnerSetTransform(owner, GlobalTransform.AffineInverse() * block.Pose * Definition.ShapePoses[part]);
			ShapeOwnerAddShape(owner, Definition.Shapes[part]);
		}
		WriteVisual(block);
		Instances.VisibleInstanceCount = _blocks.Count;
	}

	private void WriteVisual(BuildingInstance block) =>
		Instances.SetInstanceTransform(block.Slot, GlobalTransform.AffineInverse() * block.Pose * Definition.Visual);

	internal void UpdatePose(BuildingInstance block)
	{
		WriteVisual(block);
		var pose = GlobalTransform.AffineInverse() * block.Pose;
		for (int i = 0; i < Parts; i++)
			ShapeOwnerSetTransform(ShapeFindOwner(block.Slot * Parts + i), pose * Definition.ShapePoses[i]);
	}

	internal bool Remove(BuildingInstance block)
	{
		// Move the last block into the gap. Only remove trailing shape owners,
		// so Jolt shape indices stay aligned with the compact render buffer.
		var last = _blocks[^1];
		if (last != block)
		{
			last.Slot = block.Slot;
			_blocks[last.Slot] = last;
			WriteVisual(last);
			for (int i = 0; i < Parts; i++)
				ShapeOwnerSetTransform(ShapeFindOwner(last.Slot * Parts + i),
					GlobalTransform.AffineInverse() * last.Pose * Definition.ShapePoses[i]);
		}
		_blocks.RemoveAt(_blocks.Count - 1);
		for (int i = Parts - 1; i >= 0; i--)
			RemoveShapeOwner(ShapeFindOwner(_blocks.Count * Parts + i));
		Instances.VisibleInstanceCount = _blocks.Count;
		return _blocks.Count == 0;
	}

	internal BuildingInstance FromShape(long shape)
	{
		int slot = SlotForShape(shape);
		return (uint)slot < _blocks.Count ? _blocks[slot] : null;
	}

	internal void Hit(BuildingInstance block, float amount, ToolType tool)
	{
		if (block == null || !Multiplayer.IsServer() ||
			tool != ToolType.AllTypes && Definition.RequiredTool != ToolType.None && Definition.RequiredTool != tool) return;
		// Resolve by stable ID after Jolt finishes flushing contact signals.
		Callable.From(() => _system.Damage(block, amount)).CallDeferred();
	}
}
