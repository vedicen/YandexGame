using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Configured before streaming, then read concurrently by region workers and spawn queries.
public partial class BiomeMap : RefCounted
{
    private const int Step = 4;
    private const byte Land = 0, Barrier = 255;
    private readonly record struct Rule(byte Id, Vector2 Temperature, Vector2 Humidity, Vector2 Erosion);
    private ContinentalMap _surface;
    private bool _usesErosion;
    private readonly List<Rule>[] _rules = { new(), new(), new() };
    private FastNoiseLite _temperature, _humidity;
    private int _half, _side;
    private byte[] _cells;

    public void AddBiome(int id, int zone, Vector2 temperature, Vector2 humidity, Vector2 erosion)
    {
        if (id is < 0 or >= 32) return;
        _rules[zone].Add(new Rule((byte)id, temperature, humidity, erosion));
        if (zone == Land && (erosion.X > 0 || erosion.Y < 1)) _usesErosion = true;
    }

    public int Build(ContinentalMap surface, FastNoiseLite temperature, FastNoiseLite humidity,
        int halfSize, int minArea)
    {
        _surface = surface;
        _temperature = temperature;
        _humidity = humidity;
        _half = halfSize;
        _side = 2 * halfSize / Step;
        _cells = null;
        // Zero restores the original metre-by-metre climate sampling.
        if (minArea <= 0 || _rules[Land].Count < 2) return 0;
        _cells = new byte[_side * _side];
        Parallel.For(0, _side, new ParallelOptions { MaxDegreeOfParallelism = 3 }, row =>
        {
            int z = row * Step + Step / 2 - _half;
            for (int col = 0; col < _side; col++)
            {
                int x = col * Step + Step / 2 - _half;
                _cells[row * _side + col] = surface.IsInland(x, z) ? Select(x, z, Land) : Barrier;
            }
        });
        return MergeSmall(_cells, _side, (minArea + Step * Step - 1) / (Step * Step));
    }

    private byte Select(int x, int z, int zone)
    {
        var rules = _rules[zone];
        if (rules.Count == 0) return 0;
        if (rules.Count == 1) return rules[0].Id;
        float t = (_temperature.GetNoise2D(x, z) + 1f) * 0.5f;
        float h = (_humidity.GetNoise2D(x, z) + 1f) * 0.5f;
        float e = _usesErosion && zone == Land ? _surface.ErosionAt(x, z) : 0f;
        // Last matching rule wins; the first is the zone's fallback.
        for (int i = rules.Count - 1; i > 0; i--)
        {
            var rule = rules[i];
            if (t >= rule.Temperature.X && t <= rule.Temperature.Y &&
                h >= rule.Humidity.X && h <= rule.Humidity.Y &&
                (zone != Land || (e >= rule.Erosion.X && e <= rule.Erosion.Y))) return rule.Id;
        }
        return rules[0].Id;
    }

    // Flood fill across the starting area, not per Terrain3D region. Use a spare
    // bit for visited cells and retain only the first threshold pixels of a patch.
    internal static int MergeSmall(byte[] cells, int side, int threshold)
    {
        const byte seen = 128;
        if (threshold <= 1) return 0;
        var queue = new Queue<int>();
        var patch = new int[Math.Min(threshold, cells.Length)];
        var edges = new int[32];
        int merged = 0;
        for (int start = 0; start < cells.Length; start++)
        {
            byte id = cells[start];
            if ((id & seen) != 0) continue;
            Array.Clear(edges);
            uint settled = 0;
            int count = 0;
            cells[start] |= seen;
            queue.Enqueue(start);
            while (queue.TryDequeue(out int i))
            {
                if (count < threshold) patch[count] = i;
                count++;
                int x = i % side;
                if (x > 0) Visit(i - 1);
                if (x + 1 < side) Visit(i + 1);
                if (i >= side) Visit(i - side);
                if (i + side < cells.Length) Visit(i + side);
            }
            if (count >= threshold) continue;
            int best = -1;
            for (int k = 0; k < edges.Length; k++)
                if (edges[k] > 0 && (best < 0 || edges[k] > edges[best])) best = k;
            if (best < 0) continue; // An isolated island surrounded only by coast.
            // Revisit the absorbed cells with their neighbour, so chains of small
            // patches count their combined area before the next merge.
            byte replacement = (byte)((settled & (1u << best)) != 0 ? best | seen : best);
            for (int j = 0; j < count; j++) cells[patch[j]] = replacement;
            merged++;

            void Visit(int next)
            {
                byte other = cells[next];
                if (other == id)
                {
                    cells[next] |= seen;
                    queue.Enqueue(next);
                }
                else if (count < threshold && other != Barrier && (other & 31) != id)
                {
                    edges[other & 31]++;
                    if ((other & seen) != 0) settled |= 1u << (other & 31);
                }
            }
        }
        for (int i = 0; i < cells.Length; i++)
            if (cells[i] != Barrier) cells[i] &= 31;
        return merged;
    }

    public int BiomeAt(int x, int z, int zone)
    {
        if (zone != Land || _cells == null || x < -_half || x >= _half || z < -_half || z >= _half)
            return Select(x, z, zone);
        int u = Math.Clamp(x + _half - Step / 2, 0, (_side - 1) * Step);
        int v = Math.Clamp(z + _half - Step / 2, 0, (_side - 1) * Step);
        int col = Math.Min(u / Step, _side - 2), row = Math.Min(v / Step, _side - 2);
        int i = row * _side + col;
        byte a = _cells[i], b = _cells[i + 1], c = _cells[i + _side], d = _cells[i + _side + 1];
        if (a == b && a == c && a == d && a != Barrier) return a;
        // Bilinear voting on categories, never interpolate numeric texture IDs.
        int dx = u - col * Step, dz = v - row * Step;
        int wa = (Step - dx) * (Step - dz), wb = dx * (Step - dz);
        int wc = (Step - dx) * dz, wd = dx * dz;
        int best = -1, weight = 0;
        Vote(a);
        Vote(b);
        Vote(c);
        Vote(d);
        if (best >= 0) return best;
        // The fine beach can recede past all four coarse samples. Extend the
        // nearest filtered inland biome instead of reintroducing climate specks.
        int nearest = int.MaxValue;
        for (int r = Math.Max(0, row - 2); r <= Math.Min(_side - 1, row + 3); r++)
        for (int k = Math.Max(0, col - 2); k <= Math.Min(_side - 1, col + 3); k++)
        {
            byte id = _cells[r * _side + k];
            if (id == Barrier) continue;
            int sx = k * Step - u, sz = r * Step - v;
            int distance = sx * sx + sz * sz;
            if (distance < nearest) (nearest, best) = (distance, id);
        }
        return best >= 0 ? best : Select(x, z, zone);

        void Vote(byte id)
        {
            if (id == Barrier) return;
            int w = (id == a ? wa : 0) + (id == b ? wb : 0) + (id == c ? wc : 0) + (id == d ? wd : 0);
            if (w > weight || (w == weight && id < best)) (best, weight) = (id, w);
        }
    }

    public byte[] RegionIds(Vector2I origin, int stride, byte[] zones)
    {
        for (int z = 0; z < stride; z++)
        for (int x = 0; x < stride; x++)
        {
            int i = z * stride + x;
            zones[i] = (byte)BiomeAt(origin.X + x, origin.Y + z, zones[i]);
        }
        return zones;
    }
}
