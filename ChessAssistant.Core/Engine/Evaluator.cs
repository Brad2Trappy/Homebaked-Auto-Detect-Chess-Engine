using ChessAssistant.Core.Chess;

namespace ChessAssistant.Core.Engine;

public static class Evaluator
{
    private static readonly int[] MgValue = { 0, 100, 320, 330, 500, 950, 0 };
    private static readonly int[] EgValue = { 0, 120, 300, 320, 530, 950, 0 };
    private static readonly int[] PhaseWeight = { 0, 0, 1, 1, 2, 4, 0 };

    private static readonly int[] PawnTable =
    {
         0,  0,  0,  0,  0,  0,  0,  0,
        50, 50, 50, 50, 50, 50, 50, 50,
        10, 10, 20, 30, 30, 20, 10, 10,
         5,  5, 10, 25, 25, 10,  5,  5,
         0,  0,  0, 20, 20,  0,  0,  0,
         5, -5,-10,  0,  0,-10, -5,  5,
         5, 10, 10,-20,-20, 10, 10,  5,
         0,  0,  0,  0,  0,  0,  0,  0,
    };
    private static readonly int[] PawnEgTable =
    {
         0,  0,  0,  0,  0,  0,  0,  0,
        70, 70, 70, 70, 70, 70, 70, 70,
        40, 40, 40, 40, 40, 40, 40, 40,
        20, 20, 20, 20, 20, 20, 20, 20,
        10, 10, 10, 10, 10, 10, 10, 10,
         5,  5,  5,  5,  5,  5,  5,  5,
         0,  0,  0,  0,  0,  0,  0,  0,
         0,  0,  0,  0,  0,  0,  0,  0,
    };
    private static readonly int[] KnightTable =
    {
        -50,-40,-30,-30,-30,-30,-40,-50,
        -40,-20,  0,  0,  0,  0,-20,-40,
        -30,  0, 10, 15, 15, 10,  0,-30,
        -30,  5, 15, 20, 20, 15,  5,-30,
        -30,  0, 15, 20, 20, 15,  0,-30,
        -30,  5, 10, 15, 15, 10,  5,-30,
        -40,-20,  0,  5,  5,  0,-20,-40,
        -50,-40,-30,-30,-30,-30,-40,-50,
    };
    private static readonly int[] BishopTable =
    {
        -20,-10,-10,-10,-10,-10,-10,-20,
        -10,  0,  0,  0,  0,  0,  0,-10,
        -10,  0,  5, 10, 10,  5,  0,-10,
        -10,  5,  5, 10, 10,  5,  5,-10,
        -10,  0, 10, 10, 10, 10,  0,-10,
        -10, 10, 10, 10, 10, 10, 10,-10,
        -10,  5,  0,  0,  0,  0,  5,-10,
        -20,-10,-10,-10,-10,-10,-10,-20,
    };
    private static readonly int[] RookTable =
    {
          0,  0,  0,  0,  0,  0,  0,  0,
          5, 10, 10, 10, 10, 10, 10,  5,
         -5,  0,  0,  0,  0,  0,  0, -5,
         -5,  0,  0,  0,  0,  0,  0, -5,
         -5,  0,  0,  0,  0,  0,  0, -5,
         -5,  0,  0,  0,  0,  0,  0, -5,
         -5,  0,  0,  0,  0,  0,  0, -5,
          0,  0,  0,  5,  5,  0,  0,  0,
    };
    private static readonly int[] QueenTable =
    {
        -20,-10,-10, -5, -5,-10,-10,-20,
        -10,  0,  0,  0,  0,  0,  0,-10,
        -10,  0,  5,  5,  5,  5,  0,-10,
         -5,  0,  5,  5,  5,  5,  0, -5,
          0,  0,  5,  5,  5,  5,  0, -5,
        -10,  5,  5,  5,  5,  5,  0,-10,
        -10,  0,  5,  0,  0,  0,  0,-10,
        -20,-10,-10, -5, -5,-10,-10,-20,
    };
    private static readonly int[] KingMgTable =
    {
        -30,-40,-40,-50,-50,-40,-40,-30,
        -30,-40,-40,-50,-50,-40,-40,-30,
        -30,-40,-40,-50,-50,-40,-40,-30,
        -30,-40,-40,-50,-50,-40,-40,-30,
        -20,-30,-30,-40,-40,-30,-30,-20,
        -10,-20,-20,-20,-20,-20,-20,-10,
         20, 20,  0,  0,  0,  0, 20, 20,
         20, 30, 10,  0,  0, 10, 30, 20,
    };
    private static readonly int[] KingEgTable =
    {
        -50,-40,-30,-20,-20,-30,-40,-50,
        -30,-20,-10,  0,  0,-10,-20,-30,
        -30,-10, 20, 30, 30, 20,-10,-30,
        -30,-10, 30, 40, 40, 30,-10,-30,
        -30,-10, 30, 40, 40, 30,-10,-30,
        -30,-10, 20, 30, 30, 20,-10,-30,
        -30,-30,  0,  0,  0,  0,-30,-30,
        -50,-30,-30,-30,-30,-30,-30,-50,
    };

    private static readonly int[] PassedMg = { 0, 5, 10, 15, 25, 40, 60, 0 };
    private static readonly int[] PassedEg = { 0, 10, 15, 25, 45, 75, 110, 0 };

    private static int TableIndex(int sq, int color) =>
        color == Piece.White ? (7 - Square.Rank(sq)) * 8 + Square.File(sq) : sq;

    public static int Evaluate(Position pos)
    {
        var b = pos.Board;
        Span<int> mg = stackalloc int[2];
        Span<int> eg = stackalloc int[2];
        Span<int> pawnCount = stackalloc int[16];
        Span<int> mostAdvBlack = stackalloc int[8];
        Span<int> leastAdvWhite = stackalloc int[8];
        Span<int> bishops = stackalloc int[2];
        Span<int> material = stackalloc int[2];
        Span<int> pawns = stackalloc int[2];
        int phase = 0;

        for (int f = 0; f < 8; f++) { mostAdvBlack[f] = -1; leastAdvWhite[f] = 8; }

        for (int sq = 0; sq < 64; sq++)
        {
            int p = b[sq];
            if (Piece.Type(p) != Piece.Pawn) continue;
            int c = Piece.Color(p), f = Square.File(sq), r = Square.Rank(sq);
            pawnCount[c * 8 + f]++;
            pawns[c]++;
            if (c == Piece.White) leastAdvWhite[f] = Math.Min(leastAdvWhite[f], r);
            else mostAdvBlack[f] = Math.Max(mostAdvBlack[f], r);
        }

        for (int sq = 0; sq < 64; sq++)
        {
            int p = b[sq];
            if (p == 0) continue;
            int type = Piece.Type(p), c = Piece.Color(p), them = c ^ 1;
            int ti = TableIndex(sq, c);
            int f = Square.File(sq), r = Square.Rank(sq);
            int relRank = c == Piece.White ? r : 7 - r;

            mg[c] += MgValue[type];
            eg[c] += EgValue[type];
            phase += PhaseWeight[type];
            if (type != Piece.Pawn && type != Piece.King) material[c] += MgValue[type];

            switch (type)
            {
                case Piece.Pawn:
                {
                    mg[c] += PawnTable[ti];
                    eg[c] += PawnEgTable[ti];

                    bool isolated = (f == 0 || pawnCount[c * 8 + f - 1] == 0) && (f == 7 || pawnCount[c * 8 + f + 1] == 0);
                    if (isolated) { mg[c] -= 10; eg[c] -= 15; }

                    bool passed = true;
                    for (int df = -1; df <= 1 && passed; df++)
                    {
                        int ff = f + df;
                        if (ff < 0 || ff > 7) continue;
                        if (c == Piece.White ? mostAdvBlack[ff] > r : leastAdvWhite[ff] < r) passed = false;
                    }
                    if (passed) { mg[c] += PassedMg[relRank]; eg[c] += PassedEg[relRank]; }
                    break;
                }
                case Piece.Knight:
                {
                    mg[c] += KnightTable[ti];
                    eg[c] += KnightTable[ti];
                    int mob = 0;
                    foreach (int t in Tables.Knight[sq])
                        if (!Piece.IsColor(b[t], c)) mob++;
                    mg[c] += 4 * (mob - 4); eg[c] += 4 * (mob - 4);
                    break;
                }
                case Piece.Bishop:
                {
                    bishops[c]++;
                    mg[c] += BishopTable[ti];
                    eg[c] += BishopTable[ti];
                    int mob = SliderMobility(b, sq, c, 4, 8);
                    mg[c] += 5 * (mob - 6); eg[c] += 5 * (mob - 6);
                    break;
                }
                case Piece.Rook:
                {
                    mg[c] += RookTable[ti];
                    eg[c] += RookTable[ti];
                    int mob = SliderMobility(b, sq, c, 0, 4);
                    mg[c] += 2 * (mob - 7); eg[c] += 4 * (mob - 7);
                    if (pawnCount[c * 8 + f] == 0)
                    {
                        if (pawnCount[them * 8 + f] == 0) { mg[c] += 20; eg[c] += 10; }
                        else { mg[c] += 10; eg[c] += 5; }
                    }
                    break;
                }
                case Piece.Queen:
                {
                    mg[c] += QueenTable[ti];
                    eg[c] += QueenTable[ti];
                    int mob = SliderMobility(b, sq, c, 0, 8);
                    mg[c] += 1 * (mob - 13); eg[c] += 2 * (mob - 13);
                    break;
                }
                case Piece.King:
                {
                    mg[c] += KingMgTable[ti];
                    eg[c] += KingEgTable[ti];
                    if (relRank <= 1)
                    {
                        int dir = c == Piece.White ? 8 : -8;
                        int pawn = Piece.Make(Piece.Pawn, c);
                        for (int df = -1; df <= 1; df++)
                        {
                            int ff = f + df;
                            if (ff < 0 || ff > 7) continue;
                            int s1 = sq + dir + df;
                            int s2 = s1 + dir;
                            if (s1 is >= 0 and < 64 && b[s1] == pawn) mg[c] += 12;
                            else if (s2 is >= 0 and < 64 && b[s2] == pawn) mg[c] += 6;
                            else mg[c] -= 8;
                        }
                    }
                    break;
                }
            }
        }

        for (int c = 0; c < 2; c++)
            for (int f = 0; f < 8; f++)
                if (pawnCount[c * 8 + f] > 1) { mg[c] -= 10 * (pawnCount[c * 8 + f] - 1); eg[c] -= 20 * (pawnCount[c * 8 + f] - 1); }

        for (int c = 0; c < 2; c++)
            if (bishops[c] >= 2) { mg[c] += 30; eg[c] += 50; }

        if (phase > 24) phase = 24;
        int mgScore = mg[0] - mg[1];
        int egScore = eg[0] - eg[1];

        int diff = (material[0] + pawns[0] * 100) - (material[1] + pawns[1] * 100);
        if (phase <= 8 && Math.Abs(diff) >= 400)
        {
            int winner = diff > 0 ? 0 : 1, loser = winner ^ 1;
            if (pawns[loser] == 0)
            {
                int lk = pos.KingSquare(loser), wk = pos.KingSquare(winner);
                int centerDist = Math.Max(3 - Square.File(lk), Square.File(lk) - 4) + Math.Max(3 - Square.Rank(lk), Square.Rank(lk) - 4);
                int kingDist = Math.Abs(Square.File(lk) - Square.File(wk)) + Math.Abs(Square.Rank(lk) - Square.Rank(wk));
                int bonus = 10 * centerDist + 4 * (14 - kingDist);
                egScore += winner == 0 ? bonus : -bonus;
            }
        }

        int score = (mgScore * phase + egScore * (24 - phase)) / 24;

        if (score > 0 && pawns[0] == 0 && material[0] - material[1] < 400) score /= 8;
        if (score < 0 && pawns[1] == 0 && material[1] - material[0] < 400) score /= 8;

        score += pos.SideToMove == Piece.White ? 10 : -10;
        return pos.SideToMove == Piece.White ? score : -score;
    }

    private static int SliderMobility(int[] b, int sq, int color, int dStart, int dEnd)
    {
        int mob = 0;
        var rays = Tables.Rays[sq];
        for (int d = dStart; d < dEnd; d++)
        {
            foreach (int t in rays[d])
            {
                int p = b[t];
                if (p == 0) { mob++; continue; }
                if (Piece.Color(p) != color) mob++;
                break;
            }
        }
        return mob;
    }
}
