using Earth2150.Formats.Lnd;

namespace Earth2150.World;

/// <summary>
/// The landscape generated beyond a level's edge (presentation only, see <see cref="Outskirts"/>). Heights continue the
/// edge profile (blurred more the further out, so the edge is not extruded into stripes) and its trend, and blend into
/// procedural hills and ridges whose strength follows how mountainous the nearby edge is; far out a ring of hazy
/// mountains closes the horizon. Where the edge lies under the sea, the sea continues with a noisy coastline and a
/// beach. Terrain types continue the edge vertices' types into meandering regions and are otherwise chosen by height
/// and slope with statistics learned from the level itself (rock where its steep ground is rock, sand at its shores,
/// snow where it has snow). Deterministic per seed; every read is thread-safe.
/// </summary>
public sealed class OutskirtField
{
    public int Width { get; }
    public int Height { get; }
    /// <summary>Level of the sea that continues beyond wet edges, or null when no edge vertex lies under water.</summary>
    public float? SeaLevel { get; }
    /// <summary>Most frequent terrain type of the level (used where nothing else applies).</summary>
    public int CommonType { get; }

    /// <summary>Share of wet edge vertices below which no sea surrounds the map (a river or a pond reaching the edge).</summary>
    private const float MinSeaShare = 0.03f;
    /// <summary>How far a dry bank in the last rows may rise above the water inside it and still count as a sea edge.</summary>
    private const float BankHeight = 3.5f;
    /// <summary>Width (cells, both sides of an edge) of the band whose shading runs smoothly across the edge.</summary>
    public const int SeamBand = 3;
    /// <summary>
    /// Rows along each edge that are often a border of the level's own, which the original never showed: a bevel falling
    /// away by a few units, or a narrow bank between the sea inside and the sea beyond. With the outskirts the map draws
    /// their heights continuing the rows inside them (<see cref="VisualHeight"/>).
    /// </summary>
    public const int BorderRows = 3;
    /// <summary>
    /// Rows along each edge whose tiles the map shows mirrored from the rows inside them with the outskirts (terrain
    /// shader <c>seam_rows</c>), and inside which the land beyond takes its types: the border rows (another type, a ridge
    /// of tiles) and the row next to them, whose tiles still carry the transition into them (mirrored, it drew a line).
    /// </summary>
    public const int TileRows = 4;

    private readonly TerrainGrid _grid;
    private readonly byte[] _vertexTypes;
    private readonly int _p;
    private readonly float[] _h, _wet, _level, _depth, _trend, _mount;
    private readonly double[] _hCum, _wetCum, _levelCum, _depthCum, _trendCum, _mountCum;
    /// <summary>Sea bed depth beyond the edge where the map's own water says nothing (no wet rows inside a wet edge).</summary>
    private const float DefaultDepth = 1.2f;
    /// <summary>Per terrain type, the cumulative count of edge vertices of that type along the loop.</summary>
    private readonly double[][] _typeCum;
    private readonly byte[] _types;
    private readonly uint _seed;

    /// <summary>The seed the field was made with (for decoration placed on it).</summary>
    public uint SeedValue => _seed;
    private readonly float _ampLow, _ampHigh, _rimHeight, _hMin, _hMax, _sMax, _hSd, _sSd;
    private readonly (int Type, float Prior, float MuH, float SdH, float MuS, float SdS)[] _classes;

    public OutskirtField(TerrainGrid grid, float[] cornerTypes, uint seed)
    {
        _seed = seed;
        _grid = grid;
        Width = grid.CellsX;
        Height = grid.CellsY;
        int vx = grid.VerticesX, vy = grid.VerticesY;

        // Per-vertex terrain types, read back from the cells' corner types (TerrainTextures.CornerTypes).
        var vertexTypes = _vertexTypes = new byte[vx * vy];
        for (var cy = 0; cy < grid.CellsY; cy++)
        {
            for (var cx = 0; cx < grid.CellsX; cx++)
            {
                var packed = (int)cornerTypes[cy * grid.CellsX + cx];
                vertexTypes[cy * vx + cx] = (byte)(packed & 7);
                vertexTypes[cy * vx + cx + 1] = (byte)((packed >> 3) & 7);
                vertexTypes[(cy + 1) * vx + cx] = (byte)((packed >> 6) & 7);
                vertexTypes[(cy + 1) * vx + cx + 1] = (byte)((packed >> 9) & 7);
            }
        }

        float Slope(int x, int y)
        {
            var dx = (grid.HeightAt(x + 1, y) - grid.HeightAt(x - 1, y)) * 0.5f;
            var dy = (grid.HeightAt(x, y + 1) - grid.HeightAt(x, y - 1)) * 0.5f;
            return MathF.Sqrt(dx * dx + dy * dy);
        }

        // Level statistics: height range and spread, and per type how high and how steep its ground is.
        var count = new int[8];
        var sumH = new double[8];
        var sumH2 = new double[8];
        var sumS = new double[8];
        var sumS2 = new double[8];
        double allH = 0, allH2 = 0, allS = 0, allS2 = 0;
        _hMin = float.MaxValue;
        _hMax = float.MinValue;
        var slopes = new float[vx * vy];
        for (var y = 0; y < vy; y++)
        {
            for (var x = 0; x < vx; x++)
            {
                var i = y * vx + x;
                float h = grid.Heights[i], s = Slope(x, y);
                slopes[i] = s;
                int t = vertexTypes[i];
                count[t]++;
                sumH[t] += h;
                sumH2[t] += h * h;
                sumS[t] += s;
                sumS2[t] += s * s;
                allH += h;
                allH2 += h * h;
                allS += s;
                allS2 += s * s;
                _hMin = MathF.Min(_hMin, h);
                _hMax = MathF.Max(_hMax, h);
            }
        }

        var n = (double)(vx * vy);
        _hSd = (float)Math.Sqrt(Math.Max(allH2 / n - (allH / n) * (allH / n), 0));
        _sSd = (float)Math.Sqrt(Math.Max(allS2 / n - (allS / n) * (allS / n), 0));
        var sortedSlopes = (float[])slopes.Clone();
        Array.Sort(sortedSlopes);
        _sMax = MathF.Max(sortedSlopes[(int)(sortedSlopes.Length * 0.98)], 0.2f);
        CommonType = Array.IndexOf(count, count.Max());
        var classes = new List<(int, float, float, float, float, float)>();
        for (var t = 0; t < 8; t++)
        {
            if (count[t] < Math.Max(n * 0.01, 8))
                continue;
            var c = count[t];
            var muH = sumH[t] / c;
            var muS = sumS[t] / c;
            var sdH = Math.Sqrt(Math.Max(sumH2[t] / c - muH * muH, 0));
            var sdS = Math.Sqrt(Math.Max(sumS2[t] / c - muS * muS, 0));
            classes.Add((t, MathF.Log((float)(c / n)) * 0.6f, (float)muH, MathF.Max((float)sdH, MathF.Max(_hSd * 0.2f, 0.4f)),
                (float)muS, MathF.Max((float)sdS, MathF.Max(_sSd * 0.3f, 0.04f))));
        }

        if (classes.Count == 0)
            classes.Add((CommonType, 0f, (_hMin + _hMax) / 2, 10f, 0.2f, 1f));
        _classes = classes.ToArray();

        // The edge as a closed loop of vertices (clockwise from the top-left corner).
        _p = 2 * (Width + Height);
        _h = new float[_p];
        _wet = new float[_p];
        _level = new float[_p];
        _depth = new float[_p];
        _trend = new float[_p];
        _mount = new float[_p];
        _types = new byte[_p];
        var seaLevels = new Dictionary<int, int>();
        for (var i = 0; i < _p; i++)
        {
            var (x, y) = PerimeterVertex(i);
            var (nx, ny) = InwardNormal(i);
            // The last vertex row often has no water level of its own (the map's water fades out over the last cell),
            // so the row inside counts too.
            foreach (var (wx, wy) in new[] { (x, y), (x + nx, y + ny) })
            {
                if (grid.IsWet(wx, wy))
                {
                    var key = (int)MathF.Round(grid.WaterAt(wx, wy) * 4);
                    seaLevels[key] = seaLevels.GetValueOrDefault(key) + 1;
                }
            }
        }

        // The sea: the most common water level among wet edge vertices (other lakes at the edge get a bank instead).
        if (seaLevels.Count > 0)
            SeaLevel = seaLevels.MaxBy(kv => kv.Value).Key / 4f;

        for (var i = 0; i < _p; i++)
        {
            var (x, y) = PerimeterVertex(i);
            var (nx, ny) = InwardNormal(i);
            // The edge as drawn: its last rows continue the slope inside them (see VisualHeight).
            var h = VisualHeight(x, y);
            _h[i] = h;
            // Types from the first row inside the level's own border rows (see TileRows): the land beyond continues the
            // level's content instead.
            _types[i] = vertexTypes[Math.Clamp(y + TileRows * ny, 0, vy - 1) * vx + Math.Clamp(x + TileRows * nx, 0, vx - 1)];
            bool Wet(int wx, int wy) => grid.WaterAt(wx, wy) > VisualHeight(wx, wy);
            // Water continues beyond every wet edge vertex at its own level (lakes at other levels too). Edges often end
            // in one to three vertex rows without a water level, below the water or as a narrow dry bank a few units
            // above it (Summer Bay's west shore): the rows inside decide then, so the sea goes on beyond the bank.
            var level = Wet(x, y) ? grid.WaterAt(x, y) : 0f;
            for (var k = 1; k <= 3 && level <= 0; k++)
            {
                if (Wet(x + k * nx, y + k * ny) && h < grid.WaterAt(x + k * nx, y + k * ny) + BankHeight)
                    level = grid.WaterAt(x + k * nx, y + k * ny);
            }

            _wet[i] = level > 0 ? 1 : 0;
            _level[i] = level;
            // The map's sea bed depth here, which the sea beyond continues before it deepens, so the sea's tone runs on
            // across the edge: the deeper of the bed as drawn at the edge (its last rows continue the slope inside them; a
            // bevel falling away makes it deeper) and of the wet rows just inside the border rows (many levels raise their
            // last rows into a shallow rim or a dry bank, which would make the sea beyond lighter than the sea inside).
            if (level > 0)
            {
                float sum = 0;
                var rows = 0;
                for (var k = BorderRows; k < BorderRows + 6; k++)
                {
                    var depth = level - grid.HeightAt(x + k * nx, y + k * ny);
                    if (depth > 0.1f)
                    {
                        sum += depth;
                        rows++;
                    }
                }

                var drawn = level - h > 0.15f ? level - h : 0f;
                var below = MathF.Max(drawn, rows > 0 ? sum / rows : 0f);
                _depth[i] = below > 0 ? Math.Clamp(below, 0.3f, 8f) : DefaultDepth;
            }
            // Trend: how the ground rises towards the edge over the last 6 cells (continued outwards for a while).
            var inner = grid.HeightAt(x + nx * 6, y + ny * 6);
            _trend[i] = Math.Clamp((h - inner) / 6f, -1.2f, 1.2f);
            // Mountainousness: mean slope over the 12 cells next to the edge.
            var steep = 0f;
            for (var k = 0; k < 12; k++)
                steep += slopes[Math.Clamp(y + ny * k, 0, vy - 1) * vx + Math.Clamp(x + nx * k, 0, vx - 1)];
            _mount[i] = steep / 12f;
        }

        // A lake level found only inside the edge is no sea, and neither is a river or pond touching a few edge vertices:
        // a sea at its level would flood every low valley of the outskirts (flat water slabs all around the map).
        if (_wet.Count(w => w > 0) < Math.Max(_p * MinSeaShare, 8))
            SeaLevel = null;

        _hCum = Cumulative(_h);
        _wetCum = Cumulative(_wet);
        _levelCum = Cumulative(_level);
        _depthCum = Cumulative(_depth);
        _trendCum = Cumulative(_trend);
        _mountCum = Cumulative(_mount);
        _typeCum = new double[8][];
        for (var t = 0; t < 8; t++)
        {
            var type = t;
            _typeCum[t] = Cumulative(_types.Select(v => v == type ? 1f : 0f).ToArray());
        }

        var range = _hMax - _hMin;
        _ampLow = Math.Clamp(0.6f + 0.25f * _hSd, 0.8f, 5f);
        _ampHigh = Math.Clamp(3f + 1.1f * _hSd + 0.15f * range, 6f, 30f);
        _rimHeight = Math.Clamp(70f + 1.5f * range, 80f, 200f);
    }

    /// <summary>One line for the log: edge, sea and relief statistics and the learned type classes.</summary>
    public string Describe() =>
        $"edge {_h.Min():0.#}-{_h.Max():0.#} (map {_hMin:0.#}-{_hMax:0.#}, sd {_hSd:0.##}), sea edge {_wet.Count(w => w > 0)}/{_p}, " +
        $"relief {_ampLow:0.#}-{_ampHigh:0.#}, rim {_rimHeight:0}, types " +
        string.Join(" ", _classes.Select(c => $"{c.Type}:h{c.MuH:0.#}/s{c.MuS:0.##}"));

    /// <summary>
    /// Ground height at a Godot X/Z position: generated outside the map (on the edge: the edge's own height), the map's
    /// own (bilinear) inside it, so normals taken across the edge see the real slope on both sides.
    /// </summary>
    public float HeightAt(float x, float z) =>
        x > 0 && z > 0 && x < Width && z < Height ? MapHeight(x, z) : Outside(x, z).Ground;

    /// <summary>
    /// Surface of the water beyond the edge at a Godot X/Z position (outside the map or on its edge): the levels of the
    /// nearby wet edge vertices (blurred like the heights), so a sea or lake meets the map's water at its own level on
    /// the edge; null without any. Over land it lies under the ground (see <see cref="Outside"/>).
    /// </summary>
    public float? WaterSurfaceAt(float x, float z) => SeaLevel == null ? null : Outside(x, z).Water;

    /// <summary>
    /// The generated ground and water surface at a position outside the map. The edge profile continues outward (blurred
    /// more the further out) with its trend, blending into hills, ridges and the far mountain ring; beyond wet edges the
    /// sea goes on with a noisy coast. The water is one flat level over the sea and over the bays and lakes further out.
    /// Next to dry edges, where the land is not lifted above it yet (often below the level of a sea elsewhere on the
    /// edge), it stays under the ground instead of flooding the strip along the map: that follows the noisy coast, not
    /// lines across the edge, and never leaves dry sea bed beside the water.
    /// </summary>
    private (float Ground, float Water) Outside(float x, float z)
    {
        var (ex, ez) = EdgePoint(x, z);
        float ox = x - ex, oz = z - ez;
        var d = MathF.Sqrt(ox * ox + oz * oz);
        var u = U(ex, ez);
        var r = d * 0.6f;
        var baseHeight = Average(_hCum, _h, u, r);
        var land = baseHeight;
        if (d > 0)
        {
            var w = Smooth(0, 48, d);
            var trend = Average(_trendCum, _trend, u, MathF.Max(r, 4));
            var continued = trend * 10f * (1 - MathF.Exp(-d / 10f));
            var mount = Smooth(0.08f, 0.5f, Average(_mountCum, _mount, u, MathF.Max(r, 16)));
            var amp = Lerp(_ampLow, _ampHigh, mount);
            var hills = (Fbm(x / 56f, z / 56f, 5, _seed) - 0.5f) * 2f * amp;
            var ridges = Ridged(x / 110f, z / 110f, 4, _seed + 1) * amp * (0.25f + 1.5f * mount);
            var rim = Smooth(700, 3000, d) * _rimHeight * (0.4f + 0.6f * Ridged(x / 420f, z / 420f, 3, _seed + 2));
            land += continued + w * (hills + ridges) + rim;
        }

        if (SeaLevel == null)
            return (land, 0f);
        var sea = WaterLevel(u, r);
        var wet = Average(_wetCum, _wet, u, r);
        // The coast leaves the edge where the wet edge ends, then wanders (soon, so a bay beyond a pond at the edge is not a
        // rectangle).
        var coastNoise = (Fbm(x / 38f, z / 38f, 4, _seed + 3) - 0.5f) * 1.1f * Smooth(0, 12, d);
        var seaMask = Math.Clamp(wet + coastNoise, 0, 1) * (1 - 0.9f * Smooth(1400, 3200, d));
        var coast = Smooth(0.42f, 0.58f, seaMask);
        // The sea bed goes from the edge's height to the depth; a dry bank at the edge (above the water) drops under it
        // within two cells, so it does not go on as a strip of sand or shallows along the map. Only where the sea is.
        var seaHeight = 0f;
        if (coast > 0)
        {
            var depth = SeaDepth(x, z, d, u, r, wet);
            seaHeight = Lerp(baseHeight, sea - depth, Smooth(0, 8, d));
            seaHeight = Lerp(seaHeight, MathF.Min(seaHeight, Lerp(baseHeight, sea - depth, Smooth(0, 2.5f, d))), Smooth(sea - 0.5f, sea + 0.5f, baseHeight));
        }
        // Next to dry edges the land rises above the water; further out low ground floods into bays and lakes.
        land = Lerp(land, MathF.Max(land, sea + 0.3f + Smooth(0, 30, d) * 0.4f), Smooth(0, 10, d) * (1 - Smooth(16, 48, d)));
        var under = (1 - coast) * MathF.Max(sea + 0.6f - land, 0) * (1 - Smooth(10, 16, d));
        return (Lerp(land, seaHeight, coast), sea - under);
    }

    /// <summary>
    /// Depth of the sea bed below the surface <paramref name="d"/> cells beyond the edge (<paramref name="wet"/> is the
    /// edge's wet share around <paramref name="u"/>). The map's own bed depth at the edge (blurred along it, more than the
    /// heights) continues for a while, so the sea beyond looks like the sea inside: a fixed depth there drew the
    /// playable square at far zoom as a lighter rectangle over a shallow sea (Ice-Lands) and a darker one over a deep sea
    /// (Summer Bay's south). Then the bed falls away gradually to the open sea's depth, starting at a ragged distance
    /// (about 15 to 55 cells out) and over about 60 cells, with low shoals and hollows on the way.
    /// </summary>
    private float SeaDepth(float x, float z, float d, float u, float r, float wet)
    {
        // Blurred along the edge faster than the heights: the depth changes from vertex to vertex where land reaches the
        // edge, and followed straight out it drew light and dark stripes across the shelf.
        var blur = 3f + 1.2f * d;
        var wetNear = Average(_wetCum, _wet, u, blur);
        var near = wetNear > 0.02f ? Average(_depthCum, _depth, u, blur) / wetNear : wet > 0.02f ? Average(_depthCum, _depth, u, r) / wet : DefaultDepth;
        var open = MathF.Max(1.2f + MathF.Min(d * 0.03f, 5f) + Fbm(x / 70f, z / 70f, 3, _seed + 4) * 1.5f, near + 0.5f);
        // In a turned frame, so the value noise's lattice does not line up with the edges.
        float tx = x * 0.8f - z * 0.6f, tz = x * 0.6f + z * 0.8f;
        // Where the shelf ends: a broad and a finer noise, so its outline wanders like a natural shelf, not a frame.
        var onset = 4f + 56f * Fbm(tx / 70f, tz / 70f, 3, _seed + 10) + 26f * (Fbm(tx / 21f, tz / 21f, 2, _seed + 12) - 0.5f);
        var deepen = Smooth(onset, onset + 60f, d);
        var shoals = (Fbm(tx / 24f, tz / 24f, 3, _seed + 11) - 0.5f) * 0.6f * MathF.Min(near, 1.5f) * Smooth(6, 24, d);
        return MathF.Max(Lerp(near, open, deepen) + shoals, 0.25f);
    }

    /// <summary>The map's height at a position inside it, bilinear between its vertices as drawn (<see cref="VisualHeight"/>).</summary>
    private float MapHeight(float x, float z)
    {
        int ix = Math.Min((int)x, Width - 1), iz = Math.Min((int)z, Height - 1);
        float fx = x - ix, fz = z - iz;
        var top = Lerp(VisualHeight(ix, iz), VisualHeight(ix + 1, iz), fx);
        var bottom = Lerp(VisualHeight(ix, iz + 1), VisualHeight(ix + 1, iz + 1), fx);
        return Lerp(top, bottom, fz);
    }

    /// <summary>
    /// Height of a map vertex as drawn with the outskirts. The last <see cref="BorderRows"/> rows along each edge
    /// continue the slope of the rows inside them (the mean over four rows, at most 1.5 per row) instead of their own
    /// heights: many levels let them fall away by a few units (a bevel that drew the map's outline as a line) or raise
    /// them into a narrow dry bank between the sea inside and the sea beyond (a straight strip of sand). The terrain
    /// shader shows the tiles of the border rows mirrored from inside too (<c>seam_rows</c>, <see cref="TileRows"/>). Presentation only: the simulation
    /// keeps the level's heights, so the drawn rows stay on the simulation's side of the waterline (<see cref="Shoreline"/>).
    /// </summary>
    public float VisualHeight(int x, int y)
    {
        int kx = Math.Min(x, Width - x), ky = Math.Min(y, Height - y);
        return kx < BorderRows || ky < BorderRows ? Shoreline(x, y, ContinuedHeight(x, y)) : _grid.HeightAt(x, y);
    }

    /// <summary>
    /// Keeps a drawn border vertex on the simulation's side of the waterline: ground that is dry in the simulation
    /// (units drive there) is drawn no lower than just above the water next to it, never higher than it really is, and
    /// wet ground no higher than just below its own level. Summer Bay's south-west bank, 2–3 units above the bay,
    /// becomes a low sandbar instead of a strip of sea that tanks appear to wade through.
    /// </summary>
    private float Shoreline(int x, int y, float drawn)
    {
        const float Margin = 0.3f;
        var real = _grid.HeightAt(x, y);
        var own = _grid.WaterAt(x, y);
        if (own > real)
            return MathF.Min(drawn, own - Margin);

        var near = 0f;
        for (var dy = -BorderRows; dy <= BorderRows; dy++)
        {
            for (var dx = -BorderRows; dx <= BorderRows; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if (nx >= 0 && ny >= 0 && nx < _grid.VerticesX && ny < _grid.VerticesY)
                    near = MathF.Max(near, _grid.WaterAt(nx, ny));
            }
        }

        return near > 0 ? MathF.Max(drawn, MathF.Min(real, near + Margin)) : drawn;
    }

    /// <summary>The border rows' heights continued from the rows inside them (see <see cref="VisualHeight"/>).</summary>
    private float ContinuedHeight(int x, int y)
    {
        int kx = Math.Min(x, Width - x), ky = Math.Min(y, Height - y);
        if (kx < BorderRows)
        {
            int dir = x < Width / 2 ? 1 : -1, x2 = dir > 0 ? BorderRows : Width - BorderRows;
            var start = VisualHeight(x2, y);
            var slope = Math.Clamp((start - VisualHeight(x2 + 4 * dir, y)) / 4f, -1.5f, 1.5f);
            return start + slope * (BorderRows - kx);
        }

        if (ky < BorderRows)
        {
            int dir = y < Height / 2 ? 1 : -1, y2 = dir > 0 ? BorderRows : Height - BorderRows;
            var start = _grid.HeightAt(x, y2);
            var slope = Math.Clamp((start - _grid.HeightAt(x, y2 + 4 * dir)) / 4f, -1.5f, 1.5f);
            return start + slope * (BorderRows - ky);
        }

        return _grid.HeightAt(x, y);
    }

    /// <summary>
    /// Water level the outskirts' sea continues at, for a map vertex within <see cref="SeamBand"/> rows of the edge: the
    /// level of the nearest edge vertex if the sea goes on beyond it, else null. The map's water then reaches the edge
    /// (its last rows often have no level of their own and would fade out) and meets the sea there without a seam.
    /// </summary>
    public float? EdgeWaterLevel(int x, int y)
    {
        if (SeaLevel == null || Math.Min(Math.Min(x, Width - x), Math.Min(y, Height - y)) >= SeamBand)
            return null;
        var (ex, ez) = EdgePoint(x, y);
        var i = (int)MathF.Round(U(ex, ez)) % _p;
        return _wet[i] > 0 ? _level[i] : null;
    }

    /// <summary>Number of vertices on the edge loop (see <see cref="EdgeVertex"/>).</summary>
    public int Perimeter => _p;

    /// <summary>
    /// Vertex <paramref name="i"/> of the edge loop, clockwise from the top-left corner: (i, 0) along the north edge, then
    /// the east, south and west edges (the loop position of a point on the border is the distance along it from there).
    /// </summary>
    public (int X, int Y) EdgeVertex(int i) => PerimeterVertex((i % _p + _p) % _p);

    /// <summary>
    /// Water surface at edge vertex <paramref name="i"/> as drawn (the map's own water or the level the sea continues at),
    /// or null where the edge is dry.
    /// </summary>
    public float? EdgeWater(int i)
    {
        var (x, y) = EdgeVertex(i);
        var level = MathF.Max(_grid.WaterAt(x, y), EdgeWaterLevel(x, y) ?? 0f);
        return level > VisualHeight(x, y) ? level : null;
    }

    /// <summary>Wet-weighted mean water level of the edge around u (widening the window where the edge is dry).</summary>
    private float WaterLevel(float u, float r)
    {
        for (var attempt = 0; attempt < 5; attempt++, r = r * 4f + 16f)
        {
            var wet = Average(_wetCum, _wet, u, r);
            if (wet > 0.02f)
                return Average(_levelCum, _level, u, r) / wet;
        }

        return SeaLevel ?? 0f;
    }

    /// <summary>
    /// Ground slope (height change per cell along X and Z) for the normal of a vertex at a Godot X/Z position, from
    /// central differences <paramref name="step"/> apart. The map's edge rows and the outskirts both use it, so the
    /// vertices they share get one normal. Within <see cref="SeamBand"/> cells of an edge the slope across it runs
    /// smoothly from the map's (that far inside) to the outskirts' (that far out): the last rows of many levels fall away
    /// to the edge by a few units, or end in a narrow bank, which lit as it is drew the map's outline as a thin dark (or
    /// bright) line. Only the shading changes; the geometry stays as it is.
    /// </summary>
    public (float X, float Z) SlopeAt(float x, float z, float step)
    {
        float SlopeX(float px, float s) => (HeightAt(px + s, z) - HeightAt(px - s, z)) / (2 * s);
        float SlopeZ(float pz, float s) => (HeightAt(x, pz + s) - HeightAt(x, pz - s)) / (2 * s);
        var sx = AcrossSeam(SlopeX(x, step), x, z, Width, Height, SlopeX);
        var sz = AcrossSeam(SlopeZ(z, step), z, x, Height, Width, SlopeZ);
        return (sx, sz);
    }

    /// <summary>Whether a position lies in the band around the edges where <see cref="SlopeAt"/> smooths the slope.</summary>
    public bool InSeamBand(float x, float z)
    {
        bool Near(float a, float size) => MathF.Min(MathF.Abs(a), MathF.Abs(a - size)) < SeamBand;
        return (Near(x, Width) && z > -SeamBand && z < Height + SeamBand) || (Near(z, Height) && x > -SeamBand && x < Width + SeamBand);
    }

    /// <summary>
    /// The slope across the nearer of the two edges perpendicular to axis a (at 0 and <paramref name="size"/>): within
    /// the seam band, interpolated between the slopes the band's width inside and outside, fading out beyond the ends of
    /// the edge (b outside 0..<paramref name="along"/>).
    /// </summary>
    private static float AcrossSeam(float own, float a, float b, float size, float along, Func<float, float, float> slope)
    {
        var edge = a < size / 2 ? 0f : size;
        var inward = edge == 0 ? 1f : -1f;
        var k = (a - edge) * inward;
        var weight = 1 - Smooth(0, SeamBand, MathF.Max(MathF.Max(-b, b - along), 0));
        if (MathF.Abs(k) >= SeamBand || weight <= 0)
            return own;
        var inside = slope(edge + inward * SeamBand, 1);
        var outside = slope(edge - inward * SeamBand, 1);
        return Lerp(own, Lerp(outside, inside, (k + SeamBand) / (2f * SeamBand)), weight);
    }

    /// <summary>
    /// Terrain type (0..7) of generated ground at a position with the given height and slope: near the edge mostly
    /// the edge's own types in meandering regions, otherwise the type whose ground on the level is most like it.
    /// </summary>
    public int TypeAt(float x, float z, float height, float slope)
    {
        // Inside the map (type map texels next to the edge): the map's own type there.
        if (x > 0 && z > 0 && x < Width && z < Height)
            return _vertexTypes[(int)MathF.Round(z) * (Width + 1) + (int)MathF.Round(x)];
        float ex = Math.Clamp(x, 0, Width), ez = Math.Clamp(z, 0, Height);
        float ox = x - ex, oz = z - ez;
        var d = MathF.Sqrt(ox * ox + oz * oz);
        // Noise in a turned frame: value noise lines up with its lattice, which would show as straight type borders.
        float tx = x * 0.8f - z * 0.6f, tz = x * 0.6f + z * 0.8f;
        var u = U(ex, ez) + (Fbm(tx / 26f, tz / 26f, 2, _seed + 5) - 0.5f) * 2f * MathF.Min(d, 40f)
                + (Fbm(tx / 8f, tz / 8f, 2, _seed + 9) - 0.5f) * 3f * MathF.Min(d, 12f);
        // Near the edge one of the edge's types gets a bonus: picked by patchy noise in proportion to the types' shares
        // in a window along the edge that widens outwards, so the land beyond is as mottled as the map's border (a
        // single edge vertex's type would be drawn straight out into stripes).
        var window = 2f + d * 0.6f;
        var pick = Smooth(0.3f, 0.7f, Fbm(tx / 22f, tz / 22f, 3, _seed + 8));
        var edge = -1;
        for (var t = 0; t < 8 && edge < 0; t++)
        {
            pick -= Average(_typeCum[t], [], u, window);
            if (pick <= 0f)
                edge = t;
        }

        var edgeBonus = 8f * MathF.Exp(-d / 18f);
        var h = Math.Clamp(height, _hMin - 2f, _hMax + 4f) + (Fbm(tx / 30f, tz / 30f, 3, _seed + 6) - 0.5f) * 1.2f * MathF.Max(_hSd, 1f);
        var s = Math.Clamp(slope, 0, _sMax * 1.2f) + (Fbm(tx / 18f, tz / 18f, 2, _seed + 7) - 0.5f) * 0.8f * MathF.Max(_sSd, 0.05f);
        var best = CommonType;
        var bestScore = float.MinValue;
        foreach (var c in _classes)
        {
            float dh = (h - c.MuH) / c.SdH, ds = (s - c.MuS) / c.SdS;
            var score = c.Prior - 0.5f * (dh * dh + ds * ds) + (c.Type == edge ? edgeBonus : 0f);
            if (score > bestScore)
            {
                bestScore = score;
                best = c.Type;
            }
        }

        return best;
    }

    /// <summary>A stable 32-bit seed from a level id (FNV-1a; string.GetHashCode differs between runs).</summary>
    public static uint Seed(string text)
    {
        var hash = 2166136261u;
        foreach (var ch in text.ToUpperInvariant())
        {
            hash ^= ch;
            hash *= 16777619u;
        }

        return hash;
    }

    // ---- the edge loop

    private (int X, int Y) PerimeterVertex(int i)
    {
        if (i < Width)
            return (i, 0);
        i -= Width;
        if (i < Height)
            return (Width, i);
        i -= Height;
        if (i < Width)
            return (Width - i, Height);
        i -= Width;
        return (0, Height - i);
    }

    private (int X, int Y) InwardNormal(int i) =>
        i < Width ? (0, 1) : i < Width + Height ? (-1, 0) : i < 2 * Width + Height ? (0, -1) : (1, 0);

    /// <summary>The nearest point on the map border: outside the map the clamped position, inside it the closest edge.</summary>
    private (float X, float Z) EdgePoint(float x, float z)
    {
        float ex = Math.Clamp(x, 0, Width), ez = Math.Clamp(z, 0, Height);
        if (ex != x || ez != z)
            return (ex, ez);
        var west = x;
        var east = Width - x;
        var north = z;
        var south = Height - z;
        var nearest = MathF.Min(MathF.Min(west, east), MathF.Min(north, south));
        return nearest == north ? (x, 0) : nearest == south ? (x, Height) : nearest == west ? (0, z) : (Width, z);
    }

    /// <summary>Position along the edge loop of a point on the map border (continuous, wraps at the top-left corner).</summary>
    private float U(float ex, float ez)
    {
        if (ez <= 0)
            return ex;
        if (ex >= Width)
            return Width + ez;
        if (ez >= Height)
            return Width + Height + (Width - ex);
        return 2 * Width + Height + (Height - ez);
    }

    private static double[] Cumulative(float[] values)
    {
        var cum = new double[values.Length + 1];
        for (var i = 0; i < values.Length; i++)
            cum[i + 1] = cum[i] + values[i];
        return cum;
    }

    /// <summary>Integral of the profile (sample i covers [i - 0.5, i + 0.5)) from -0.5 to <paramref name="x"/>, over the loop.</summary>
    private double Integral(double[] cum, float x)
    {
        var y = x + 0.5;
        var wraps = Math.Floor(y / _p);
        var rest = y - wraps * _p;
        var i = (int)rest;
        var frac = rest - i;
        if (i >= _p)
        {
            i = _p - 1;
            frac = 1;
        }

        return wraps * cum[_p] + cum[i] + frac * (cum[i + 1] - cum[i]);
    }

    /// <summary>Mean of the edge profile over [u - r, u + r] (exactly the linear profile at r = 0).</summary>
    private float Average(double[] cum, float[] raw, float u, float r)
    {
        r = MathF.Min(r, _p / 2f);
        if (r < 0.5f)
        {
            var wrapped = u - MathF.Floor(u / _p) * _p;
            var i = Math.Min((int)wrapped, _p - 1);
            var exact = Lerp(raw[i], raw[(i + 1) % _p], wrapped - i);
            if (r <= 0)
                return exact;
            var box = (float)(Integral(cum, u + 0.5f) - Integral(cum, u - 0.5f));
            return Lerp(exact, box, r * 2);
        }

        return (float)((Integral(cum, u + r) - Integral(cum, u - r)) / (2 * r));
    }

    // ---- noise

    internal static float Hash(int x, int y, uint salt)
    {
        unchecked
        {
            var h = (uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ salt * 0xcb1ab31fu;
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }

    internal static float Noise(float x, float y, uint salt)
    {
        var fx = MathF.Floor(x);
        var fy = MathF.Floor(y);
        int ix = (int)fx, iy = (int)fy;
        float tx = x - fx, ty = y - fy;
        tx = tx * tx * (3 - 2 * tx);
        ty = ty * ty * (3 - 2 * ty);
        var a = Lerp(Hash(ix, iy, salt), Hash(ix + 1, iy, salt), tx);
        var b = Lerp(Hash(ix, iy + 1, salt), Hash(ix + 1, iy + 1, salt), tx);
        return Lerp(a, b, ty);
    }

    /// <summary>Fractal value noise, 0..1.</summary>
    private static float Fbm(float x, float y, int octaves, uint salt)
    {
        float sum = 0, amp = 0.5f, total = 0;
        for (var o = 0; o < octaves; o++)
        {
            sum += Noise(x, y, salt + (uint)o * 101u) * amp;
            total += amp;
            // Rotate a little between octaves so the lattice does not line up.
            (x, y) = (x * 1.6f - y * 1.2f + 17.3f, x * 1.2f + y * 1.6f - 9.1f);
            amp *= 0.5f;
        }

        return sum / total;
    }

    /// <summary>Ridged fractal noise, 0..1: sharp crests along the noise's mid-line, like mountain ranges.</summary>
    private static float Ridged(float x, float y, int octaves, uint salt)
    {
        float sum = 0, amp = 0.5f, total = 0, weight = 1;
        for (var o = 0; o < octaves; o++)
        {
            var n = 1 - MathF.Abs(Noise(x, y, salt + (uint)o * 131u) * 2 - 1);
            n *= n * weight;
            weight = Math.Clamp(n * 1.5f, 0, 1);
            sum += n * amp;
            total += amp;
            (x, y) = (x * 1.7f - y * 1.1f + 5.7f, x * 1.1f + y * 1.7f + 3.3f);
            amp *= 0.5f;
        }

        return sum / total;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float Smooth(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
