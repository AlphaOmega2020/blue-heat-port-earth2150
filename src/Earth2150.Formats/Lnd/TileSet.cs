using Earth2150.Formats.Wd;

namespace Earth2150.Formats.Lnd;

/// <summary>
/// Tile corner table of a terrain set (Terrains\TERENn.dat) and the auto-tiler that picks a tile and orientation for
/// every quad from its four corner terrain types (docs/formats/LND.md §3-4).
/// Corner order is cyclic in both spaces: 0 = bottom-left, 1 = bottom-right, 2 = top-right, 3 = top-left.
/// </summary>
public sealed class TileSet
{
    public const int CodedTiles = 492;

    private readonly Dictionary<int, List<Candidate>> _table = new();
    private readonly List<(int Key, Candidate Candidate)> _all = [];

    /// <summary>One tile in one of the 8 square symmetries. Perm 0..3 = rotation r, 4..7 = reflection (r - k).</summary>
    public readonly record struct Candidate(int Tile, int Perm, bool Decorated);

    public int Index { get; }
    public ushort[] Codes { get; }

    private TileSet(int index, ushort[] codes)
    {
        Index = index;
        Codes = codes;
        for (var t = 0; t < codes.Length; t++)
        {
            var c = Corners(codes[t]);
            var decorated = (codes[t] & 0x1000) != 0;
            for (var perm = 0; perm < 8; perm++)
            {
                var key = Key(c[Map(perm, 0)], c[Map(perm, 1)], c[Map(perm, 2)], c[Map(perm, 3)]);
                var candidate = new Candidate(t, perm, decorated);
                if (!_table.TryGetValue(key, out var list))
                    _table[key] = list = [];
                list.Add(candidate);
                _all.Add((key, candidate));
            }
        }
    }

    /// <summary>Loads Terrains\TEREN{index+1}.dat (its 'TD' magic lives in the WD item's resource type).</summary>
    public static TileSet Load(GameFileSystem fs, int index)
    {
        var data = fs.Read($"Terrains\\TEREN{index + 1}.dat");
        var codes = new ushort[CodedTiles];
        Buffer.BlockCopy(data, 1, codes, 0, CodedTiles * 2);
        return new TileSet(index, codes);
    }

    /// <summary>Tile corner permutation: the tile corner placed on quad corner <paramref name="k"/>.</summary>
    public static int Map(int perm, int k) => perm < 4 ? (k + perm) & 3 : (perm - 4 - k) & 3;

    /// <summary>
    /// Orientation bits for the terrain shader (bits 0-1 quarter turns of uv → (1-v, u), bit 2 mirror U applied first)
    /// that realise a permutation: rotation r = (4-r) turns; reflection r = mirror U + (1-r) turns.
    /// </summary>
    public static byte ShaderOrientation(int perm) =>
        perm < 4 ? (byte)((4 - perm) & 3) : (byte)(4 | ((1 - (perm - 4)) & 3));

    /// <summary>
    /// Picks the tile for a quad with corner types (bottom-left, bottom-right, top-right, top-left).
    /// Prefers decorated variants when requested; falls back to the best partial match for impossible combinations.
    /// </summary>
    public Candidate Pick(int bl, int br, int tr, int tl, bool decorated, int seed)
    {
        if (_table.TryGetValue(Key(bl, br, tr, tl), out var candidates))
        {
            var pool = candidates.Where(c => c.Decorated == decorated).ToList();
            if (pool.Count == 0)
                pool = candidates.Where(c => !c.Decorated).ToList();
            if (pool.Count == 0)
                pool = candidates;
            return pool[(int)((uint)seed % (uint)pool.Count)];
        }

        // Diagonal or four-type combinations have no tile: use the oriented plain tile matching most corners.
        var wanted = new[] { bl, br, tr, tl };
        var best = _all[0].Candidate;
        var bestScore = -1;
        foreach (var (key, candidate) in _all)
        {
            if (candidate.Decorated)
                continue;
            var score = 0;
            for (var k = 0; k < 4; k++)
                score += ((key >> (3 * k)) & 7) == wanted[k] ? 1 : 0;
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        return best;
    }

    private static int[] Corners(ushort code) => [code & 7, (code >> 3) & 7, (code >> 6) & 7, (code >> 9) & 7];

    private static int Key(int c0, int c1, int c2, int c3) => c0 | (c1 << 3) | (c2 << 6) | (c3 << 9);
}
