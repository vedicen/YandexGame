using Godot;
using System;

// Configured once before streaming. Workers and cave planning read the same field.
public partial class ContinentalMap : RefCounted
{
    private FastNoiseLite _relief;
    private FastNoiseLite _continents;
    private FastNoiseLite _hills;
    private FastNoiseLite _beachWidth;
    private float _hillHeight;
    private float _scale, _threshold, _land, _depth, _coast;
    public float SeaLevel { get; private set; }

    public void Configure(FastNoiseLite relief, float scale, int halfSize, float frequency,
        float landRatio, float landOffset, float oceanOffset, float transition, float seaLevel,
        float hillFrequency, float hillHeight)
    {
        _relief = relief;
        _scale = scale;
        _land = Math.Max(0.1f, landOffset);
        _depth = Math.Max(0.1f, -oceanOffset);
        _coast = Math.Max(0.001f, transition);
        SeaLevel = seaLevel;
        _hillHeight = hillHeight;
        _hills = new FastNoiseLite
        {
            Seed = relief.Seed ^ 0x37B81C25, Frequency = hillFrequency, FractalOctaves = 4,
            FractalGain = 0.42f
        };
        _beachWidth = new FastNoiseLite
        {
            Seed = relief.Seed ^ 0x61E5A94, Frequency = 0.003f, FractalOctaves = 2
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
    }

    private float Field(float x, float z)
    {
        float value = _continents.GetNoise2D(x, z);
        // A dry starting area for all four spawn points, blended into the seed.
        float radiusSq = x * x + z * z;
        if (radiusSq >= 512 * 512) return value;
        return Mathf.Lerp(1f, value, Mathf.SmoothStep(96, 512, MathF.Sqrt(radiusSq)));
    }

    public float HeightAt(float x, float z)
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
        float shore = Mathf.SmoothStep(0, _coast, Math.Abs(distance));
        return SeaLevel + sign * (offset + relief) * shore;
    }

    public float[] RegionHeights(Vector2I origin, int size)
    {
        var heights = new float[size * size];
        for (int z = 0; z < size; z++)
            for (int x = 0; x < size; x++)
                heights[z * size + x] = HeightAt(origin.X + x, origin.Y + z) / _scale;
        return heights;
    }

    // Values match BiomeRes.Zone. Include a halo so the shoreline in another
    // region paints exactly the same band regardless of streaming order.
    private const byte Land = 0, Ocean = 1, Beach = 2;
    private const int MaxBeach = 30;

    public byte[] RegionZones(Vector2I origin, int size, float[] heights)
    {
        int stride = size + 2 * MaxBeach;
        var wet = new bool[stride * stride];
        var zones = new byte[size * size];
        for (int z = -MaxBeach; z < size + MaxBeach; z++)
        for (int x = -MaxBeach; x < size + MaxBeach; x++)
        {
            bool inside = x >= 0 && z >= 0 && x < size && z < size;
            bool ocean = inside ? heights[z * size + x] * _scale < SeaLevel
                : Field(origin.X + x, origin.Y + z) < _threshold;
            wet[(z + MaxBeach) * stride + x + MaxBeach] = ocean;
            if (inside) zones[z * size + x] = ocean ? Ocean : Land;
        }

        for (int row = 0; row < stride; row++)
        for (int col = 0; col < stride; col++)
        {
            int i = row * stride + col;
            int x = col - MaxBeach, z = row - MaxBeach;
            if (col > 0 && wet[i] != wet[i - 1]) PaintBeach(x - 0.5f, z);
            if (row > 0 && wet[i] != wet[i - stride]) PaintBeach(x, z - 0.5f);
        }
        return zones;

        // Union of horizontal discs centred on actual land/water crossings.
        // This measures metres, not elevation or a continental noise interval.
        void PaintBeach(float cx, float cz)
        {
            float noise = _beachWidth.GetNoise2D(origin.X + cx, origin.Y + cz);
            float radius = Mathf.Lerp(15, MaxBeach, Mathf.SmoothStep(-0.55f, 0.55f, noise));
            int end = Math.Min(size - 1, Mathf.FloorToInt(cz + radius));
            for (int z = Math.Max(0, Mathf.CeilToInt(cz - radius)); z <= end; z++)
            {
                float dz = z - cz;
                float dx = MathF.Sqrt(Math.Max(0, radius * radius - dz * dz));
                int left = Math.Max(0, Mathf.CeilToInt(cx - dx));
                int right = Math.Min(size - 1, Mathf.FloorToInt(cx + dx));
                if (right >= left) Array.Fill(zones, Beach, z * size + left, right - left + 1);
            }
        }
    }

    public int ZoneAt(int x, int z) =>
        RegionZones(new Vector2I(x, z), 1, new[] { HeightAt(x, z) / _scale })[0];
}
