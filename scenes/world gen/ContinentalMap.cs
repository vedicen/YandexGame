using Godot;
using System;
using System.Collections.Generic;

// Configured once before streaming. Workers and cave planning read the same field.
public partial class ContinentalMap : RefCounted, IPlacementSurface
{
    private FastNoiseLite _relief;
    private FastNoiseLite _continents;
    private FastNoiseLite _hills;
    private FastNoiseLite _erosion, _ridges, _banks;
    private float _mountainThreshold, _mountainHeight;
    private FastNoiseLite _beachWidth;
    private float _hillHeight;
    private float _coastRun;
    internal const int CoastCell = 8;
    // Overlap by the full distance cap: an unseen crossing cannot influence
    // either copy of an edge. Keep only a bounded working set across workers.
    private const int TileSize = 1024, Padding = 512;
    private const int Side = (TileSize + 2 * Padding) / CoastCell + 1;
    private readonly Dictionary<Vector2I, float[]> _tiles = new();
    private readonly Queue<Vector2I> _order = new();
    [ThreadStatic] private static (ulong Owner, Vector2I Key, float[] Values) _lastTile;
    private static long _version;
    private ulong _owner;
    private float _scale, _threshold, _land, _depth, _coast;
    public float SeaLevel { get; private set; }
    float IPlacementSurface.FloorAt(Vector2 p, float clearance)
    {
        float height = HeightAt(p.X, p.Y);
        return height > SeaLevel && !OnRoute(p.X, p.Y, clearance) ? height : float.NaN;
    }

    public void Configure(FastNoiseLite relief, float scale, int halfSize, float frequency,
        float landRatio, float landOffset, float oceanOffset, float transition, float seaLevel,
        float hillFrequency, float hillHeight, float coastRun,
        float erosionFrequency, float mountainThreshold, float mountainHeight, float ridgeFrequency, float ridgeWarp)
    {
        _relief = relief;
        _scale = scale;
        _land = Math.Max(0.1f, landOffset);
        _depth = Math.Max(0.1f, -oceanOffset);
        _coast = Math.Max(0.001f, transition);
        SeaLevel = seaLevel;
        _hillHeight = hillHeight;
        _coastRun = Math.Max(1f, coastRun);
        _mountainThreshold = Math.Clamp(mountainThreshold, 0f, 0.99f);
        _mountainHeight = Math.Max(0f, mountainHeight);
        _banks = new FastNoiseLite
        {
            Seed = relief.Seed ^ 0x617C51A, Frequency = 0.075f, FractalOctaves = 3
        };
        _erosion = new FastNoiseLite
        {
            Seed = relief.Seed ^ 0x29CA541D, Frequency = erosionFrequency,
            FractalOctaves = 3, FractalGain = 0.38f
        };
        _ridges = new FastNoiseLite
        {
            Seed = relief.Seed ^ 0x715D20AB, Frequency = ridgeFrequency,
            FractalType = FastNoiseLite.FractalTypeEnum.Ridged,
            FractalOctaves = 4, FractalGain = 0.36f,
            DomainWarpEnabled = ridgeWarp > 0, DomainWarpAmplitude = ridgeWarp,
            DomainWarpFrequency = ridgeFrequency * 0.7f, DomainWarpFractalOctaves = 2
        };
        _hills = new FastNoiseLite
        {
            Seed = relief.Seed ^ 0x37B81C25, Frequency = hillFrequency, FractalOctaves = 4,
            FractalGain = 0.42f
        };
        _beachWidth = new FastNoiseLite
        {
            Seed = relief.Seed ^ 0x61E5A94, Frequency = 0.016f, FractalOctaves = 3,
            FractalGain = 0.42f
        };
        _continents = new FastNoiseLite
        {
            Seed = relief.Seed ^ 0x53D72A91, Frequency = frequency, FractalOctaves = 3
        };
        // A noise value isn't a percentile. Calibrate on a regular 32 m grid
        // over all 32x32 regions, independently of the player's draw distance.
        const int stride = 32;
        int side = 2 * halfSize / stride;
        var samples = new float[side * side];
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
                samples[z * side + x] = Field(x * stride + stride / 2 - halfSize,
                    z * stride + stride / 2 - halfSize);
        Array.Sort(samples);
        int split = Math.Clamp(Mathf.RoundToInt((1 - landRatio) * samples.Length), 1, samples.Length - 1);
        _threshold = (samples[split - 1] + samples[split]) * 0.5f;
        _tiles.Clear();
        _order.Clear();
        _routes.Clear();
        _routeOrder.Clear();
        _indices.Clear();
        _indexOrder.Clear();
        _owner = (ulong)System.Threading.Interlocked.Increment(ref _version);
    }

    private float Field(float x, float z)
    {
        float value = _continents.GetNoise2D(x, z);
        // A dry starting area for all four spawn points, blended into the seed.
        float radiusSq = x * x + z * z;
        if (radiusSq >= 200 * 200) return value;
        return Mathf.Lerp(1f, value, Mathf.SmoothStep(40, 200, MathF.Sqrt(radiusSq)));
    }

    // Signed metres to the coastline, shared by every region and cave. A noise
    // interval alone can span hundreds of metres on one shore and just a few on another.
    private float[] BuildShoreDistances(Vector2I key)
    {
        const int side = Side;
        var origin = key * TileSize - Vector2I.One * Padding;
        var field = new float[side * side];
        var distances = new float[field.Length];
        Array.Fill(distances, Padding);
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            int i = z * side + x;
            field[i] = Field(origin.X + x * CoastCell, origin.Y + z * CoastCell) - _threshold;
            if (x > 0) Crossing(i, i - 1);
            if (z > 0) Crossing(i, i - side);
        }

        void Crossing(int a, int b)
        {
            if ((field[a] < 0) == (field[b] < 0)) return;
            float along = CoastCell * field[a] / (field[a] - field[b]);
            distances[a] = Math.Min(distances[a], along);
            distances[b] = Math.Min(distances[b], CoastCell - along);
        }

        PropagateDistances(distances, side);
        for (int i = 0; i < field.Length; i++)
            if (field[i] < 0) distances[i] = -distances[i];
        return distances;
    }

    // Two chamfer passes propagate the interpolated crossings in all directions.
    internal static void PropagateDistances(float[] distances, int side)
    {
        const float diagonal = CoastCell * 1.41421356f;
        for (int pass = 0; pass < 2; pass++)
        {
            int step = pass == 0 ? 1 : -1;
            int i = pass == 0 ? 0 : distances.Length - 1;
            for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++, i += step)
            {
                float d = distances[i];
                if (x > 0) d = Math.Min(d, distances[i - step] + CoastCell);
                if (z > 0)
                {
                    int prev = i - step * side;
                    d = Math.Min(d, distances[prev] + CoastCell);
                    if (x > 0) d = Math.Min(d, distances[prev - step] + diagonal);
                    if (x + 1 < side) d = Math.Min(d, distances[prev + step] + diagonal);
                }
                distances[i] = d;
            }
        }
    }

    internal float ShoreDistance(float x, float z)
    {
        var key = new Vector2I(Mathf.FloorToInt(x / TileSize), Mathf.FloorToInt(z / TileSize));
        if (_lastTile.Owner != _owner || _lastTile.Key != key)
        {
            lock (_tiles)
            {
                if (!_tiles.TryGetValue(key, out var tile))
                {
                    if (_order.Count >= 128) _tiles.Remove(_order.Dequeue());
                    _tiles.Add(key, tile = BuildShoreDistances(key));
                    _order.Enqueue(key);
                }
                _lastTile = (_owner, key, tile);
            }
        }
        var values = _lastTile.Values;
        float u = (x - key.X * TileSize + Padding) / CoastCell;
        float v = (z - key.Y * TileSize + Padding) / CoastCell;
        int col = (int)u, row = (int)v;
        int a = row * Side + col, b = a + Side;
        return Mathf.Lerp(Mathf.Lerp(values[a], values[a + 1], u - col),
            Mathf.Lerp(values[b], values[b + 1], u - col), v - row);
    }

    // Sample in world coordinates, including outside the precomputed climate grid.
    // Stretch the central FBM distribution so high erosion is reachable.
    public float ErosionAt(float x, float z)
    {
        float erosion = Math.Clamp(0.5f + 0.86f * _erosion.GetNoise2D(x, z), 0f, 1f);
        return erosion * Mathf.SmoothStep(80f, 320f, MathF.Sqrt(x * x + z * z));
    }

    private float MountainRise(float x, float z, float inland)
    {
        if (inland <= MaxBeach || _mountainHeight == 0) return 0;
        float erosion = ErosionAt(x, z);
        if (erosion <= _mountainThreshold) return 0;
        float mass = Mathf.SmoothStep(_mountainThreshold, 1f, erosion);
        float ridge = Math.Clamp(0.5f + 0.5f * _ridges.GetNoise2D(x, z), 0f, 1f);
        // Keep the entire beach intact and reach full relief before the distance cap.
        float coast = Mathf.SmoothStep(MaxBeach, 240f, inland);
        return _mountainHeight * mass * coast * (0.25f + 0.75f * ridge * ridge);
    }

    private float NaturalHeight(float x, float z)
    {
        float distance = Field(x, z) - _threshold;
        float sign = distance >= 0 ? 1 : -1;
        float offset = distance >= 0 ? _land : _depth;
        float relief = sign * _relief.GetNoise2D(x, z) * _scale;
        if (sign > 0)
        {
            // Fold deep negative relief into a second range of rounded uplands
            // instead of compressing half the continent into a flat coastal plain.
            relief += _hillHeight * _hills.GetNoise2D(x, z);
            if (relief < 0)
                relief = -relief * 0.8f * Mathf.SmoothStep(0, 18, -relief);
        }
        else if (relief < 0) relief /= 1 - relief / offset;
        float height = offset + relief;
        // Keep the precise noise contour for the first few metres. Beyond it,
        // stretch the ramp with elevation, easing out into the original relief.
        float baseHeight = Math.Min(3f, height);
        float rise = baseHeight * Mathf.SmoothStep(0, _coast, Math.Abs(distance));
        float extra = height - baseHeight;
        if (extra <= 0 && sign < 0) return SeaLevel - rise;
        float metres = Math.Max(0, sign * ShoreDistance(x, z));
        if (extra > 0)
        {
            float run = metres * metres / (metres + 12f);
            float t = Math.Min(1, run / (_coastRun * extra));
            rise += extra * t * (2 - t);
        }
        return sign > 0 ? SeaLevel + rise + MountainRise(x, z, metres) : SeaLevel - rise;
    }

    public float HeightAt(float x, float z)
    {
        float height = NaturalHeight(x, z);
        if (height <= SeaLevel - 1.35f || _mountainHeight == 0) return height;
        var route = SampleRoute(new Vector2(x, z));
        if (!route.Found) return height;
        float d = route.Distance;
        // Continue the channel through the beach. The ocean mesh is generated
        // only over submerged terrain, so leave a wet overlap before the tip.
        if (route.River && route.ToMouth < 20f)
        {
            float mouth = (1f - Mathf.SmoothStep(12f, 20f, route.ToMouth))
                * Mathf.SmoothStep(-1f, 2.5f, route.Width - d);
            height = Mathf.Lerp(height, Math.Min(height, SeaLevel - 1.35f), mouth);
        }
        if (height <= SeaLevel) return height;
        if (!route.River)
        {
            // Leave room for both collision triangles under the player, even
            // where the worn dirt narrows to a single metre.
            float verge = 2.45f + 0.42f * route.Width;
            float tread = route.Height + 0.075f * _banks.GetNoise2D(x * 3f, z * 3f);
            return Mathf.Lerp(tread, height, Mathf.SmoothStep(verge, 8f + route.Width, d));
        }

        // Keep the banks above the water plane, including on sloping terrain.
        float edge = d - route.Width;
        float channel = route.Height + Mathf.Clamp(edge * 0.58f, -1.35f, 1.1f);
        float shoulder = Mathf.SmoothStep(1f, 14f, edge);
        float carved = Mathf.Lerp(channel, height, shoulder);
        return Mathf.Lerp(height, Math.Max(SeaLevel + 0.005f, carved),
            Mathf.SmoothStep(0f, 0.06f, height - SeaLevel));
    }

    public float[] RegionHeights(Vector2I origin, int size)
    {
        var heights = new float[size * size];
        for (int z = 0; z < size; z++)
            for (int x = 0; x < size; x++)
                heights[z * size + x] = HeightAt(origin.X + x, origin.Y + z) / _scale;
        return heights;
    }

    // Values match TerrainBiome.Zone. Include a halo so the shoreline in another
    // region paints exactly the same band regardless of streaming order.
    private const byte Land = 0, Ocean = 1, Beach = 2;
    private const int MaxBeach = 30;

    private float BeachWidth(float x, float z)
    {
        float noise = _beachWidth.GetNoise2D(x, z);
        noise += 0.24f * _beachWidth.GetNoise2D(x * 3.7f + 183, z * 3.7f - 271);
        return Mathf.Lerp(15, MaxBeach, Mathf.SmoothStep(-0.65f, 0.65f, noise));
    }

    // The global climate grid only needs a barrier between land masses.
    // RegionZones still owns the precise metre-resolution shoreline.
    internal bool IsInland(int x, int z)
    {
        float distance = ShoreDistance(x, z);
        return distance > MaxBeach || (distance > 15 && distance > BeachWidth(x, z));
    }

    public byte[] RegionZones(Vector2I origin, int innerSize, float[] heights, int padding)
    {
        int size = innerSize + padding * 2;
        origin -= Vector2I.One * padding;
        int stride = size + 2 * MaxBeach;
        var wet = new bool[stride * stride];
        var zones = new byte[size * size];
        var coastDistanceSq = new float[zones.Length];
        Array.Fill(coastDistanceSq, float.PositiveInfinity);
        for (int z = -MaxBeach; z < size + MaxBeach; z++)
        for (int x = -MaxBeach; x < size + MaxBeach; x++)
        {
            bool inside = x >= 0 && z >= 0 && x < size && z < size;
            int ix = x - padding, iz = z - padding;
            bool ocean = ix >= 0 && iz >= 0 && ix < innerSize && iz < innerSize
                ? heights[iz * innerSize + ix] * _scale < SeaLevel
                : Field(origin.X + x, origin.Y + z) < _threshold;
            wet[(z + MaxBeach) * stride + x + MaxBeach] = ocean;
            if (inside) zones[z * size + x] = ocean ? Ocean : Land;
        }

        for (int row = 0; row < stride; row++)
        for (int col = 0; col < stride; col++)
        {
            int i = row * stride + col;
            int x = col - MaxBeach, z = row - MaxBeach;
            if (col > 0 && wet[i] != wet[i - 1]) MarkCrossing(x - 0.5f, z);
            if (row > 0 && wet[i] != wet[i - stride]) MarkCrossing(x, z - 0.5f);
        }
        // Vary the width at the actual beach edge, not at the centres of
        // overlapping discs (their union used to smooth out small inlets).
        for (int i = 0; i < zones.Length; i++)
        {
            if (coastDistanceSq[i] > MaxBeach * MaxBeach) continue;
            float x = origin.X + i % size, z = origin.Y + i / size;
            float width = BeachWidth(x, z);
            if (coastDistanceSq[i] <= width * width) zones[i] = Beach;
        }
        return zones;

        void MarkCrossing(float cx, float cz)
        {
            const float radius = MaxBeach;
            int end = Math.Min(size - 1, Mathf.FloorToInt(cz + radius));
            for (int z = Math.Max(0, Mathf.CeilToInt(cz - radius)); z <= end; z++)
            {
                float dz = z - cz;
                float dx = MathF.Sqrt(Math.Max(0, radius * radius - dz * dz));
                int left = Math.Max(0, Mathf.CeilToInt(cx - dx));
                int right = Math.Min(size - 1, Mathf.FloorToInt(cx + dx));
                for (int x = left; x <= right; x++)
                {
                    int i = z * size + x;
                    float delta = x - cx;
                    coastDistanceSq[i] = Math.Min(coastDistanceSq[i], delta * delta + dz * dz);
                }
            }
        }
    }

    public int ZoneAt(int x, int z) =>
        RegionZones(new Vector2I(x, z), 1, new[] { HeightAt(x, z) / _scale }, 0)[0];
}
