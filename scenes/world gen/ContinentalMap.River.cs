using Godot;
using System;
using System.Collections.Generic;

public partial class ContinentalMap
{
    private ArrayMesh _tuft;

    // Sample exactly the same metre grid as Terrain3D. Neighbouring regions
    // duplicate the shared edge, never the faces, so neither owns the other.
    public void AddRouteRegion(Node3D root, int size, Material material, Mesh rock, Material stone)
    {
        if (_mountainHeight == 0 || DisplayServer.GetName() == "headless") return;
        var origin = new Vector2(root.Position.X, root.Position.Z);
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var uv = new List<Vector2>();
        var flow = new List<Vector2>();
        var opacity = new List<Color>();
        var triangles = new List<int>();
        var stones = new List<(Transform3D Transform, Color Tint)>();
        var grass = new List<(Transform3D Transform, Color Tint)>();
        using var rng = new RandomNumberGenerator
        {
            Seed = unchecked((uint)(_relief.Seed ^ ((int)origin.X * 73856093) ^ ((int)origin.Y * 19349663)))
        };
        int stride = size + 1;
        int[] grid = null;
        for (int bz = 0; bz <= size; bz += Bin)
        for (int bx = 0; bx <= size; bx += Bin)
        {
            var start = origin + new Vector2(bx, bz);
            var key = new Vector2I(Mathf.FloorToInt(start.X / Cell), Mathf.FloorToInt(start.Y / Cell));
            int index = (Mathf.FloorToInt(start.Y / Bin) & (Bins - 1)) * Bins +
                (Mathf.FloorToInt(start.X / Bin) & (Bins - 1));
            var lines = IndexRoutes(key)[index];
            if (lines == null) continue;
            if (bx < size && bz < size)
                foreach (var segment in lines)
                    if (!segment.River) MarkTrail(segment, start);
            for (int z = bz; z < Math.Min(stride, bz + Bin); z++)
            for (int x = bx; x < Math.Min(stride, bx + Bin); x++)
            {
                var p = origin + new Vector2(x, z);
                var line = SampleRoute(p);
                if (!line.Found) continue;
                if (x < size && z < size)
                    Scatter(p, line);
                if (!line.River || line.Distance > line.Width + 1.6f) continue;
                grid ??= new int[stride * stride];
                float water = Math.Max(SeaLevel + 0.025f, line.Height);
                vertices.Add(new Vector3(x, water, z));
                // Use the continuous slope instead of per-face derivatives, so
                // highlights cross both the one-metre grid and region borders.
                Vector2 slope = line.Direction * line.Grade;
                normals.Add(new Vector3(slope.X, 1, slope.Y).Normalized());
                uv.Add(new Vector2(line.Across, line.Along));
                flow.Add(new Vector2(line.Width - line.Distance, line.Grade));
                // Fade before the endpoint where downstream UVs stop advancing.
                float river = Mathf.SmoothStep(1.5f, 12f, line.ToMouth);
                opacity.Add(new Color(1f, 1f, 1f, river));
                grid[z * stride + x] = vertices.Count;
            }
        }
        if (stones.Count > 0) AddBatch("RouteStones", rock, stone, stones, 410);
        if (grass.Count > 0) AddBatch("Tufts", _tuft ??= CreateTuft(), null, grass, 220);

        void AddBatch(string name, Mesh asset, Material surface,
            List<(Transform3D Transform, Color Tint)> items, int distance)
        {
            var batch = new MultiMesh
            {
                Mesh = asset, TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseColors = true, InstanceCount = items.Count
            };
            for (int i = 0; i < items.Count; i++)
            {
                batch.SetInstanceTransform(i, items[i].Transform);
                batch.SetInstanceColor(i, items[i].Tint);
            }
            root.AddChild(new MultiMeshInstance3D
            {
                Name = name, Multimesh = batch, MaterialOverride = surface,
                VisibilityRangeEnd = distance, VisibilityRangeEndMargin = 30
            });
        }
        if (grid == null) return;
        for (int z = 0; z < size; z++)
        for (int x = 0; x < size; x++)
        {
            int i = z * stride + x;
            int a = grid[i] - 1, b = grid[i + 1] - 1, c = grid[i + stride] - 1, d = grid[i + stride + 1] - 1;
            if (a < 0 || b < 0 || c < 0 || d < 0) continue;
            if (opacity[a].A + opacity[b].A + opacity[c].A + opacity[d].A == 0f) continue;
            triangles.Add(a); triangles.Add(b); triangles.Add(c);
            triangles.Add(c); triangles.Add(b); triangles.Add(d);
        }
        if (triangles.Count == 0) return;
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = opacity.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uv.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV2] = flow.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = triangles.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        root.AddChild(new MeshInstance3D
        {
            Name = "River", Mesh = mesh, MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });

        // A distance marker belongs to one segment and one bin, even on a bend.
        void MarkTrail(Segment line, Vector2 start)
        {
            const float interval = 33;
            float t = interval - line.Start % interval;
            if (t > line.Length) return;
            var forward = (line.B.Pos - line.A.Pos) / line.Length;
            var p = (line.A.Pos + forward * t - forward.Orthogonal() * 2.55f).Round();
            if (p.X < start.X || p.Y < start.Y || p.X >= start.X + Bin || p.Y >= start.Y + Bin) return;
            var sample = SampleRoute(p);
            if (sample.River || sample.Distance < 1.95f) return;
            var at = new Vector3(p.X - origin.X, HeightAt(p.X, p.Y), p.Y - origin.Y);
            Stone(at, new(1.05f, 0.74f, 0.95f), new("736a5b"));
            Stone(at + Vector3.Up * 0.49f, new(0.82f, 0.41f, 0.72f), new("b9ae95"));
            Stone(at + Vector3.Up * 0.80f, new(0.56f, 0.32f, 0.5f), new("bc512d"));
            Stone(at + Vector3.Up * 1.06f, new(0.37f, 0.32f, 0.39f), new("dad2be"));
        }

        void Scatter(Vector2 p, Sample line)
        {
            float edge = line.Distance - line.Width;
            if (line.River ? edge < -2.5f || edge > 6 : edge < 0.12f || line.Distance < 1.05f || line.Distance > 5.5f)
                return;
            float patch = _banks.GetNoise2D(p.X + 73, p.Y - 126);
            bool plant = line.River ? edge > 0.35f && patch < 0.08f : patch < 0.08f || line.Distance < 1.85f;
            float density = plant ? 0.44f - patch : line.River ? 0.32f + patch * 0.43f : 0.12f + patch * 0.28f;
            if (rng.Randf() > density) return;
            float ground = HeightAt(p.X, p.Y);
            if (ground <= SeaLevel + 0.4f || Math.Abs(ground - line.Height) > (line.River ? 3f : 1.9f)) return;
            var at = new Vector3(p.X - origin.X, ground, p.Y - origin.Y);
            if (plant)
            {
                float height = rng.RandfRange(0.55f, 1.25f) * (line.River ? 1.32f : 1f);
                var rot = new Basis(Vector3.Up, rng.Randf() * Mathf.Tau);
                var tint = new Color("375f30").Lerp(new Color("919d43"), rng.Randf());
                grass.Add((new(rot.Scaled(Vector3.One * height), at), tint));
                return;
            }
            float r = rng.Randf();
            float scale = 0.14f + r*r * (line.River ? 2.2f : (line.Distance - 1.6f) * 0.55f);
            float tall = scale * rng.RandfRange(0.55f, 1.15f);
            if (line.River && edge < 0 && ground + tall * 0.48f < line.Height) return;
            var color = new Color("474b50").Lerp(new Color("aba18c"), rng.Randf());
            if (line.River && edge < 0.7f) color = color.Darkened(0.24f);
            Stone(at - Vector3.Up * tall * 0.12f, new(scale, tall, scale * rng.RandfRange(0.68f, 1.2f)), color);
        }

        void Stone(Vector3 at, Vector3 scale, Color color)
        {
            var basis = new Basis(Vector3.Up, rng.Randf() * Mathf.Tau) * Basis.FromScale(scale);
            stones.Add((new Transform3D(basis, at), color));
        }
    }

    // One shared clump, with darker roots and lighter tips. Instance colour,
    // size and orientation vary per patch without adding individual nodes.
    private static ArrayMesh CreateTuft()
    {
        using var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        tool.SetMaterial(new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true, VertexColorIsSrgb = true, Roughness = 1
        });
        for (int i = 0; i < 21; i++)
        {
            Vector3 axis = Vector3.Right.Rotated(Vector3.Up, i * 2.4f);
            Vector3 across = axis.Cross(Vector3.Up) * 0.052f;
            float spread = (i % 7) / 7f;
            Vector3 foot = axis * spread * 0.38f - Vector3.Up * 0.19f;
            Vector3 tip = axis * spread * 0.68f + Vector3.Up * (0.66f - 0.4f * spread + i % 3 * 0.06f);
            // Both sides face the sky for lighting. Turning off backface
            // culling would flip the back normals and leave half the grass black.
            for (int face = -1; face <= 1; face += 2)
            {
                tool.SetNormal(Vector3.Up);
                tool.SetColor(new Color(0.26f, 0.34f, 0.22f));
                tool.AddVertex(foot - across * face);
                tool.AddVertex(foot + across * face);
                tool.SetColor(Colors.White);
                tool.AddVertex(tip);
            }
        }
        return tool.Commit();
    }
}
