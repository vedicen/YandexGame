using Godot;
using System;
using System.Collections.Generic;

public partial class CaveManager : Node3D
{
    private const string CaveEntranceScenePath = "res://models/enviroment/caves/enters/CaveEnterance.tscn";

    [Export] public Texture2D CaveTexture { get; set; } = GD.Load<Texture2D>("res://textures/dirt.jpeg");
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
    // Размер вокселя: меньше = глаже, но дольше генерация
    [Export] public float CellSize { get; set; } = 0.6f;

    // Угол между ветками на первой развилке (радианы), дальше сужается
    [Export] public float BranchSpread { get; set; } = 1.6f;
    // Рисует осевые линии графа красным сквозь стены
    [Export] public bool DebugGraph { get; set; } = true;

    private readonly List<Vector3[]> _edges = new();
    private readonly Dictionary<Vector3I, float> _field = new();
    private readonly List<Vector3> _terrainHoleBoundary = new();
    private bool _generated;
    private float _entranceY;

    public void SetTerrainHoleBoundary(Godot.Collections.Array<Vector3> boundary)
    {
        _terrainHoleBoundary.Clear();
        foreach (Vector3 point in boundary)
            _terrainHoleBoundary.Add(point);
    }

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
        _generated = true;
        _entranceY = entrance.Y;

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

        GrowGraph(first, forward, BranchDepth, rng);
        SpawnCaveEntrance(entrance);
        BuildCaveMesh();
        if (DebugGraph) DrawGraph();
        GD.Print($"CaveManager {GetPath()}: generated {_edges.Count} cave graph edges at {entrance}.");
    }

    private void SpawnCaveEntrance(Vector3 entrance)
    {
        PackedScene entranceScene = GD.Load<PackedScene>(CaveEntranceScenePath);
        if (entranceScene != null)
        {
            Node3D entranceNode = entranceScene.Instantiate<Node3D>();
            if (entranceNode != null)
            {
                entranceNode.Name = "CaveEntrance";
                AddChild(entranceNode);
                entranceNode.GlobalPosition = entrance;
                entranceNode.GlobalRotation = new Vector3(0, Mathf.DegToRad(EntranceYaw), 0);
            }
            else
            {
                GD.PushWarning($"Cave entrance scene '{CaveEntranceScenePath}' must have a Node3D root.");
            }
        }
        else
        {
            GD.PushWarning($"Cave entrance scene '{CaveEntranceScenePath}' could not be loaded.");
        }

        // Terrain3D cuts holes on a 1 m grid, leaving a square edge. This
        // annular transition bridges it to the round tunnel and includes
        // physical surfaces for both the rim and the cut wall.
        AddTerrainHoleTransition(entrance);
    }

    private void AddTerrainHoleTransition(Vector3 center)
    {
        if (_terrainHoleBoundary.Count < 3)
        {
            GD.PushWarning("Terrain hole boundary was not supplied; transition mesh skipped.");
            return;
        }

        // The input follows the hole boundary and includes an outer overlap
        // sampled on Terrain3D to hide clipmap triangles dropped around holes.
        var outer = new List<Vector3>(_terrainHoleBoundary);
        outer.Sort((a, b) => Mathf.Atan2(a.Z - center.Z, a.X - center.X)
            .CompareTo(Mathf.Atan2(b.Z - center.Z, b.X - center.X)));

        // Match a circular ring to the rectangular/lattice contour by angular
        // correspondence; inner vertices use the real tunnel mouth cross-section.
        Vector3 forward = Vector3.Forward.Rotated(Vector3.Up, Mathf.DegToRad(EntranceYaw));
        Vector3 side = forward.Cross(Vector3.Up).Normalized();
        float angle = Mathf.DegToRad(Mathf.Clamp(DescentAngle, 10.0f, 42.0f));
        float sinAngle = Mathf.Sin(angle);
        float cosAngle = Mathf.Cos(angle);
        Vector3 slope = forward * cosAngle + Vector3.Down * sinAngle;
        Vector3 mouth = center - forward * HoleRadius + Vector3.Up * (TunnelRadius / cosAngle);
        // Intersect the actual sloped tunnel cylinder with the Terrain3D
        // surface. A horizontal cut through a sloped cylinder is an ellipse.
        Vector3 openingCenter = mouth + slope * ((mouth.Y - center.Y) / sinAngle);
        float openingForwardRadius = TunnelRadius / sinAngle;

        int count = outer.Count;

        var visual = new SurfaceTool();
        var physical = new SurfaceTool();
        visual.Begin(Mesh.PrimitiveType.Triangles);
        physical.Begin(Mesh.PrimitiveType.Triangles);

        for (int i = 0; i < count; i++)
        {
            int next = (i + 1) % count;
            Vector3 a = outer[i] + Vector3.Up * 0.005f;
            Vector3 b = outer[next] + Vector3.Up * 0.005f;
            Vector3 fromCenterA = a - center;
            Vector3 fromCenterB = b - center;
            float thetaA = Mathf.Atan2(fromCenterA.Dot(side), fromCenterA.Dot(forward));
            float thetaB = Mathf.Atan2(fromCenterB.Dot(side), fromCenterB.Dot(forward));
            Vector3 ringA = openingCenter
                + forward * (Mathf.Cos(thetaA) * openingForwardRadius)
                + side * (Mathf.Sin(thetaA) * TunnelRadius);
            Vector3 ringB = openingCenter
                + forward * (Mathf.Cos(thetaB) * openingForwardRadius)
                + side * (Mathf.Sin(thetaB) * TunnelRadius);

            // Sloped triangulated roof/floor apron connecting terrain samples
            // to the tunnel's circular cross section.
            AddSurfaceTriangle(visual, physical, a, b, ringB);
            AddSurfaceTriangle(visual, physical, a, ringB, ringA);

        }

        var rockMaterial = new StandardMaterial3D
        {
            AlbedoTexture = CaveTexture,
            Uv1Triplanar = true,
            Uv1WorldTriplanar = true,
            Uv1Scale = new Vector3(0.25f, 0.25f, 0.25f),
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled
        };
        visual.GenerateNormals();
        visual.SetMaterial(rockMaterial);
        var transition = new MeshInstance3D { Name = "TerrainHoleTransition", Mesh = visual.Commit() };
        AddChild(transition);

        var collisionMesh = physical.Commit();
        var collisionShape = (ConcavePolygonShape3D)collisionMesh.CreateTrimeshShape();
        collisionShape.BackfaceCollision = true;
        var body = new StaticBody3D
        {
            Name = "TerrainHoleTransitionCollision",
            CollisionLayer = 1,
            CollisionMask = 1,
        };
        body.AddChild(new CollisionShape3D { Shape = collisionShape });
        AddChild(body);
    }

    private void AddSurfaceTriangle(SurfaceTool visual, SurfaceTool physical,
        Vector3 a, Vector3 b, Vector3 c)
    {
        a -= GlobalPosition;
        b -= GlobalPosition;
        c -= GlobalPosition;
        visual.AddVertex(a);
        visual.AddVertex(b);
        visual.AddVertex(c);
        physical.AddVertex(a);
        physical.AddVertex(b);
        physical.AddVertex(c);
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

    // Поле расстояний: < 0 внутри туннеля, > 0 в породе.
    // Минимум по всем отрезкам объединяет туннели в одну полость.
    private void BuildField()
    {
        float margin = TunnelRadius + CellSize * 2.0f;
        Vector3 pad = Vector3.One * margin;

        foreach (Vector3[] path in _edges)
        {
            for (int s = 0; s < path.Length - 1; s++)
            {
                Vector3 a = path[s];
                Vector3 b = path[s + 1];
                Vector3 min = (new Vector3(Mathf.Min(a.X, b.X), Mathf.Min(a.Y, b.Y), Mathf.Min(a.Z, b.Z)) - pad) / CellSize;
                Vector3 max = (new Vector3(Mathf.Max(a.X, b.X), Mathf.Max(a.Y, b.Y), Mathf.Max(a.Z, b.Z)) + pad) / CellSize;

                for (int x = Mathf.FloorToInt(min.X); x <= Mathf.CeilToInt(max.X); x++)
                for (int y = Mathf.FloorToInt(min.Y); y <= Mathf.CeilToInt(max.Y); y++)
                for (int z = Mathf.FloorToInt(min.Z); z <= Mathf.CeilToInt(max.Z); z++)
                {
                    var key = new Vector3I(x, y, z);
                    Vector3 p = new Vector3(x, y, z) * CellSize;
                    float d = p.DistanceTo(Geometry3D.GetClosestPointToSegment(p, a, b)) - TunnelRadius;
                    if (Mathf.Abs(d) < 0.0001f) d = 0.0001f;
                    if (!_field.TryGetValue(key, out float old) || d < old)
                        _field[key] = d;
                }
            }
        }
    }

    private void BuildCaveMesh()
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

        var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        surface.SetSmoothGroup(0);

        var points = new Vector3I[8];
        var values = new float[8];
        var inside = new List<int>(4);
        var outside = new List<int>(4);

        foreach (Vector3I cube in cubes)
        {
            for (int corner = 0; corner < 8; corner++)
            {
                points[corner] = cube + CornerOffset(corner);
                values[corner] = _field.TryGetValue(points[corner], out float v) ? v : CellSize * 2.0f;
            }

            foreach (int[] tet in Tetrahedra)
                Polygonize(surface, tet, points, values, inside, outside);
        }

        surface.Index();
        surface.GenerateNormals();
        surface.SetMaterial(new StandardMaterial3D
        {
            AlbedoTexture = CaveTexture,
            // Трипланар: UV не нужны, швов на стыках нет
            Uv1Triplanar = true,
            Uv1WorldTriplanar = true,
            Uv1Scale = new Vector3(0.25f, 0.25f, 0.25f),
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled
        });

        var mesh = surface.Commit();
        AddChild(new MeshInstance3D { Name = "CaveMesh", Mesh = mesh });

        var collision = (ConcavePolygonShape3D)mesh.CreateTrimeshShape();
        collision.BackfaceCollision = true;
        var body = new StaticBody3D { Name = "CaveCollision", CollisionLayer = 1, CollisionMask = 1 };
        body.AddChild(new CollisionShape3D { Shape = collision });
        AddChild(body);

        _field.Clear();
        GD.Print($"CaveManager: collision created, surfaces={mesh.GetSurfaceCount()}.");
    }

    private static Vector3I CornerOffset(int corner) =>
        new(corner & 1, (corner >> 1) & 1, (corner >> 2) & 1);

    private void Polygonize(SurfaceTool surface, int[] tet, Vector3I[] points, float[] values,
        List<int> inside, List<int> outside)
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
            return ((Vector3)a).Lerp((Vector3)b, va / (va - vb)) * CellSize;
        }

        if (inside.Count == 1)
        {
            AddClipped(surface, inward,
                Cut(inside[0], outside[0]), Cut(inside[0], outside[1]), Cut(inside[0], outside[2]));
        }
        else if (inside.Count == 3)
        {
            AddClipped(surface, inward,
                Cut(inside[0], outside[0]), Cut(inside[1], outside[0]), Cut(inside[2], outside[0]));
        }
        else
        {
            Vector3 q0 = Cut(inside[0], outside[0]);
            Vector3 q1 = Cut(inside[0], outside[1]);
            Vector3 q2 = Cut(inside[1], outside[1]);
            Vector3 q3 = Cut(inside[1], outside[0]);
            AddClipped(surface, inward, q0, q1, q2);
            AddClipped(surface, inward, q0, q2, q3);
        }
    }

    // Обрезает всё выше входа, чтобы верх шахты остался открытым
    private void AddClipped(SurfaceTool surface, Vector3 inward, Vector3 a, Vector3 b, Vector3 c)
    {
        var input = new[] { a, b, c };
        var output = new List<Vector3>(4);

        for (int i = 0; i < 3; i++)
        {
            Vector3 current = input[i];
            Vector3 next = input[(i + 1) % 3];
            bool currentBelow = current.Y <= _entranceY;
            bool nextBelow = next.Y <= _entranceY;

            if (currentBelow) output.Add(current);
            if (currentBelow != nextBelow)
                output.Add(current.Lerp(next, (_entranceY - current.Y) / (next.Y - current.Y)));
        }

        for (int i = 1; i < output.Count - 1; i++)
            AddTriangle(surface, inward, output[0], output[i], output[i + 1]);
    }

    private void AddTriangle(SurfaceTool surface, Vector3 inward, Vector3 a, Vector3 b, Vector3 c)
    {
        // В Godot лицевая сторона обходится по часовой стрелке
        Vector3 normal = (c - a).Cross(b - a);
        if (normal.LengthSquared() < 1e-12f) return;
        if (normal.Dot(inward) < 0) (b, c) = (c, b);

        surface.AddVertex(a - GlobalPosition);
        surface.AddVertex(b - GlobalPosition);
        surface.AddVertex(c - GlobalPosition);
    }
}
