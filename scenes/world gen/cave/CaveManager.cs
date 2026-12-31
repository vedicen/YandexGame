using Godot;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

public partial class CaveManager : Node3D
{
	[Export(PropertyHint.Range, "1,3,1")] public int MaxLevels { get; set; } = 3;
	[Export(PropertyHint.Range, "0,1,0.01")] public float NextLevelChance { get; set; } = 0.8f;
	[Export(PropertyHint.Range, "24,60,1,suffix:m")] public float LevelDepth { get; set; } = 24;
	[Export(PropertyHint.Range, "0.001,0.1,0.001")] public float MagmaticityScale { get; set; } = 0.015f;
	// CaveBiom is a GDScript Resource. Keep the inspector's element type.
	[Export(PropertyHint.TypeString, "24/17:CaveBiom")]
	public Godot.Collections.Array CaveBiomes { get; set; } = new();
	[Export(PropertyHint.Range, "0,12,0.5,suffix:m")]
	public float EntranceBlendRadius { get; set; } = 4f;
	public int EntranceTextureId { get; set; } = -1;
	[Export] public float TunnelRadius { get; set; } = 2.5f;
	[Export(PropertyHint.Range, "0.7,1,0.01")] public float MinWidthScale { get; set; } = 0.72f;
	[Export(PropertyHint.Range, "1,2,0.01")] public float MaxWidthScale { get; set; } = 1.6f;
	// Глубина первого спуска по вертикали
	[Export] public float InitialDescentLength { get; set; } = 10.0f;
	// Уклон первого спуска от горизонтали (должен быть меньше FloorMaxAngle игрока)
	[Export(PropertyHint.Range, "10,42,1")] public float DescentAngle { get; set; } = 40.0f;
	// Below the fine entrance grid, coarse voxel faces can be steeper than
	// their centreline. Leave headroom below the player's 45 degree limit.
	internal float RampAngle => Mathf.DegToRad(Math.Clamp(DescentAngle, 10, 32));
	internal float LandingLength => TunnelRadius * (1 + Mathf.Clamp(MaxWidthScale, 1, 2)) + TunnelCellSize + 2;
	internal float LeadLength => Math.Max(LandingLength, RoomSize.Length() * 0.5f + TunnelRadius + TunnelCellSize + 1);
	// Радиус дыры в земле вокруг точки входа
	[Export] public float HoleRadius { get; set; } = 2.5f;
	// Куда ведёт вход (поворот вокруг Y), 0 = в сторону -Z
	[Export(PropertyHint.Range, "-180,180,1")] public float EntranceYaw { get; set; } = 0.0f;
	[Export] public int BranchDepth { get; set; } = 3;
	[Export] public int BranchesPerJunction { get; set; } = 2;
	[Export] public float MinEdgeLength { get; set; } = 16.0f;
	[Export] public float MaxEdgeLength { get; set; } = 30.0f;
	[Export(PropertyHint.Range, "0,64,0.05")] public float Km2PerCave { get; set; } = 0.8f;
	[Export(PropertyHint.Range, "0,1,0.01")] public float RoomChance { get; set; } = 0.3f;
	[Export] public Vector3 RoomSize { get; set; } = new(10, 5, 10);
	[Export(PropertyHint.Range, "8,64,1")] public int ChunkSize { get; set; } = 16;
	[Export(PropertyHint.Range, "0,1,0.01")] public float LoopChance { get; set; } = 0.4f;
	[Export(PropertyHint.Range, "0,0.2,0.01")] public float MaxGrade { get; set; } = 0.16f;
	public bool LargeCaves { get; set; }
	internal const float LargeReach = 180f;
	[Export] public float CurveAmount { get; set; } = 5.0f;
	// Воксель туннеля: больше = меньше треугольников в коллизии
	[Export] public float TunnelCellSize { get; set; } = 1.5f;
	// Воксель входа: меньше = глаже стык с землёй
	[Export] public float EntranceCellSize { get; set; } = 0.8f;

	// Угол между ветками (радианы)
	[Export] public float BranchSpread { get; set; } = 1.6f;
	// Рисует осевые линии графа красным сквозь стены
	[Export] public bool DebugGraph { get; set; }

	// Насколько широко скруглён край входа (метры)
	[Export(PropertyHint.Range, "0.2,2.5,0.1")] public float EntranceRoundness { get; set; } = 1.4f;

	private readonly Dictionary<Vector2I, Vector3> _sites = new();
	private readonly Dictionary<Vector2I, CaveInstance> _loaded = new();
	private int _seed;
	private int _regionSize;
	internal ContinentalMap Surface;
	internal FastNoiseLite Magma;

	public void PlanCaves(int seed, int regionSize, ContinentalMap surface)
	{
		_seed = seed;
		_regionSize = regionSize;
		Magma = new FastNoiseLite { Seed = seed ^ 0x5C0AD913, Frequency = MagmaticityScale,
			FractalOctaves = 2 };
		Surface = surface;
		_sites.Clear();
		if (Km2PerCave <= 0) return;
		// Preserve the starting area's original seeded entrances. Keep
		// the entrance patch inside one region so its cut has one owner.
		int half = regionSize * 16;
		float spacing = Mathf.Sqrt(Math.Max(0.25f, Km2PerCave)) * 1000;
		int count = Mathf.RoundToInt(Mathf.Pow(2 * half / spacing, 2));
		using var rng = new RandomNumberGenerator { Seed = (uint)seed ^ 0xC4A3F175u };
		for (int attempt = 0; attempt < count * 100 && _sites.Count < count; attempt++)
		{
			var key = new Vector2I(rng.RandiRange(-16, 15), rng.RandiRange(-16, 15));
			if (_sites.ContainsKey(key)) continue;
			var point = new Vector3(key.X * regionSize + rng.RandiRange(40, regionSize - 40),
				0, key.Y * regionSize + rng.RandiRange(40, regionSize - 40));
			if (Math.Max(Math.Abs(point.X), Math.Abs(point.Z)) > half - 128) continue;
			if (!DryEntrance(point)) continue;
			bool crowded = false;
			foreach (var other in _sites.Values)
				if (point.DistanceSquaredTo(other) < spacing * spacing * 0.20f)
				{
					crowded = true;
					break;
				}
			if (!crowded) _sites.Add(key, point);
		}
	}

	private static bool InStartArea(Vector2I key) =>
		key.X is >= -16 and < 16 && key.Y is >= -16 and < 16;

	private static int SiteId(Vector2I key) => InStartArea(key)
		? (key.X + 16) * 32 + key.Y + 16
		: unchecked(key.X * 73856093 ^ key.Y * 19349663);

	// Outside the starting area, decide each site independently of visit order.
	// Only loaded entrances need to stay in memory.
	internal bool TrySite(Vector2I key, out Vector3 point)
	{
		if (_sites.TryGetValue(key, out point)) return true;
		if (InStartArea(key) || Km2PerCave <= 0 || _regionSize == 0) return false;
		using var rng = new RandomNumberGenerator { Seed = (uint)(_seed ^ SiteId(key)) ^ 0xC4A3F175u };
		float area = _regionSize * _regionSize / 1000000f;
		if (rng.Randf() >= area / Math.Max(0.25f, Km2PerCave)) return false;
		point = new Vector3(key.X * _regionSize + rng.RandiRange(40, _regionSize - 40),
			0, key.Y * _regionSize + rng.RandiRange(40, _regionSize - 40));
		return DryEntrance(point);
	}

	private bool DryEntrance(Vector3 site)
	{
		// Leave room for the mouth and its surrounding 16 m water tiles.
		for (int z = -32; z <= 32; z += 8)
			for (int x = -32; x <= 32; x += 8)
				if (Surface.HeightAt(site.X + x, site.Z + z) < Surface.SeaLevel + 0.5f ||
					Surface.OnRoute(site.X + x, site.Z + z, 4f))
					return false;
		return true;
	}

	public Vector3[] GetEntrances() => new List<Vector3>(_sites.Values).ToArray();

	internal Vector3? NearestEntrance(Vector3 origin)
	{
		if (_sites.Count == 0) return null;
		origin.Y = 0;
		var nearest = Vector3.Zero;
		float best = float.PositiveInfinity;
		foreach (var site in _sites.Values)
		{
			float distance = site.DistanceSquaredTo(origin);
			if (distance >= best) continue;
			best = distance;
			nearest = site;
		}
		nearest.Y = Surface.HeightAt(nearest.X, nearest.Z);
		return nearest;
	}

	public void ShowGraphs(bool visible)
	{
		DebugGraph = visible;
		foreach (var cave in _loaded.Values) cave.ShowGraph(visible);
	}

	public bool HasPendingCaves()
	{
		foreach (var cave in _loaded.Values)
			if (cave.Pending) return true;
		return false;
	}

	public override void _Process(double delta)
	{
		ulong deadline = Time.GetTicksUsec() + 2500;
		foreach (var cave in _loaded.Values)
		{
			if (!cave.Pending) continue;
			cave.Publish(deadline);
			if (Time.GetTicksUsec() >= deadline) break;
		}
	}

	// A tunnel can continue into the adjacent terrain region. A remote
	// player still needs the entrance region that owns the entire cave.
	public Godot.Collections.Array<Vector2I> NearbyRegions(Vector3 position)
	{
		var result = new Godot.Collections.Array<Vector2I>();
		float run = 1f / Mathf.Tan(RampAngle);
		float reach = InitialDescentLength * run + LandingLength
			+ BranchDepth * MaxEdgeLength + CurveAmount + RoomSize.Length() + 16;
		if (LargeCaves) reach = Math.Max(reach, LargeReach + RoomSize.Length() + 16);
		reach += (MaxLevels - 1) * (BranchDepth * MaxEdgeLength + LevelDepth * 1.22f * run
			+ CurveAmount + LandingLength + LeadLength);
		if (_regionSize == 0 || Km2PerCave <= 0) return result;
		for (int x = Mathf.FloorToInt((position.X - reach) / _regionSize); x <= Mathf.FloorToInt((position.X + reach) / _regionSize); x++)
		for (int z = Mathf.FloorToInt((position.Z - reach) / _regionSize); z <= Mathf.FloorToInt((position.Z + reach) / _regionSize); z++)
		{
			var key = new Vector2I(x, z);
			if (TrySite(key, out var point) && (point - position).Slide(Vector3.Up).LengthSquared() <= reach * reach)
				result.Add(key);
		}
		return result;
	}

	public Vector3 LoadRegion(Vector2I key)
	{
		if (!TrySite(key, out var point)) return Vector3.Inf;
		_sites[key] = point;
		int siteId = SiteId(key);
		int seed = unchecked(_seed ^ (siteId + 1) * (int)0x9E3779B9);
		if (!_loaded.ContainsKey(key))
		{
			float yaw = EntranceYaw + (uint)seed % 360;
			// Prefer a descent into the hillside. A downhill entrance can
			// leave too little rock over even the first junction.
			Vector3 forward = Vector3.Forward.Rotated(Vector3.Up, Mathf.DegToRad(yaw));
			float Ahead(Vector3 p) => Surface.HeightAt(p.X, p.Z);
			if (Ahead(point + forward * 22) < Ahead(point - forward * 22)) yaw += 180;
			CreateCave(key, point, seed, yaw);
		}
		return point;
	}

	public CaveInstance CreateCave(Vector2I key, Vector3 point, int seed, float yaw)
	{
		if (_loaded.TryGetValue(key, out var existing)) return existing;
		var cave = new CaveInstance { Name = $"Cave_{key.X}_{key.Y}", Region = key };
		AddChild(cave);
		cave.GlobalPosition = point;
		_loaded.Add(key, cave);
		cave.Generate(this, point, seed, yaw);
		return cave;
	}

	public void UnloadRegion(Vector2I key)
	{
		if (!InStartArea(key)) _sites.Remove(key);
		if (!_loaded.Remove(key, out var cave)) return;
		RemoveChild(cave);
		cave.QueueFree();
	}

	public string BiomeNameAt(Vector3 position)
	{
		foreach (var cave in _loaded.Values)
			if (cave.ContainsTunnel(position)) return cave.BiomeNameAt(position);
		return "";
	}

	public bool ContainsTunnel(Vector3 position)
	{
		foreach (var cave in _loaded.Values)
			if (cave.ContainsTunnel(position)) return true;
		return false;
	}

	public bool IsBelowEntrance(Vector3 position)
	{
		foreach (var cave in _loaded.Values)
			if (cave.IsBelowEntrance(position)) return true;
		return false;
	}
}

public partial class CaveInstance : Node3D
{
	internal Vector2I Region;
	private CaveManager _settings;
	private float TunnelRadius, EntranceRoundness, TunnelCellSize, EntranceCellSize;
	private int _chunkSize;
	private readonly List<Vector3> _cut = new();
	private Task<Queue<Chunk>> _work;
	private readonly CancellationTokenSource _cancel = new();
	private IEnumerator<bool> _preparation;
	private Queue<Chunk> _chunks;
	private ShaderMaterial _material;
	internal bool Pending => _preparation != null || _work != null || _chunks != null;

	public override void _ExitTree()
	{
		_preparation?.Dispose();
		_cancel.Cancel();
	}
	private readonly List<Vector3> _rooms = new();
	private Vector3 _roomHalf;
	private Node _generator;
	private GodotObject _terrainData;
	private float _spacing = 1.0f;
	private readonly Dictionary<Vector2I, float> _heights = new();
	private Vector2I _areaMin;
	private Vector2I _areaMax;
	[Flags]
	private enum Patch { None = 0, X = 1, Z = 2, Both = X | Z }
	private readonly Dictionary<Vector2I, Patch> _patchCells = new();
	private readonly List<Vector3> _rimCollision = new();
	private readonly List<Vector3> _rimVisual = new();
	private float _minGround;
	private Vector3 _meshOrigin;
	private CaveSegment[] _entranceSegments;
	// Зона мелких вокселей, в индексах крупных кубов [min, max)
	private Vector3I _boxMin;
	private Vector3I _boxMax;

	private readonly List<Vector3[]> _edges = new();
	private readonly List<CaveSegment> _segments = new();
	private readonly Dictionary<Vector3I, float> _field = new();
	private float _entranceY;

	// Разбиение куба на 6 тетраэдров вокруг диагонали 0-7.
	// Биты номера угла: 1 = X, 2 = Y, 4 = Z.
	private static readonly int[][] Tetrahedra =
	{
		new[] { 0, 1, 3, 7 }, new[] { 0, 3, 2, 7 }, new[] { 0, 2, 6, 7 },
		new[] { 0, 6, 4, 7 }, new[] { 0, 4, 5, 7 }, new[] { 0, 5, 1, 7 }
	};

	internal void Generate(CaveManager settings, Vector3 entrance, int seed, float yaw)
	{
		_preparation = Prepare(settings, entrance, seed, yaw);
	}

	private IEnumerator<bool> Prepare(CaveManager settings, Vector3 entrance, int seed, float yaw)
	{
		_settings = settings;
		_oreSeed = seed;
		PrepareBiomes(settings);
		TunnelRadius = settings.TunnelRadius;
		EntranceRoundness = settings.EntranceRoundness;
		TunnelCellSize = settings.TunnelCellSize;
		EntranceCellSize = settings.EntranceCellSize;
		_chunkSize = Math.Max(8, settings.ChunkSize);
		_roomHalf = settings.RoomSize.Max(Vector3.One * 3) * 0.5f;
		// A null scene override becomes zero in C#. Never divide voxel bounds by zero.
		if (TunnelCellSize <= 0 || EntranceCellSize <= 0 ||
			TunnelRadius <= 0 || EntranceRoundness <= 0)
		{
			GD.PushError("Invalid cave dimensions. Reset CaveManager properties in base_scene.tscn.");
			yield break;
		}
		_entranceY = entrance.Y;

		FindTerrain();
		if (_terrainData != null)
		{
			float ground = SurfaceHeight(entrance.X, entrance.Z);
			entrance.Y = ground;
			_entranceY = ground;
		}

		using var rng = new RandomNumberGenerator { Seed = (uint)seed };

		float angle = Mathf.DegToRad(Mathf.Clamp(settings.DescentAngle, 10.0f, 42.0f));
		Vector3 forward = Vector3.Forward.Rotated(Vector3.Up, Mathf.DegToRad(yaw));
		Vector3 side = forward.Cross(Vector3.Up);

		// Пол начинается на уровне земли у заднего края дыры.
		// mouth - точка оси над этим краем (ось всегда выше пола).
		Vector3 mouth = entrance - forward * settings.HoleRadius + Vector3.Up * (TunnelRadius / Mathf.Cos(angle));
		Vector3 slope = forward * Mathf.Cos(angle) + Vector3.Down * Mathf.Sin(angle);
		// Торец уведён над землю и срезается
		Vector3 top = mouth - slope * TunnelRadius;
		// Прямой участок через дыру, изгиб начинается уже под землёй
		Vector3 knee = mouth + slope * (TunnelRadius * 4.0f);

		float drop = Mathf.Max(1.0f, knee.Y - (entrance.Y - settings.InitialDescentLength));
		Vector3 first = knee + forward * (drop / Mathf.Tan(settings.RampAngle)) + Vector3.Down * drop;
		// Изгиб только вбок, поэтому уклон нигде не превышает DescentAngle
		Vector3 control = knee.Lerp(first, 0.5f) + side * rng.RandfRange(-settings.CurveAmount, settings.CurveAmount);

		var descent = new List<Vector3> { top, mouth };
		int samples = Math.Max(18, Mathf.CeilToInt(knee.DistanceTo(first) / 2.0f));
		descent.AddRange(SampleCurve(knee, control, first, samples));
		_entranceSegments = new CaveSegment[descent.Count - 1];
		for (int i = 0; i < _entranceSegments.Length; i++)
			_entranceSegments[i] = new CaveSegment(descent[i], descent[i + 1]);
		// The horizontal exit belongs to the underground mesh, not the terrain cut.
		for (int attempt = 0; attempt < 9; attempt++)
		{
			float turn = (attempt % 2 == 0 ? 1 : -1) * ((attempt + 1) / 2) * 0.35f;
			var heading = forward.Rotated(Vector3.Up, turn);
			var landing = first + heading * settings.LandingLength;
			if (!Underground(new[] { first, landing })) continue;
			descent.Add(landing);
			first = landing;
			forward = heading;
			break;
		}
		_edges.Add(descent.ToArray());

		_meshOrigin = GlobalPosition;
		yield return true;
		foreach (var step in BuildLevels(first, forward, seed, settings.RampAngle, rng)) yield return step;
		foreach (var step in BuildWidths(seed)) yield return step;
		_roofHeights.Clear();
		_roofHeights.TrimExcess();
		ShowGraph(settings.DebugGraph);
		yield return true;
		foreach (var step in PrepareTerrainCut()) yield return step;
		ComputeEntranceBox(_edges[0][1]);
		// All Terrain3D access stays on the main thread. Include the cells
		// touched by clipping and interpolation at both sides of the fine grid.
		var lo = (Vector3I)((Vector3)_boxMin * (TunnelCellSize / _spacing)).Floor();
		var hi = (Vector3I)((Vector3)_boxMax * (TunnelCellSize / _spacing)).Ceil();
		for (int x = lo.X - 2; x <= hi.X + 2; x++)
		{
			for (int z = lo.Z - 2; z <= hi.Z + 2; z++)
				VertexHeight(new Vector2I(x, z));
			yield return true;
		}
		_snapshotReady = true;
		_work = Task.Run(BuildCaveMesh, _cancel.Token);
		GD.Print($"Cave {entrance}: seed={seed}, levels={_levelStarts.Count}, edges={_edges.Count}, rooms={_rooms.Count}.");
	}

	private void GrowGraph(Vector3 origin, Vector3 incoming, int depth, RandomNumberGenerator rng)
	{
		if (depth <= 0 || _edges.Count - _levelStart >= 96) return;
		int max = Math.Clamp(_settings.BranchesPerJunction, 1, 5);
		int branches = depth == _settings.BranchDepth ? max : rng.RandiRange(1, max);
		float spread = _settings.BranchSpread * rng.RandfRange(0.65f, 1.15f);
		for (int i = 0; i < branches; i++)
		{
			float yaw = (i - (branches - 1) * 0.5f) * spread + rng.RandfRange(-0.45f, 0.45f);
			for (int attempt = 0; attempt < 5; attempt++)
			{
				if (attempt > 0) yaw = rng.RandfRange(-1.65f, 1.65f);
				Vector3 direction = incoming.Rotated(Vector3.Up, yaw);
				float length = Math.Max(6, rng.RandfRange(_settings.MinEdgeLength, _settings.MaxEdgeLength));
				float grade = Math.Min(0.09f, _settings.MaxGrade);
				Vector3 end = origin + direction * length
					+ Vector3.Up * (length * rng.RandfRange(-grade, grade * 0.4f));
				end.Y = Mathf.Clamp(end.Y, _levelY - _band, _levelY + _band);
				var path = WindingPath(origin, end, rng);
				if (!ClearsDescents(path) || !Underground(path) || _edges.Exists(edge => edge[^1].DistanceSquaredTo(end) < 64)) continue;
				_edges.Add(path);
				if (depth == _settings.BranchDepth || rng.Randf() > 0.25f)
					GrowGraph(end, direction, depth - 1, rng);
				break;
			}
		}
	}

	private bool Underground(Vector3[] path, float[] widths = null)
	{
		for (int i = 1; i < path.Length; i++)
		{
			float scale = widths == null ? 1 : Math.Max(1, Math.Max(widths[i - 1], widths[i]));
			var pad = new Vector3(scale, 1, scale) * TunnelRadius;
			if (!HasCover(path[i - 1].Min(path[i]) - pad, path[i - 1].Max(path[i]) + pad)) return false;
		}
		return true;
	}

	private Vector3[] WindingPath(Vector3 start, Vector3 end, RandomNumberGenerator rng)
	{
		float length = start.DistanceTo(end);
		var side = (end - start).Cross(Vector3.Up).Normalized();
		int count = Math.Max(10, Mathf.CeilToInt(length / 1.25f));
		float phase = rng.RandfRange(0, Mathf.Tau);
		float frequency = rng.RandfRange(0.85f, 1.45f) * Mathf.Tau;
		float amplitude = Math.Min(_settings.CurveAmount, length * 0.19f) * rng.RandfRange(0.6f, 1);
		// A half-wave leaves both junctions fixed. Limit its derivative by
		// the slope budget remaining after the linear change in elevation.
		float run = (end - start).Slide(Vector3.Up).Length();
		float budget = Math.Max(0, run * _settings.MaxGrade - Math.Abs(end.Y - start.Y));
		float rise = Math.Min(1.25f, budget / Mathf.Pi) * (phase < Mathf.Pi ? 1 : -1);
		var points = new Vector3[count + 1];
		points[0] = start;
		points[count] = end;
		for (int i = 1; i < count; i++)
		{
			float t = (float)i / count;
			float bend = amplitude * Mathf.Sin(Mathf.Pi * t) * Mathf.Sin(phase + frequency * t);
			points[i] = start.Lerp(end, t) + side * bend + Vector3.Up * (rise * Mathf.Sin(Mathf.Pi * t));
		}
		return points;
	}

	private void ConnectBranches(RandomNumberGenerator rng)
	{
		int count = _edges.Count;
		for (int i = _levelStart + 2; i < count; i++)
		{
			if (rng.Randf() >= _settings.LoopChance) continue;
			var a = _edges[i][^1];
			for (int j = _levelStart + 1; j < i; j++)
			{
				var b = _edges[j][^1];
				float span = (a - b).Slide(Vector3.Up).Length();
				if (_edges[i][0] == b || span < 12 || span > _settings.MaxEdgeLength * 1.3f ||
					Math.Abs(a.Y - b.Y) > span * _settings.MaxGrade) continue;
				var path = WindingPath(a, b, rng);
				if (!ClearsDescents(path) || !Underground(path)) continue;
				_edges.Add(path);
				break;
			}
		}
	}

	private static Vector3[] SampleCurve(Vector3 start, Vector3 control, Vector3 end, int count)
	{
		var points = new Vector3[count + 1];
		for (int i = 0; i <= count; i++)
		{
			float t = (float)i / count;
			points[i] = start * ((1 - t) * (1 - t)) + control * (2 * (1 - t) * t) + end * (t * t);
		}
		return points;
	}

	internal void ShowGraph(bool visible)
	{
		var existing = GetNodeOrNull<MeshInstance3D>("CaveGraphDebug");
		if (existing != null)
		{
			existing.Visible = visible;
			return;
		}
		if (!visible || _edges.Count == 0) return;
		var lines = new ImmediateMesh();
		var material = new StandardMaterial3D
		{
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
			AlbedoColor = Colors.Red,
			NoDepthTest = true
		};
		lines.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
		var marker = Vector3.Up * (_entranceY - GlobalPosition.Y);
		lines.SurfaceAddVertex(marker);
		lines.SurfaceAddVertex(marker + Vector3.Up * 30);
		foreach (Vector3[] path in _edges)
		{
			for (int i = 0; i < path.Length - 1; i++)
			{
				Vector3 a = path[i];
				Vector3 b = path[i + 1];
				// Линию над землёй не рисуем: она начинается прямо в дыре
				if (a.Y > _entranceY && b.Y > _entranceY) continue;
				if (a.Y > _entranceY) a = a.Lerp(b, (a.Y - _entranceY) / (a.Y - b.Y));

				lines.SurfaceAddVertex(a - GlobalPosition);
				lines.SurfaceAddVertex(b - GlobalPosition);
			}
		}
		lines.SurfaceEnd();
		AddChild(new MeshInstance3D { Name = "CaveGraphDebug", Mesh = lines,
			IgnoreOcclusionCulling = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
	}

	private void FindTerrain()
	{
		var found = GetTree().Root.FindChildren("*", "Terrain3D", true, false);
		if (found.Count == 0)
		{
			GD.PushWarning("CaveManager: Terrain3D не найден.");
			return;
		}

		_generator = found[0].GetParent();
		_terrainData = _generator.Call("data_at", GlobalPosition).AsGodotObject();
		_spacing = found[0].Get("vertex_spacing").AsSingle();
	}

	private Vector3 MapPoint(Vector3 world)
	{
		// The render window can shift between preparation and publishing.
		_terrainData = _generator.Call("data_at", world).AsGodotObject();
		return _generator.Call("data_point", world).AsVector3();
	}

	private Vector3 VertexPosition(Vector2I v) =>
		new(v.X * _spacing + 0.001f, 0, v.Y * _spacing + 0.001f);

	private bool _snapshotReady;

	private float VertexHeight(Vector2I v)
	{
		if (_heights.TryGetValue(v, out float cached)) return cached;
		if (_snapshotReady) throw new InvalidOperationException($"Missing cave height sample {v}");

		// Для дыры get_height возвращает NaN, поэтому временно закрываем её
		Vector3 pos = MapPoint(VertexPosition(v));
		bool hole = _terrainData.Call("get_control_hole", pos).AsBool();
		if (hole) _terrainData.Call("set_control_hole", pos, false);
		float height = _terrainData.Call("get_height", pos).AsSingle();
		if (hole) _terrainData.Call("set_control_hole", pos, true);

		if (float.IsNaN(height)) height = _entranceY;
		_heights[v] = height;
		return height;
	}

	// Не ниже любой из двух возможных триангуляций клетки, чтобы трава не
	// протыкала заплатку. На рёбрах клетки совпадает с террейном точно.
	private float SurfaceHeight(float x, float z)
	{
		if (_terrainData == null) return _entranceY;

		float gx = x / _spacing;
		float gz = z / _spacing;
		var cell = new Vector2I(Mathf.FloorToInt(gx), Mathf.FloorToInt(gz));
		float u = gx - cell.X;
		float v = gz - cell.Y;

		float h00 = VertexHeight(cell);
		float h10 = VertexHeight(cell + new Vector2I(1, 0));
		float h01 = VertexHeight(cell + new Vector2I(0, 1));
		float h11 = VertexHeight(cell + new Vector2I(1, 1));

		float bilinear = Mathf.Lerp(Mathf.Lerp(h00, h10, u), Mathf.Lerp(h01, h11, u), v);
		float diagonalA = u > v
			? h00 + (h10 - h00) * u + (h11 - h10) * v
			: h00 + (h11 - h01) * u + (h01 - h00) * v;
		float diagonalB = u + v < 1
			? h00 + (h10 - h00) * u + (h01 - h00) * v
			: h11 + (h01 - h11) * (1 - u) + (h10 - h11) * (1 - v);

		return Mathf.Max(bilinear, Mathf.Max(diagonalA, diagonalB));
	}

	// Расстояние до стенки входного туннеля: < 0 внутри
	private float EntranceDistance(Vector3 p) =>
		CaveSegment.DistanceToPath(p, _entranceSegments) - TunnelRadius;

	public bool IsBelowEntrance(Vector3 position)
	{
		if (_entranceSegments == null || _terrainData == null) return false;
		var cell = new Vector2I(Mathf.FloorToInt(position.X / _spacing), Mathf.FloorToInt(position.Z / _spacing));
		if (cell.X < _areaMin.X || cell.X > _areaMax.X || cell.Y < _areaMin.Y || cell.Y > _areaMax.Y ||
			position.Y >= SurfaceHeight(position.X, position.Z) - TunnelRadius) return false;

		return !ContainsTunnel(position);
	}

	public bool ContainsTunnel(Vector3 position)
	{
		foreach (var room in _rooms)
			if (RoomDistance(position, room) <= 0.5f) return true;
		// A deeper branch can pass directly under the entrance.
		float margin = TunnelRadius + TunnelCellSize;
		foreach (var segment in _segments)
			if (segment.DistanceSquared(position) <= margin * margin) return true;
		return false;
	}

	// Signed distance to a rounded box, with the floor level with the tunnel.
	private float RoomDistance(Vector3 p, Vector3 center)
	{
		const float radius = 1.2f;
		var q = (p - center).Abs() - _roomHalf + Vector3.One * radius;
		return q.Max(Vector3.Zero).Length() + Math.Min(0, Math.Max(q.X, Math.Max(q.Y, q.Z))) - radius;
	}

	private IEnumerable<bool> PrepareTerrainCut()
	{
		Vector3 min = _edges[0][0];
		Vector3 max = min;
		foreach (var segment in _entranceSegments)
		{
			Vector3 point = segment.End;
			min = new Vector3(Mathf.Min(min.X, point.X), 0, Mathf.Min(min.Z, point.Z));
			max = new Vector3(Mathf.Max(max.X, point.X), 0, Mathf.Max(max.Z, point.Z));
		}

		float margin = TunnelRadius + EntranceRoundness + 4.0f;
		_areaMin = new Vector2I(Mathf.FloorToInt((min.X - margin) / _spacing), Mathf.FloorToInt((min.Z - margin) / _spacing));
		_areaMax = new Vector2I(Mathf.CeilToInt((max.X + margin) / _spacing), Mathf.CeilToInt((max.Z + margin) / _spacing));
		_minGround = _entranceY;

		if (_terrainData == null) yield break;

		for (int x = _areaMin.X; x <= _areaMax.X; x++)
		for (int z = _areaMin.Y; z <= _areaMax.Y; z++)
		{
			if (z == _areaMin.Y) yield return true;
			var v = new Vector2I(x, z);
			float height = VertexHeight(v);
			Vector3 pos = MapPoint(VertexPosition(v));
			_minGround = Mathf.Min(_minGround, height);

			var ground = new Vector3(x * _spacing, height, z * _spacing);
			bool hole = _terrainData.Call("get_control_hole", pos).AsBool();

			// Вырезаем и полосу под скругление, а не только сам проём
			if (!hole && EntranceDistance(ground) < EntranceRoundness + 0.25f)
			{
				_cut.Add(VertexPosition(v));
				hole = true;
			}

			if (!hole) continue;
			// Terrain3D 1.1 LOD0 splits each quad from (0,0) to (1,1).
			// Only triangles incident to a hole vertex disappear.
			_patchCells[v] = Patch.Both;
			_patchCells[v - Vector2I.One] = Patch.Both;
			var xCell = v - Vector2I.Right;
			var zCell = v - Vector2I.Down;
			_patchCells[xCell] = _patchCells.GetValueOrDefault(xCell) | Patch.X;
			_patchCells[zCell] = _patchCells.GetValueOrDefault(zCell) | Patch.Z;
		}

	}

	private void BlendEntrance()
	{
		float radius = _settings.EntranceBlendRadius;
		int texture = _settings.EntranceTextureId;
		if (radius <= 0 || texture < 0) return;

		// Start at the actual vertices shared with the cave mesh, including
		// the diagonal edges of partially removed Terrain3D quads.
		var rim = new HashSet<Vector2I>();
		foreach (var (cell, patch) in _patchCells)
		{
			rim.Add(cell);
			rim.Add(cell + Vector2I.One);
			if ((patch & Patch.X) != 0) rim.Add(cell + Vector2I.Right);
			if ((patch & Patch.Z) != 0) rim.Add(cell + Vector2I.Down);
		}
		int reach = Mathf.CeilToInt(radius / _spacing);
		var distances = new Dictionary<Vector2I, int>();
		foreach (var vertex in rim)
		{
			var rimPoint = MapPoint(VertexPosition(vertex));
			if (_terrainData.Call("get_control_hole", rimPoint).AsBool()) continue;
			for (int z = -reach; z <= reach; z++)
			for (int x = -reach; x <= reach; x++)
			{
				int d = x * x + z * z;
				if (d * _spacing * _spacing >= radius * radius) continue;
				var sample = vertex + new Vector2I(x, z);
				if (d < distances.GetValueOrDefault(sample, int.MaxValue)) distances[sample] = d;
			}
		}
		foreach (var (sample, squared) in distances)
		{
			Vector3 pos = MapPoint(VertexPosition(sample));
			if (!_terrainData.Call("has_regionp", pos).AsBool() ||
				_terrainData.Call("get_control_hole", pos).AsBool()) continue;
			float weight = 1f - Mathf.SmoothStep(0, radius, Mathf.Sqrt(squared) * _spacing);
			// Only one overlay is available. Retain stronger biome transitions
			// at the outer edge, and always preserve the gameplay base ID.
			if (weight < _terrainData.Call("get_control_blend", pos).AsSingle()) continue;
			_terrainData.Call("set_control_overlay_id", pos, texture);
			_terrainData.Call("set_control_blend", pos, weight);
		}
	}

	private void UpdateTerrainCollision()
	{
		foreach (var world in _cut)
		{
			var pos = MapPoint(world);
			_terrainData.Call("set_control_hole", pos, true);
		}
		BlendEntrance();
		// 1 = TYPE_CONTROL
		_terrainData.Call("update_maps", 1);

		_generator.Call("rebuild_collision");
	}

	private void ComputeEntranceBox(Vector3 entrance)
	{
		float minX = entrance.X - 8.0f, maxX = entrance.X + 8.0f;
		float minZ = entrance.Z - 8.0f, maxZ = entrance.Z + 8.0f;
		float minY = _entranceY, maxY = _entranceY;

		if (_patchCells.Count > 0)
		{
			minX = minZ = float.MaxValue;
			maxX = maxZ = float.MinValue;
			foreach (Vector2I cell in _patchCells.Keys)
			{
				minX = Mathf.Min(minX, cell.X * _spacing);
				maxX = Mathf.Max(maxX, (cell.X + 1) * _spacing);
				minZ = Mathf.Min(minZ, cell.Y * _spacing);
				maxZ = Mathf.Max(maxZ, (cell.Y + 1) * _spacing);

				float height = VertexHeight(cell);
				minY = Mathf.Min(minY, height);
				maxY = Mathf.Max(maxY, height);
			}
		}

		float pad = TunnelCellSize * 2.0f;
		_boxMin = new Vector3I(
			Mathf.FloorToInt((minX - pad) / TunnelCellSize),
			Mathf.FloorToInt((minY - EntranceRoundness - 1.5f) / TunnelCellSize),
			Mathf.FloorToInt((minZ - pad) / TunnelCellSize));
		_boxMax = new Vector3I(
			Mathf.CeilToInt((maxX + pad) / TunnelCellSize),
			Mathf.CeilToInt((maxY + 1.0f) / TunnelCellSize),
			Mathf.CeilToInt((maxZ + pad) / TunnelCellSize));
	}

	private float CoarseValue(Vector3I key) =>
		_field.TryGetValue(key, out float value) ? value : TunnelCellSize * 2.0f;

	// Значение крупной сетки внутри куба, линейно по тем же тетраэдрам.
	// Благодаря этому мелкий и крупный меш сходятся на границе без щелей.
	private float InterpolateCoarse(Vector3I fine, int ratio)
	{
		var cube = new Vector3I(
			Mathf.FloorToInt((float)fine.X / ratio),
			Mathf.FloorToInt((float)fine.Y / ratio),
			Mathf.FloorToInt((float)fine.Z / ratio));
		Vector3 local = (Vector3)(fine - cube * ratio) / ratio;

		Span<(float Weight, Vector3I Step)> axes = stackalloc (float, Vector3I)[]
		{
			(local.X, new Vector3I(1, 0, 0)),
			(local.Y, new Vector3I(0, 1, 0)),
			(local.Z, new Vector3I(0, 0, 1))
		};
		axes.Sort(static (a, b) => b.Weight.CompareTo(a.Weight));

		Vector3I corner = cube;
		float result = CoarseValue(corner) * (1.0f - axes[0].Weight);
		for (int i = 0; i < 3; i++)
		{
			corner += axes[i].Step;
			float next = i < 2 ? axes[i + 1].Weight : 0.0f;
			result += CoarseValue(corner) * (axes[i].Weight - next);
		}
		return result;
	}

	private CaveSegment[] GetEntranceSegments()
	{
		// Только отрезки туннелей, которые достают до зоны входа
		Vector3 pad = Vector3.One * (TunnelRadius * 2 + EntranceRoundness + 1.0f);
		Vector3 boxStart = (Vector3)_boxMin * TunnelCellSize;
		var zone = new Aabb(boxStart - pad, (Vector3)(_boxMax - _boxMin) * TunnelCellSize + pad * 2.0f);
		var segments = new List<CaveSegment>();
		foreach (var segment in _segments)
		{
			var bounds = new Aabb(segment.Start, Vector3.Zero).Expand(segment.End).Grow(0.01f);
			if (zone.Intersects(bounds)) segments.Add(segment);
		}

		return segments.ToArray();
	}

	private float[,,] SampleEntranceField(Vector3I origin, Vector3I size, float cell, int ratio, CaveSegment[] segments)
	{
		// All height samples come from the frozen entrance snapshot.
		var heights = new float[size.X + 1, size.Z + 1];
		for (int x = 1; x < size.X; x++)
		for (int z = 1; z < size.Z; z++)
			heights[x, z] = SurfaceHeight((origin.X + x) * cell, (origin.Z + z) * cell);

		float radius = TunnelRadius, k = EntranceRoundness;
		var field = new float[size.X + 1, size.Y + 1, size.Z + 1];
		// Each slice writes disjoint cells. InterpolateCoarse only reads the completed coarse grid.
		void SampleSlice(int x)
		{
			for (int y = 0; y <= size.Y; y++)
			for (int z = 0; z <= size.Z; z++)
			{
				Vector3I index = origin + new Vector3I(x, y, z);
				float d;
				if (x == 0 || y == 0 || z == 0 || x == size.X || y == size.Y || z == size.Z)
				{
					d = InterpolateCoarse(index, ratio);
				}
				else
				{
					Vector3 p = (Vector3)index * cell;
					float tunnel = Mathf.Min(10f, CaveSegment.DistanceToPath(p, segments) - radius);

					float air = heights[x, z] - p.Y;
					float blend = Mathf.Max(k - Mathf.Abs(tunnel - air), 0.0f) / k;
					d = Mathf.Min(tunnel, air) - blend * blend * k * 0.25f;
				}
				if (Mathf.Abs(d) < 0.00001f) d = 0.00001f;
				field[x, y, z] = d;
			}
		}
		if (ratio == 1)
			for (int x = 0; x <= size.X; x++) SampleSlice(x);
		else
			Parallel.For(0, size.X + 1, new ParallelOptions
				{ MaxDegreeOfParallelism = 2, CancellationToken = _cancel.Token }, SampleSlice);
		return field;
	}

	// Мелкие воксели у входа: туннель плавно объединён с воздухом над землёй
	private void BuildEntranceMesh(List<Vector3> triangles, float targetCell, CaveSegment[] segments)
	{
		int ratio = Math.Max(1, Mathf.RoundToInt(TunnelCellSize / targetCell));
		float cell = TunnelCellSize / ratio;
		Vector3I origin = _boxMin * ratio;
		Vector3I size = (_boxMax - _boxMin) * ratio;
		var field = SampleEntranceField(origin, size, cell, ratio, segments);

		var points = new Vector3I[8];
		var values = new float[8];
		var inside = new List<int>(4);
		var outside = new List<int>(4);

		for (int x = 0; x < size.X; x++)
		for (int y = 0; y < size.Y; y++)
		for (int z = 0; z < size.Z; z++)
		{
			if (z == 0) _cancel.Token.ThrowIfCancellationRequested();
			int negative = 0;
			for (int corner = 0; corner < 8; corner++)
			{
				Vector3I offset = CornerOffset(corner);
				points[corner] = origin + new Vector3I(x, y, z) + offset;
				values[corner] = field[x + offset.X, y + offset.Y, z + offset.Z];
				if (values[corner] < 0) negative++;
			}
			if (negative == 0 || negative == 8) continue;

			foreach (int[] tet in Tetrahedra)
				Polygonize(triangles, tet, points, values, inside, outside, cell, true);
		}
	}

	// Поле расстояний: < 0 внутри туннеля, > 0 в породе.
	// Минимум по всем отрезкам объединяет туннели в одну полость.
	private void BuildField()
	{
		foreach (var room in _rooms)
		{
			var extent = _roomHalf + Vector3.One * (TunnelCellSize * 2);
			var lo = (Vector3I)((room - extent) / TunnelCellSize).Floor();
			var hi = (Vector3I)((room + extent) / TunnelCellSize).Ceil();
			for (int x = lo.X; x <= hi.X; x++)
			for (int y = lo.Y; y <= hi.Y; y++)
			for (int z = lo.Z; z <= hi.Z; z++)
			{
				var key = new Vector3I(x, y, z);
				float d = RoomDistance((Vector3)key * TunnelCellSize, room);
				if (Math.Abs(d) < 0.0001f) d = 0.0001f;
				if (!_field.TryGetValue(key, out float old) || d < old) _field[key] = d;
			}
		}
		foreach (var segment in _segments)
		{
			_cancel.Token.ThrowIfCancellationRequested();
			float scale = segment.MaxScale;
			var pad = new Vector3(scale, 1, scale) * TunnelRadius + Vector3.One * (2 * TunnelCellSize);
			Vector3 min = (segment.Start.Min(segment.End) - pad) / TunnelCellSize;
			Vector3 max = (segment.Start.Max(segment.End) + pad) / TunnelCellSize;

			for (int x = Mathf.FloorToInt(min.X); x <= Mathf.CeilToInt(max.X); x++)
			for (int y = Mathf.FloorToInt(min.Y); y <= Mathf.CeilToInt(max.Y); y++)
			for (int z = Mathf.FloorToInt(min.Z); z <= Mathf.CeilToInt(max.Z); z++)
			{
				var key = new Vector3I(x, y, z);
				Vector3 p = new Vector3(x, y, z) * TunnelCellSize;
				float d = MathF.Sqrt(segment.DistanceSquared(p)) - TunnelRadius;
				if (Mathf.Abs(d) < 0.0001f) d = 0.0001f;
				if (!_field.TryGetValue(key, out float old) || d < old)
					_field[key] = d;
			}
		}
	}

	private Queue<Chunk> BuildCaveMesh()
	{
		BuildField();

		// Только кубы, у которых хотя бы один угол внутри пещеры
		var cubes = new HashSet<Vector3I>();
		foreach (var pair in _field)
		{
			if (pair.Value >= 0) continue;
			for (int corner = 0; corner < 8; corner++)
				cubes.Add(pair.Key - CornerOffset(corner));
		}

		var tunnel = new List<Vector3>();

		var points = new Vector3I[8];
		var values = new float[8];
		var inside = new List<int>(4);
		var outside = new List<int>(4);

		foreach (Vector3I cube in cubes)
		{
			_cancel.Token.ThrowIfCancellationRequested();
			// Эти кубы строит мелкая сетка входа
			if (cube.X >= _boxMin.X && cube.X < _boxMax.X
				&& cube.Y >= _boxMin.Y && cube.Y < _boxMax.Y
				&& cube.Z >= _boxMin.Z && cube.Z < _boxMax.Z) continue;

			for (int corner = 0; corner < 8; corner++)
			{
				points[corner] = cube + CornerOffset(corner);
				values[corner] = CoarseValue(points[corner]);
			}

			foreach (int[] tet in Tetrahedra)
				Polygonize(tunnel, tet, points, values, inside, outside, TunnelCellSize, false);
		}

		BuildEntranceMesh(tunnel, EntranceCellSize, GetEntranceSegments());
		// Jolt needs full coverage at hole vertices; only rendering clips the outer rim.
		var chunks = BuildChunks(tunnel);
		PlanHarvest(chunks);
		_rimCollision.Clear();
		_rimVisual.Clear();

		_field.Clear();
		_field.TrimExcess();
		return chunks;
	}

	private sealed class Chunk
	{
		public Vector3I Key;
		public int Part;
		public Aabb Bounds;
		public readonly List<Vector3> Visual = new();
		public List<Vector3> Physics = new();
		public Vector3[] Vertices, Normals;
		public Color[] Weights;
		public Vector2[] Weights45, Weights67;
		public int[] Indices;

		public void Index(Dictionary<Vector3, Vector3> normals)
		{
			if (Physics.Count > 0)
			{
				Bounds = new Aabb(Physics[0], Vector3.Zero);
				foreach (var vertex in Physics) Bounds = Bounds.Expand(vertex);
			}
			var ids = new Dictionary<Vector3, int>();
			Indices = new int[Visual.Count];
			for (int i = 0; i < Visual.Count; i++)
			{
				var vertex = Visual[i];
				if (!ids.TryGetValue(vertex, out int index)) ids[vertex] = index = ids.Count;
				Indices[i] = index;
			}
			Vertices = new Vector3[ids.Count];
			Normals = new Vector3[ids.Count];
			foreach (var (vertex, index) in ids)
			{
				Vertices[index] = vertex;
				Normals[index] = normals[vertex].Normalized();
			}
			Visual.Clear();
			Visual.TrimExcess();
		}
	}

	private Queue<Chunk> BuildChunks(List<Vector3> tunnel)
	{
		var chunks = new Dictionary<Vector3I, Chunk>();
		var result = new Queue<Chunk>();
		var normals = new Dictionary<Vector3, Vector3>();
		int size = _chunkSize;
		// Assign whole triangles once. Accumulate normals across the entire
		// cave before indexing each chunk to keep lighting continuous.
		void Split(List<Vector3> faces, bool visual, bool physics)
		{
			for (int i = 0; i < faces.Count; i += 3)
			{
				if (i % 3072 == 0) _cancel.Token.ThrowIfCancellationRequested();
				var a = faces[i];
				var b = faces[i + 1];
				var c = faces[i + 2];
				var key = (Vector3I)(((a + b + c) / (3 * size)).Round());
				// The fine entrance alone can contain 60k triangles. Bound
				// individual Jolt shape uploads even within one spatial tile.
				if (!chunks.TryGetValue(key, out var chunk) || chunk.Physics.Count >= 9000)
				{
					chunk = new Chunk { Key = key, Part = result.Count };
					chunks[key] = chunk;
					result.Enqueue(chunk);
				}
				var n = (c - a).Cross(b - a).Normalized();
				for (int j = i; j < i + 3; j++)
				{
					var v = faces[j];
					if (physics) chunk.Physics.Add(v);
					if (!visual) continue;
					chunk.Visual.Add(v);
					normals[v] = normals.GetValueOrDefault(v) + n;
				}
			}
		}
		Split(tunnel, true, true);
		Split(_rimCollision, false, true);
		Split(_rimVisual, true, false);
		// A tunnel grazing a tile corner can leave only sliver triangles.
		// Jolt welds those into an empty shape. Keep the faces with the
		// nearest substantial chunk instead of dropping part of the shell.
		int parts = result.Count;
		for (int i = 0; i < parts; i++)
		{
			var part = result.Dequeue();
			if (part.Physics.Count < 48)
			{
				Chunk nearest = null;
				float best = float.PositiveInfinity;
				foreach (var other in result)
				{
					if (other.Physics.Count < 48) continue;
					float distance = ((Vector3)(other.Key - part.Key)).LengthSquared();
					if (distance >= best) continue;
					nearest = other;
					best = distance;
				}
				if (nearest != null)
				{
					nearest.Physics.AddRange(part.Physics);
					nearest.Visual.AddRange(part.Visual);
					continue;
				}
			}
			result.Enqueue(part);
		}
		foreach (var chunk in result)
		{
			_cancel.Token.ThrowIfCancellationRequested();
			chunk.Index(normals);
			PaintBiomes(chunk);
		}
		return result;
	}

	internal void Publish(ulong deadline)
	{
		if (_preparation != null)
		{
			while (_preparation.MoveNext())
				if (Time.GetTicksUsec() >= deadline) return;
			_preparation.Dispose();
			_preparation = null;
			return;
		}
		if (_work != null)
		{
			if (!_work.IsCompleted) return;
			var result = _work;
			_work = null;
			_chunks = result.GetAwaiter().GetResult();
			_material = RockMaterial();
		}
		while (_chunks.TryDequeue(out var chunk))
		{
			var key = chunk.Key;
			var node = new MeshInstance3D
			{
				Name = $"Chunk_{key.X}_{key.Y}_{key.Z}_{chunk.Part}",
				// Tunnel ceilings are single surfaces with their normals facing inward.
				CastShadow = GeometryInstance3D.ShadowCastingSetting.DoubleSided
			};
			if (chunk.Vertices.Length > 0)
			{
				using var arrays = new Godot.Collections.Array();
				arrays.Resize((int)Mesh.ArrayType.Max);
				arrays[(int)Mesh.ArrayType.Vertex] = chunk.Vertices;
				arrays[(int)Mesh.ArrayType.Normal] = chunk.Normals;
				arrays[(int)Mesh.ArrayType.Color] = chunk.Weights;
				arrays[(int)Mesh.ArrayType.TexUV] = chunk.Weights45;
				arrays[(int)Mesh.ArrayType.TexUV2] = chunk.Weights67;
				arrays[(int)Mesh.ArrayType.Index] = chunk.Indices;
				var mesh = new ArrayMesh();
				mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
				mesh.SurfaceSetMaterial(0, _material);
				node.Mesh = mesh;
			}
			if (chunk.Physics.Count > 0)
			{
				KeepRoomFaces(chunk);
				var shape = new ConcavePolygonShape3D { BackfaceCollision = true, Data = chunk.Physics.ToArray() };
				var body = new StaticBody3D { Name = "CaveCollision" };
				body.AddToGroup("cave_chunks");
				body.SetMeta("bounds", chunk.Bounds);
				body.AddChild(new CollisionShape3D { Shape = shape });
				node.AddChild(body);
			}
			AddChild(node);
			if (Time.GetTicksUsec() >= deadline) return;
		}
		UpdateTerrainCollision();
		RegisterRooms();
		SpawnHarvest();
		_chunks = null;
	}

	private static Vector3I CornerOffset(int corner) =>
		new(corner & 1, (corner >> 1) & 1, (corner >> 2) & 1);

	private void Polygonize(List<Vector3> triangles, int[] tet, Vector3I[] points, float[] values,
		List<int> inside, List<int> outside, float cellSize, bool entrance)
	{
		inside.Clear();
		outside.Clear();
		foreach (int corner in tet)
			(values[corner] < 0 ? inside : outside).Add(corner);

		if (inside.Count == 0 || outside.Count == 0) return;

		// Направление из породы в полость - туда должны смотреть нормали
		Vector3 inward = Vector3.Zero;
		foreach (int i in inside) inward += (Vector3)points[i] / inside.Count;
		foreach (int o in outside) inward -= (Vector3)points[o] / outside.Count;

		Vector3 Cut(int i, int o)
		{
			Vector3I a = points[i], b = points[o];
			float va = values[i], vb = values[o];
			// Одинаковый порядок концов даёт идентичные вершины у соседей
			if (b < a)
			{
				(a, b) = (b, a);
				(va, vb) = (vb, va);
			}
			return ((Vector3)a).Lerp((Vector3)b, va / (va - vb)) * cellSize;
		}

		if (inside.Count == 1)
		{
			Output(triangles, entrance, inward,
				Cut(inside[0], outside[0]), Cut(inside[0], outside[1]), Cut(inside[0], outside[2]));
		}
		else if (inside.Count == 3)
		{
			Output(triangles, entrance, inward,
				Cut(inside[0], outside[0]), Cut(inside[1], outside[0]), Cut(inside[2], outside[0]));
		}
		else
		{
			Vector3 q0 = Cut(inside[0], outside[0]);
			Vector3 q1 = Cut(inside[0], outside[1]);
			Vector3 q2 = Cut(inside[1], outside[1]);
			Vector3 q3 = Cut(inside[1], outside[0]);
			Output(triangles, entrance, inward, q0, q1, q2);
			Output(triangles, entrance, inward, q0, q2, q3);
		}
	}

	private void Output(List<Vector3> triangles, bool entrance, Vector3 inward, Vector3 a, Vector3 b, Vector3 c)
	{
		if (entrance)
		{
			Emit(triangles, inward, a, b, c);
			return;
		}

		// Крупный меш не должен торчать над землёй у входа
		Vector3 center = (a + b + c) / 3.0f;
		float gx = center.X / _spacing;
		float gz = center.Z / _spacing;
		if (center.Y > _minGround - 1.0f
			&& gx >= _areaMin.X && gx <= _areaMax.X && gz >= _areaMin.Y && gz <= _areaMax.Y
			&& center.Y > SurfaceHeight(center.X, center.Z) + 0.15f) return;

		AddTriangle(triangles, inward, a, b, c);
	}

	// Треугольники у входа режутся по клеткам террейна: земля остаётся только
	// в вырезанных клетках, а стенки туннеля - везде
	private void Emit(List<Vector3> triangles, Vector3 inward, Vector3 a, Vector3 b, Vector3 c)
	{
		float minX = Mathf.Min(a.X, Mathf.Min(b.X, c.X)) / _spacing;
		float maxX = Mathf.Max(a.X, Mathf.Max(b.X, c.X)) / _spacing;
		float minZ = Mathf.Min(a.Z, Mathf.Min(b.Z, c.Z)) / _spacing;
		float maxZ = Mathf.Max(a.Z, Mathf.Max(b.Z, c.Z)) / _spacing;
		float maxY = Mathf.Max(a.Y, Mathf.Max(b.Y, c.Y));

		// Запас в два вокселя, чтобы отсечь и боковые грани самой зоны
		float pad = TunnelCellSize * 2.0f / _spacing;
		bool nearEntrance = maxX >= _areaMin.X - pad && minX <= _areaMax.X + pad
			&& maxZ >= _areaMin.Y - pad && minZ <= _areaMax.Y + pad
			&& maxY > _minGround - 1.0f;
		if (!nearEntrance)
		{
			AddTriangle(triangles, inward, a, b, c);
			return;
		}

		// Four cell edges and the optional terrain diagonal.
		Span<Vector3> polygon = stackalloc Vector3[8];
		Span<Vector3> scratch = stackalloc Vector3[8];
		for (int x = Mathf.FloorToInt(minX); x <= Mathf.FloorToInt(maxX); x++)
		for (int z = Mathf.FloorToInt(minZ); z <= Mathf.FloorToInt(maxZ); z++)
		{
			float left = x * _spacing, right = (x + 1) * _spacing;
			float near = z * _spacing, far = (z + 1) * _spacing;

			polygon[0] = a;
			polygon[1] = b;
			polygon[2] = c;
			int count = Clip(polygon[..3], scratch, 0, left, 1);
			count = Clip(scratch[..count], polygon, 0, right, -1);
			count = Clip(polygon[..count], scratch, 2, near, 1);
			count = Clip(scratch[..count], polygon, 2, far, -1);
			if (count < 3) continue;

			Vector3 center = Vector3.Zero;
			foreach (Vector3 point in polygon[..count]) center += point / count;
			float ground = SurfaceHeight(center.X, center.Z);

			if (center.Y > ground + 0.15f) continue;
			var cell = new Vector2I(x, z);
			Patch patch = _patchCells.GetValueOrDefault(cell);
			bool surface = center.Y > ground - 0.3f;
			if (surface && patch == Patch.None) continue;

			for (int i = 0; i < count; i++) polygon[i] = Snap(polygon[i]);
			if (surface && patch is Patch.X or Patch.Z)
			{
				for (int i = 1; i < count - 1; i++)
					AddTriangle(_rimCollision, inward, polygon[0], polygon[i], polygon[i + 1]);
				count = Clip(polygon[..count], scratch, -1, left - near, patch == Patch.X ? 1 : -1);
				for (int i = 0; i < count; i++)
				{
					if (Mathf.Abs((scratch[i].X - left) - (scratch[i].Z - near)) < 0.00001f)
						scratch[i].Y = Mathf.Lerp(VertexHeight(cell), VertexHeight(cell + Vector2I.One),
							(scratch[i].X - left) / _spacing);
				}
				for (int i = 1; i < count - 1; i++)
					AddTriangle(_rimVisual, inward, scratch[0], scratch[i], scratch[i + 1]);
				continue;
			}
			for (int i = 1; i < count - 1; i++)
				AddTriangle(triangles, inward, polygon[0], polygon[i], polygon[i + 1]);
		}
	}

	private static int Clip(ReadOnlySpan<Vector3> input, Span<Vector3> output, int axis, float plane, int sign)
	{
		int count = 0;
		for (int i = 0; i < input.Length; i++)
		{
			Vector3 current = input[i];
			Vector3 next = input[(i + 1) % input.Length];
			float vc = ((axis < 0 ? current.X - current.Z : current[axis]) - plane) * sign;
			float vn = ((axis < 0 ? next.X - next.Z : next[axis]) - plane) * sign;
			if (vc >= 0) output[count++] = current;
			if (vc * vn < 0) output[count++] = current.Lerp(next, vc / (vc - vn));
		}
		return count;
	}

	// Ровную землю вне скругления прижимаем точно к террейну, чтобы не было щелей
	private Vector3 Snap(Vector3 p)
	{
		float ground = SurfaceHeight(p.X, p.Z);
		if (Mathf.Abs(p.Y - ground) < 0.15f && EntranceDistance(p) > EntranceRoundness)
			p.Y = ground;
		return p;
	}

	private void AddTriangle(List<Vector3> triangles, Vector3 inward, Vector3 a, Vector3 b, Vector3 c)
	{
		// В Godot лицевая сторона обходится по часовой стрелке
		Vector3 normal = (c - a).Cross(b - a);
		if (normal.LengthSquared() < 1e-14f) return;
		if (normal.Dot(inward) < 0) (b, c) = (c, b);

		triangles.Add(a - _meshOrigin);
		triangles.Add(b - _meshOrigin);
		triangles.Add(c - _meshOrigin);
	}
}
