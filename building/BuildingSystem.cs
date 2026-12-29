using Godot;
using System.Collections.Generic;
using System.Linq;

public partial class BuildingSystem : Node3D
{
	private const int ChunkSize = 32;
	private readonly Dictionary<string, BlockDefinition> _definitions = new();
	private readonly Dictionary<(Vector2I, string), BuildingBatch> _batches = new();
	private readonly Dictionary<string, BuildingInstance> _blocks = new();
	private readonly Dictionary<Vector3I, List<(string Id, Vector3 Point)>> _connections = new();
	internal IEnumerable<BuildingInstance> Instances => _blocks.Values;
	internal bool Contains(string id) => _blocks.ContainsKey(id);

	// Only block templates are cached. Interactive buildings remain individual scenes.
	internal Node3D Create(PackedScene scene, string id, Vector3 position, float yaw, float health)
	{
		string path = scene.ResourcePath;
		if (!_definitions.TryGetValue(path, out var definition))
		{
			var node = scene.Instantiate<Node3D>();
			if (node is not BuildingSource source) return node;
			try
			{
				if (source.Mesh == null || source.Shapes.Length == 0 ||
					source.Shapes.Length != source.ShapePoses.Count || source.Shapes.Any(shape => shape == null))
				{
					GD.PushError($"Invalid building mesh or shapes: {path}");
					return null;
				}
				definition = new(path, source.Mesh, source.MaterialOverride, source.Transform,
					source.Shapes, source.ShapePoses.ToArray(), source.Connections, source.MaxHealth,
					source.RequiredTool, source.Drop, source.BreakParticleTexture ?? GD.Load<Texture2D>(
						source.RequiredTool == ToolType.Pickaxe ? "res://textures/granite.tres" : "res://textures/wood_chip.svg"));
				_definitions.Add(path, definition);
			}
			finally { source.Free(); }
		}

		var chunk = Chunk(position);
		if (!_batches.TryGetValue((chunk, path), out var batch))
		{
			var renderer = new MultiMeshInstance3D
			{
				// New and compacted slots teleport, never interpolate from their old contents.
				PhysicsInterpolationMode = PhysicsInterpolationModeEnum.Off,
				Position = ToLocal(new Vector3(chunk.X * ChunkSize, 0, chunk.Y * ChunkSize)),
				MaterialOverride = definition.Material,
				Multimesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = definition.Mesh }
			};
			batch = new BuildingBatch();
			batch.Configure(this, definition);
			renderer.AddChild(batch);
			AddChild(renderer);
			_batches.Add((chunk, path), batch);
		}
		var block = new BuildingInstance(id, batch, new Transform3D(new Basis(Vector3.Up, yaw), position),
			health < 0 ? definition.MaxHealth : Mathf.Min(health, definition.MaxHealth));
		_blocks.Add(id, block);
		batch.Add(block);
		IndexConnections(block);
		return batch;
	}

	private void IndexConnections(BuildingInstance block)
	{
		foreach (var local in block.Batch.Definition.Connections)
		{
			var point = block.Pose * local;
			var cell = Cell(point);
			if (!_connections.TryGetValue(cell, out var list)) _connections[cell] = list = new();
			list.Add((block.Id, point));
		}
	}

	private static Vector2I Chunk(Vector3 point) =>
		new(Mathf.FloorToInt(point.X / ChunkSize), Mathf.FloorToInt(point.Z / ChunkSize));

	private static Vector3I Cell(Vector3 point) => (Vector3I)(point / 2f).Floor();

	internal bool TrySnap(Transform3D pose, Vector3[] markers, out Vector3 offset)
	{
		offset = Vector3.Zero;
		float best = 0.9f * 0.9f;
		bool found = false;
		foreach (var marker in markers)
		{
			var point = pose * marker;
			var cell = Cell(point);
			for (int x = -1; x <= 1; x++)
			for (int y = -1; y <= 1; y++)
			for (int z = -1; z <= 1; z++)
			{
				if (!_connections.TryGetValue(cell + new Vector3I(x, y, z), out var list)) continue;
				foreach (var target in list)
				{
					float distance = point.DistanceSquaredTo(target.Point);
					if (distance >= best) continue;
					best = distance;
					offset = target.Point - point;
					found = true;
				}
			}
		}
		return found;
	}

	internal void Damage(BuildingInstance block, float amount)
	{
		if (!IsInsideTree() || !Multiplayer.IsServer() || amount <= 0 ||
			!_blocks.TryGetValue(block.Id, out var current) || current != block) return;
		SetHealth(block.Id, Mathf.Max(0, block.Health - amount));
		var world = GetParent<NetworkManager>();
		if (block.Health == 0)
		{
			var drop = block.Batch.Definition.Drop;
			if (drop?.Item != null)
				world.DropResource(drop.Item, drop.ItemCount, block.Pose.Origin + Vector3.Up * 0.25f);
		}
		world.BroadcastBlockHealth(block.Id, block.Health);
	}

	internal bool SetHealth(string id, float health)
	{
		if (!_blocks.TryGetValue(id, out var block)) return false;
		bool damaged = health < block.Health;
		block.Health = health;
		if (damaged)
		{
			// The batch itself disappears when its last block breaks.
			var definition = block.Batch.Definition;
			var center = block.Pose * definition.Visual * definition.Mesh.GetAabb().GetCenter();
			BreakParticles.Emit(this, ToLocal(center), definition.BreakParticleTexture);
		}
		if (health <= 0) Remove(id);
		return true;
	}

	internal void MoveBlock(string id, Transform3D pose)
	{
		if (!_blocks.TryGetValue(id, out var block)) return;
		UnindexConnections(block);
		block.Pose = pose;
		block.Batch.UpdatePose(block);
		IndexConnections(block);
	}

	private void UnindexConnections(BuildingInstance block)
	{
		foreach (var local in block.Batch.Definition.Connections)
		{
			var point = block.Pose * local;
			var cell = Cell(point);
			var list = _connections[cell];
			list.Remove((block.Id, point));
			if (list.Count == 0) _connections.Remove(cell);
		}
	}

	internal bool Remove(string id)
	{
		if (!_blocks.Remove(id, out var block)) return false;
		var batch = block.Batch;
		UnindexConnections(block);
		if (batch.Remove(block))
		{
			_batches.Remove((Chunk(block.BatchOrigin), batch.Definition.Path));
			batch.GetParent().QueueFree();
		}
		return true;
	}
}
