namespace ChessAssistant.Core.Chess;

internal static class Tables
{
    private static readonly (int df, int dr)[] Dirs =
        { (0, 1), (0, -1), (1, 0), (-1, 0), (1, 1), (-1, 1), (1, -1), (-1, -1) };

    public static readonly int[][] Knight = new int[64][];
    public static readonly int[][] King = new int[64][];
    public static readonly int[][][] Rays = new int[64][][];
    public static readonly int[][][] PawnAttacks = { new int[64][], new int[64][] };

    public static readonly int[] CastleMask = new int[64];

    public static readonly ulong[,] ZPiece = new ulong[16, 64];
    public static readonly ulong[] ZCastle = new ulong[16];
    public static readonly ulong[] ZEp = new ulong[8];
    public static readonly ulong ZSide;

    static Tables()
    {
        for (int sq = 0; sq < 64; sq++)
        {
            int f = Square.File(sq), r = Square.Rank(sq);

            Knight[sq] = Targets(f, r, new[] { (1, 2), (2, 1), (2, -1), (1, -2), (-1, -2), (-2, -1), (-2, 1), (-1, 2) });
            King[sq] = Targets(f, r, new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) });

            Rays[sq] = new int[8][];
            for (int d = 0; d < 8; d++)
            {
                var list = new List<int>();
                int cf = f + Dirs[d].df, cr = r + Dirs[d].dr;
                while (cf is >= 0 and < 8 && cr is >= 0 and < 8)
                {
                    list.Add(Square.Make(cf, cr));
                    cf += Dirs[d].df; cr += Dirs[d].dr;
                }
                Rays[sq][d] = list.ToArray();
            }

            PawnAttacks[Piece.White][sq] = Targets(f, r, new[] { (-1, 1), (1, 1) });
            PawnAttacks[Piece.Black][sq] = Targets(f, r, new[] { (-1, -1), (1, -1) });

            CastleMask[sq] = 15;
        }

        CastleMask[0] = 15 & ~2;
        CastleMask[7] = 15 & ~1;
        CastleMask[4] = 15 & ~3;
        CastleMask[56] = 15 & ~8;
        CastleMask[63] = 15 & ~4;
        CastleMask[60] = 15 & ~12;

        ulong seed = 0x9E3779B97F4A7C15UL;
        for (int p = 0; p < 16; p++)
            for (int sq = 0; sq < 64; sq++)
                ZPiece[p, sq] = SplitMix(ref seed);
        for (int i = 0; i < 16; i++) ZCastle[i] = SplitMix(ref seed);
        for (int i = 0; i < 8; i++) ZEp[i] = SplitMix(ref seed);
        ZSide = SplitMix(ref seed);
    }

    private static int[] Targets(int f, int r, (int df, int dr)[] deltas)
    {
        var list = new List<int>();
        foreach (var (df, dr) in deltas)
        {
            int nf = f + df, nr = r + dr;
            if (nf is >= 0 and < 8 && nr is >= 0 and < 8) list.Add(Square.Make(nf, nr));
        }
        return list.ToArray();
    }

    private static ulong SplitMix(ref ulong state)
    {
        ulong z = state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
