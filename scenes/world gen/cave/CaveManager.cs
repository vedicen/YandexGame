using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

public partial class CaveManager : Node3D
{
    [Export] public Texture2D CaveTexture { get; set; } = GD.Load<Texture2D>("res://textures/dirt.jpeg");
    [Export(PropertyHint.Range, "0.01,10,0.01")]
    public float TextureScale { get; set; } = 0.05f;
    [Export] public float TunnelRadius { get; set; } = 2.5f;
    // Глубина первого спуска по вертикали
    [Export] public float InitialDescentLength { get; set; } = 10.0f;
    // Уклон первого спуска от горизонтали (должен быть меньше FloorMaxAngle игрока)
    [Export(PropertyHint.Range, "10,42,1")] public float DescentAngle { get; set; } = 40.0f;
    // Радиус дыры в земле вокруг точки входа
    [Export] public float HoleRadius { get; set; } = 2.5f;
    // Куда ведёт вход (поворот вокруг Y), 0 = в сторону -Z
    [Export(PropertyHint.Range, "-180,180,1")] public float EntranceYaw { get; set; } = 0.0f;
    [Export] public int BranchDepth { get; set; } = 3;
    [Export] public int BranchesPerJunction { get; set; } = 2;
    [Export] public float MinEdgeLength { get; set; } = 16.0f;
    [Export] public float MaxEdgeLength { get; set; } = 30.0f;
    [Export] public int Seed { get; set; } = 0;
    [Export] public float CurveAmount { get; set; } = 5.0f;
    // Воксель туннеля: больше = меньше треугольников в коллизии
    [Export] public float TunnelCellSize { get; set; } = 1.5f;
    // Воксель входа: меньше = глаже стык с землёй
    [Export] public float EntranceCellSize { get; set; } = 0.2f;

    // Угол между ветками на первой развилке (радианы), дальше сужается
    [Export] public float BranchSpread { get; set; } = 1.6f;
    // Рисует осевые линии графа красным сквозь стены
    [Export] public bool DebugGraph { get; set; } = true;

    // Насколько широко скруглён край входа (метры)
    [Export(PropertyHint.Range, "0.2,2.5,0.1")] public float EntranceRoundness { get; set; } = 1.4f;

    private GodotObject _terrain;
    private GodotObject _terrainData;
    private float _spacing = 1.0f;
    private readonly Dictionary<Vector2I, float> _heights = new();
    private Vector2I _areaMin;
    private Vector2I _areaMax;
    [Flags]
    private enum Patch { None = 0, X = 1, Z = 2, Both = X | Z }
    private readonly Dictionary<Vector2I, Patch> _patchCells = new();
    private readonly List<Vector3> _holeVertices = new();
    private readonly List<Vector3> _rimCollision = new();
    private readonly List<Vector3> _rimVisual = new();
    private float _minGround;
    private Vector3 _meshOrigin;
    private CaveSegment[] _entranceSegments;
    // Зона мелких вокселей, в индексах крупных кубов [min, max)
    private Vector3I _boxMin;
    private Vector3I _boxMax;

    private readonly List<Vector3[]> _edges = new();
    private readonly Dictionary<Vector3I, float> _field = new();
    private bool _generated;
    private float _entranceY;

    // Разбиение куба на 6 тетраэдров вокруг диагонали 0-7.
    // Биты номера угла: 1 = X, 2 = Y, 4 = Z.
    private static readonly int[][] Tetrahedra =
    {
        new[] { 0, 1, 3, 7 }, new[] { 0, 3, 2, 7 }, new[] { 0, 2, 6, 7 },
        new[] { 0, 6, 4, 7 }, new[] { 0, 4, 5, 7 }, new[] { 0, 5, 1, 7 }
    };

    public void GenerateCave(Vector3 entrance)
    {
        if (_generated) return;
        // A null scene override becomes zero in C#. Never divide voxel bounds by zero.
        if (TunnelCellSize <= 0 || EntranceCellSize <= 0 ||
            TunnelRadius <= 0 || EntranceRoundness <= 0)
        {
            GD.PushError("Invalid cave dimensions. Reset CaveManager properties in base_scene.tscn.");
            return;
        }
        _generated = true;
        _entranceY = entrance.Y;

        FindTerrain();
        if (_terrainData != null)
        {
            float ground = SurfaceHeight(entrance.X, entrance.Z);
            entrance.Y = ground;
            _entranceY = ground;
        }

        var rng = new RandomNumberGenerator();
        rng.Seed = Seed == 0 ? (ulong)GD.Randi() : (ulong)Seed;

        float angle = Mathf.DegToRad(Mathf.Clamp(DescentAngle, 10.0f, 42.0f));
        Vector3 forward = Vector3.Forward.Rotated(Vector3.Up, Mathf.DegToRad(EntranceYaw));
        Vector3 side = forward.Cross(Vector3.Up);

        // Пол начинается на уровне земли у заднего края дыры.
        // mouth - точка оси над этим краем (ось всегда выше пола).
        Vector3 mouth = entrance - forward * HoleRadius + Vector3.Up * (TunnelRadius / Mathf.Cos(angle));
        Vector3 slope = forward * Mathf.Cos(angle) + Vector3.Down * Mathf.Sin(angle);
        // Торец уведён над землю и срезается
        Vector3 top = mouth - slope * TunnelRadius;
        // Прямой участок через дыру, изгиб начинается уже под землёй
        Vector3 knee = mouth + slope * (TunnelRadius * 4.0f);

        float drop = Mathf.Max(1.0f, knee.Y - (entrance.Y - InitialDescentLength));
        Vector3 first = knee + forward * (drop / Mathf.Tan(angle)) + Vector3.Down * drop;
        // Изгиб только вбок, поэтому уклон нигде не превышает DescentAngle
        Vector3 control = knee.Lerp(first, 0.5f) + side * rng.RandfRange(-CurveAmount, CurveAmount);

        var descent = new List<Vector3> { top, mouth };
        int samples = Math.Max(18, Mathf.CeilToInt(knee.DistanceTo(first) / 2.0f));
        descent.AddRange(SampleCurve(knee, control, first, samples));
        _edges.Add(descent.ToArray());
        _entranceSegments = new CaveSegment[descent.Count - 1];
        for (int i = 0; i < _entranceSegments.Length; i++)
            _entranceSegments[i] = new CaveSegment(descent[i], descent[i + 1]);

        GrowGraph(first, forward, BranchDepth, rng);
        CutTerrain();
        BuildCaveMesh();
        if (DebugGraph) DrawGraph();
        GD.Print($"CaveManager {GetPath()}: generated {_edges.Count} cave graph edges at {entrance}.");
    }

    private void GrowGraph(Vector3 origin, Vector3 incoming, int depth, RandomNumberGenerator rng)
    {
        if (depth <= 0) return;
        int branches = Math.Max(1, BranchesPerJunction);
        float baseYaw = Mathf.Atan2(incoming.X, incoming.Z);
        float spread = BranchSpread * Mathf.Pow(0.7f, BranchDepth - depth);
        for (int i = 0; i < branches; i++)
        {
            float yaw = baseYaw + (i - (branches - 1) * 0.5f) * spread + rng.RandfRange(-0.1f, 0.1f);
            Vector3 direction = new Vector3(Mathf.Sin(yaw), 0, Mathf.Cos(yaw));
            float length = rng.RandfRange(MinEdgeLength, MaxEdgeLength);
            Vector3 end = origin + direction * length;
            // Пологий спуск, чтобы по ветке можно было ходить в обе стороны
            end.Y -= length * rng.RandfRange(0.1f, 0.3f);
            Vector3 bend = origin.Lerp(end, 0.5f)
                + new Vector3(rng.RandfRange(-CurveAmount, CurveAmount), 0, rng.RandfRange(-CurveAmount, CurveAmount));
            _edges.Add(SampleCurve(origin, bend, end, Mathf.Max(8, Mathf.CeilToInt(length / 2.0f))));
            GrowGraph(end, direction, depth - 1, rng);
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

    private void DrawGraph()
    {
        var lines = new ImmediateMesh();
        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = Colors.Red,
            NoDepthTest = true
        };
        lines.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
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
        AddChild(new MeshInstance3D { Name = "CaveGraphDebug", Mesh = lines });
    }

    private void FindTerrain()
    {
        var found = GetTree().Root.FindChildren("*", "Terrain3D", true, false);
        if (found.Count == 0)
        {
            GD.PushWarning("CaveManager: Terrain3D не найден.");
            return;
        }

        _terrain = found[0];
        _terrainData = _terrain.Get("data").AsGodotObject();
        _spacing = _terrain.Get("vertex_spacing").AsSingle();
    }

    private Vector3 VertexPosition(Vector2I v) =>
        new(v.X * _spacing + 0.001f, 0, v.Y * _spacing + 0.001f);

    private float VertexHeight(Vector2I v)
    {
        if (_heights.TryGetValue(v, out float cached)) return cached;

        // Для дыры get_height возвращает NaN, поэтому временно закрываем её
        Vector3 pos = VertexPosition(v);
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
        // A deeper branch can pass directly under the entrance.
        float margin = TunnelRadius + TunnelCellSize;
        foreach (var path in _edges)
            for (int i = 1; i < path.Length; i++)
                if (new CaveSegment(path[i - 1], path[i]).DistanceSquared(position) <= margin * margin)
                    return true;
        return false;
    }

    public void RestoreTerrainCut(Vector2I region)
    {
        if (_terrainData == null) return;
        foreach (var vertex in _holeVertices)
            if (_terrainData.Call("get_region_location", vertex).AsVector2I() == region)
                _terrainData.Call("set_control_hole", vertex, true);
        UpdateTerrainCollision();
    }

    private void CutTerrain()
    {
        Vector3 min = _edges[0][0];
        Vector3 max = min;
        foreach (Vector3 point in _edges[0])
        {
            min = new Vector3(Mathf.Min(min.X, point.X), 0, Mathf.Min(min.Z, point.Z));
            max = new Vector3(Mathf.Max(max.X, point.X), 0, Mathf.Max(max.Z, point.Z));
        }

        float margin = TunnelRadius + EntranceRoundness + 4.0f;
        _areaMin = new Vector2I(Mathf.FloorToInt((min.X - margin) / _spacing), Mathf.FloorToInt((min.Z - margin) / _spacing));
        _areaMax = new Vector2I(Mathf.CeilToInt((max.X + margin) / _spacing), Mathf.CeilToInt((max.Z + margin) / _spacing));
        _minGround = _entranceY;

        if (_terrainData == null) return;

        for (int x = _areaMin.X; x <= _areaMax.X; x++)
        for (int z = _areaMin.Y; z <= _areaMax.Y; z++)
        {
            var v = new Vector2I(x, z);
            Vector3 pos = VertexPosition(v);
            float height = VertexHeight(v);
            _minGround = Mathf.Min(_minGround, height);

            var ground = new Vector3(x * _spacing, height, z * _spacing);
            bool hole = _terrainData.Call("get_control_hole", pos).AsBool();

            // Вырезаем и полосу под скругление, а не только сам проём
            if (!hole && EntranceDistance(ground) < EntranceRoundness + 0.25f)
            {
                _terrainData.Call("set_control_hole", pos, true);
                hole = true;
            }

            if (!hole) continue;
            _holeVertices.Add(pos);
            // Terrain3D 1.1 LOD0 splits each quad from (0,0) to (1,1).
            // Only triangles incident to a hole vertex disappear.
            _patchCells[v] = Patch.Both;
            _patchCells[v - Vector2I.One] = Patch.Both;
            var xCell = v - Vector2I.Right;
            var zCell = v - Vector2I.Down;
            _patchCells[xCell] = _patchCells.GetValueOrDefault(xCell) | Patch.X;
            _patchCells[zCell] = _patchCells.GetValueOrDefault(zCell) | Patch.Z;
        }

        UpdateTerrainCollision();
    }

    private void UpdateTerrainCollision()
    {
        // 1 = TYPE_CONTROL
        _terrainData.Call("update_maps", 1);

        GodotObject collision = _terrain.Get("collision").AsGodotObject();
        if (collision != null && collision.HasMethod("build"))
            collision.Call("build");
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
        Vector3 pad = Vector3.One * (TunnelRadius + EntranceRoundness + 1.0f);
        Vector3 boxStart = (Vector3)_boxMin * TunnelCellSize;
        var zone = new Aabb(boxStart - pad, (Vector3)(_boxMax - _boxMin) * TunnelCellSize + pad * 2.0f);
        var segments = new List<CaveSegment>();
        foreach (Vector3[] path in _edges)
        {
            for (int i = 0; i < path.Length - 1; i++)
            {
                var bounds = new Aabb(path[i], Vector3.Zero).Expand(path[i + 1]).Grow(0.01f);
                if (zone.Intersects(bounds)) segments.Add(new CaveSegment(path[i], path[i + 1]));
            }
        }

        return segments.ToArray();
    }

    private float[,,] SampleEntranceField(Vector3I origin, Vector3I size, float cell, int ratio, CaveSegment[] segments)
    {
        // SurfaceHeight reads Terrain3D and populates a cache on the main thread.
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
            Parallel.For(0, size.X + 1, SampleSlice);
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

    private StandardMaterial3D RockMaterial(Texture2D texture) => new()
    {
        AlbedoTexture = texture,
        // Трипланар: UV не нужны, швов на стыках нет
        Uv1Triplanar = true,
        Uv1WorldTriplanar = true,
        Uv1Scale = Vector3.One * TextureScale,
        TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled
    };

    // Поле расстояний: < 0 внутри туннеля, > 0 в породе.
    // Минимум по всем отрезкам объединяет туннели в одну полость.
    private void BuildField()
    {
        float margin = TunnelRadius + TunnelCellSize * 2.0f;
        Vector3 pad = Vector3.One * margin;

        foreach (Vector3[] path in _edges)
        {
            for (int s = 0; s < path.Length - 1; s++)
            {
                Vector3 a = path[s];
                Vector3 b = path[s + 1];
                var segment = new CaveSegment(a, b);
                Vector3 min = (new Vector3(Mathf.Min(a.X, b.X), Mathf.Min(a.Y, b.Y), Mathf.Min(a.Z, b.Z)) - pad) / TunnelCellSize;
                Vector3 max = (new Vector3(Mathf.Max(a.X, b.X), Mathf.Max(a.Y, b.Y), Mathf.Max(a.Z, b.Z)) + pad) / TunnelCellSize;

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
    }

    private void BuildCaveMesh()
    {
        _meshOrigin = GlobalPosition;
        BuildField();
        ComputeEntranceBox(_edges[0][1]);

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
        int sharedCount = tunnel.Count;
        tunnel.AddRange(_rimCollision);
        var shape = new ConcavePolygonShape3D { BackfaceCollision = true, Data = tunnel.ToArray() };
        tunnel.RemoveRange(sharedCount, _rimCollision.Count);
        tunnel.AddRange(_rimVisual);
        _rimCollision.Clear();
        _rimVisual.Clear();

        var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        surface.SetSmoothGroup(0);
        foreach (Vector3 vertex in tunnel)
            surface.AddVertex(vertex);
        surface.Index();
        surface.GenerateNormals();
        surface.SetMaterial(RockMaterial(CaveTexture));
        AddChild(new MeshInstance3D { Name = "Cave", Mesh = surface.Commit() });

        var body = new StaticBody3D { Name = "CaveCollision", CollisionLayer = 1, CollisionMask = 1 };
        body.AddChild(new CollisionShape3D { Shape = shape });
        AddChild(body);

        _field.Clear();
        _field.TrimExcess();
        GD.Print($"CaveManager: visual triangles={tunnel.Count / 3}, shared triangles={sharedCount / 3}.");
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
