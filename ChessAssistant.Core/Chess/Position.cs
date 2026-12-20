using System.Text;

namespace ChessAssistant.Core.Chess;

public sealed class Position
{
    public const string StartFen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";

    public const int CastleWK = 1, CastleWQ = 2, CastleBK = 4, CastleBQ = 8;

    public readonly int[] Board = new int[64];
    public int SideToMove;
    public int Castling;
    public int EpSquare = -1;
    public int HalfMoveClock;
    public int FullMoveNumber = 1;
    public ulong Hash;

    private readonly int[] _kingSq = { -1, -1 };

    private struct Undo
    {
        public Move Move;
        public int Captured;
        public int Castling;
        public int Ep;
        public int HalfMove;
        public ulong Hash;
    }

    private Undo[] _undo = new Undo[256];
    private int _ply;

    public int Ply => _ply;

    public int KingSquare(int color) => _kingSq[color];

    public static Position Start() => FromFen(StartFen);

    public static Position FromFen(string fen)
    {
        var p = new Position();
        var parts = fen.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 1) throw new FormatException("Empty FEN");

        var rows = parts[0].Split('/');
        if (rows.Length != 8) throw new FormatException("FEN must have 8 ranks");

        for (int i = 0; i < 8; i++)
        {
            int rank = 7 - i, file = 0;
            foreach (char ch in rows[i])
            {
                if (char.IsDigit(ch)) { file += ch - '0'; continue; }
                int piece = Piece.FromFenChar(ch);
                if (piece == 0 || file > 7) throw new FormatException($"Bad FEN character '{ch}'");
                p.Board[Square.Make(file, rank)] = piece;
                file++;
            }
            if (file != 8) throw new FormatException($"FEN rank {8 - i} does not have 8 squares");
        }

        p.SideToMove = parts.Length > 1 && parts[1] == "b" ? Piece.Black : Piece.White;

        p.Castling = 0;
        if (parts.Length > 2)
        {
            foreach (char c in parts[2])
                p.Castling |= c switch { 'K' => CastleWK, 'Q' => CastleWQ, 'k' => CastleBK, 'q' => CastleBQ, _ => 0 };
        }

        p.EpSquare = parts.Length > 3 && parts[3] != "-" ? Square.Parse(parts[3]) : -1;
        p.HalfMoveClock = parts.Length > 4 && int.TryParse(parts[4], out var hm) ? hm : 0;
        p.FullMoveNumber = parts.Length > 5 && int.TryParse(parts[5], out var fm) ? Math.Max(1, fm) : 1;

        p.FinishSetup();
        return p;
    }

    public static Position FromPlacement(int[] board, int sideToMove)
    {
        var p = new Position();
        Array.Copy(board, p.Board, 64);
        p.SideToMove = sideToMove;
        p.Castling = InferCastling(board);
        p.EpSquare = -1;
        p.FinishSetup();
        return p;
    }

    public static int InferCastling(int[] b)
    {
        int c = 0;
        int wk = Piece.Make(Piece.King, Piece.White), wr = Piece.Make(Piece.Rook, Piece.White);
        int bk = Piece.Make(Piece.King, Piece.Black), br = Piece.Make(Piece.Rook, Piece.Black);
        if (b[4] == wk && b[7] == wr) c |= CastleWK;
        if (b[4] == wk && b[0] == wr) c |= CastleWQ;
        if (b[60] == bk && b[63] == br) c |= CastleBK;
        if (b[60] == bk && b[56] == br) c |= CastleBQ;
        return c;
    }

    private void FinishSetup()
    {
        int wk = 0, bk = 0;
        for (int sq = 0; sq < 64; sq++)
        {
            if (Board[sq] == Piece.Make(Piece.King, Piece.White)) { _kingSq[0] = sq; wk++; }
            if (Board[sq] == Piece.Make(Piece.King, Piece.Black)) { _kingSq[1] = sq; bk++; }
        }
        if (wk != 1 || bk != 1) throw new FormatException("Position must have exactly one king per side");

        Castling &= InferCastling(Board);

        if (EpSquare >= 0 && !EpCapturePossible(EpSquare, SideToMove)) EpSquare = -1;

        Hash = ComputeHash();
        _ply = 0;
    }

    public Position Clone()
    {
        var p = new Position();
        Array.Copy(Board, p.Board, 64);
        p.SideToMove = SideToMove;
        p.Castling = Castling;
        p.EpSquare = EpSquare;
        p.HalfMoveClock = HalfMoveClock;
        p.FullMoveNumber = FullMoveNumber;
        p.Hash = Hash;
        p._kingSq[0] = _kingSq[0];
        p._kingSq[1] = _kingSq[1];
        p._undo = (Undo[])_undo.Clone();
        p._ply = _ply;
        return p;
    }

    public ulong ComputeHash()
    {
        ulong h = 0;
        for (int sq = 0; sq < 64; sq++)
            if (Board[sq] != 0) h ^= Tables.ZPiece[Board[sq], sq];
        h ^= Tables.ZCastle[Castling];
        if (EpSquare >= 0) h ^= Tables.ZEp[Square.File(EpSquare)];
        if (SideToMove == Piece.Black) h ^= Tables.ZSide;
        return h;
    }

    public string PlacementFen()
    {
        var sb = new StringBuilder();
        for (int rank = 7; rank >= 0; rank--)
        {
            int empty = 0;
            for (int file = 0; file < 8; file++)
            {
                int p = Board[Square.Make(file, rank)];
                if (p == 0) { empty++; continue; }
                if (empty > 0) { sb.Append(empty); empty = 0; }
                sb.Append(Piece.ToFenChar(p));
            }
            if (empty > 0) sb.Append(empty);
            if (rank > 0) sb.Append('/');
        }
        return sb.ToString();
    }

    public string ToFen()
    {
        var castle = new StringBuilder();
        if ((Castling & CastleWK) != 0) castle.Append('K');
        if ((Castling & CastleWQ) != 0) castle.Append('Q');
        if ((Castling & CastleBK) != 0) castle.Append('k');
        if ((Castling & CastleBQ) != 0) castle.Append('q');
        if (castle.Length == 0) castle.Append('-');

        string ep = EpSquare >= 0 ? Square.Name(EpSquare) : "-";
        return $"{PlacementFen()} {(SideToMove == Piece.White ? 'w' : 'b')} {castle} {ep} {HalfMoveClock} {FullMoveNumber}";
    }

    public override string ToString() => ToFen();

    public bool IsAttacked(int sq, int byColor)
    {
        var b = Board;

        int pawn = Piece.Make(Piece.Pawn, byColor);
        foreach (int s in Tables.PawnAttacks[byColor ^ 1][sq])
            if (b[s] == pawn) return true;

        int knight = Piece.Make(Piece.Knight, byColor);
        foreach (int s in Tables.Knight[sq])
            if (b[s] == knight) return true;

        int king = Piece.Make(Piece.King, byColor);
        foreach (int s in Tables.King[sq])
            if (b[s] == king) return true;

        int rook = Piece.Make(Piece.Rook, byColor), bishop = Piece.Make(Piece.Bishop, byColor),
            queen = Piece.Make(Piece.Queen, byColor);
        var rays = Tables.Rays[sq];
        for (int d = 0; d < 8; d++)
        {
            foreach (int s in rays[d])
            {
                int p = b[s];
                if (p == 0) continue;
                if (p == queen || (d < 4 ? p == rook : p == bishop)) return true;
                break;
            }
        }
        return false;
    }

    public bool InCheck(int color) => IsAttacked(_kingSq[color], color ^ 1);
    public bool InCheck() => InCheck(SideToMove);

    private bool EpCapturePossible(int epSq, int capturingSide)
    {
        int pawn = Piece.Make(Piece.Pawn, capturingSide);
        foreach (int s in Tables.PawnAttacks[capturingSide ^ 1][epSq])
            if (Board[s] == pawn) return true;
        return false;
    }

    public int GeneratePseudo(Move[] buf, bool tacticalOnly = false)
    {
        int n = 0;
        int us = SideToMove, them = us ^ 1;
        var b = Board;
        int forward = us == Piece.White ? 8 : -8;
        int startRank = us == Piece.White ? 1 : 6;
        int promoRank = us == Piece.White ? 7 : 0;

        for (int sq = 0; sq < 64; sq++)
        {
            int p = b[sq];
            if (!Piece.IsColor(p, us)) continue;

            switch (Piece.Type(p))
            {
                case Piece.Pawn:
                {
                    int to = sq + forward;
                    bool promo = Square.Rank(to) == promoRank;
                    if (b[to] == 0)
                    {
                        if (promo) n = AddPromotions(buf, n, sq, to, tacticalOnly);
                        else if (!tacticalOnly)
                        {
                            buf[n++] = new Move(sq, to);
                            if (Square.Rank(sq) == startRank && b[to + forward] == 0)
                                buf[n++] = new Move(sq, to + forward, 0, Move.FlagDoublePush);
                        }
                    }
                    foreach (int t in Tables.PawnAttacks[us][sq])
                    {
                        if (Piece.IsColor(b[t], them))
                        {
                            if (promo) n = AddPromotions(buf, n, sq, t, tacticalOnly);
                            else buf[n++] = new Move(sq, t);
                        }
                        else if (t == EpSquare)
                        {
                            buf[n++] = new Move(sq, t, 0, Move.FlagEnPassant);
                        }
                    }
                    break;
                }
                case Piece.Knight:
                    foreach (int t in Tables.Knight[sq])
                    {
                        int target = b[t];
                        if (target == 0) { if (!tacticalOnly) buf[n++] = new Move(sq, t); }
                        else if (Piece.Color(target) == them) buf[n++] = new Move(sq, t);
                    }
                    break;
                case Piece.King:
                    foreach (int t in Tables.King[sq])
                    {
                        int target = b[t];
                        if (target == 0) { if (!tacticalOnly) buf[n++] = new Move(sq, t); }
                        else if (Piece.Color(target) == them) buf[n++] = new Move(sq, t);
                    }
                    if (!tacticalOnly) n = AddCastling(buf, n, us);
                    break;
                default:
                {
                    int type = Piece.Type(p);
                    int dStart = type == Piece.Bishop ? 4 : 0;
                    int dEnd = type == Piece.Rook ? 4 : 8;
                    var rays = Tables.Rays[sq];
                    for (int d = dStart; d < dEnd; d++)
                    {
                        foreach (int t in rays[d])
                        {
                            int target = b[t];
                            if (target == 0)
                            {
                                if (!tacticalOnly) buf[n++] = new Move(sq, t);
                                continue;
                            }
                            if (Piece.Color(target) == them) buf[n++] = new Move(sq, t);
                            break;
                        }
                    }
                    break;
                }
            }
        }
        return n;
    }

    private static int AddPromotions(Move[] buf, int n, int from, int to, bool queenOnly)
    {
        buf[n++] = new Move(from, to, Piece.Queen);
        if (queenOnly) return n;
        buf[n++] = new Move(from, to, Piece.Knight);
        buf[n++] = new Move(from, to, Piece.Rook);
        buf[n++] = new Move(from, to, Piece.Bishop);
        return n;
    }

    private int AddCastling(Move[] buf, int n, int us)
    {
        var b = Board;
        int them = us ^ 1;
        if (us == Piece.White)
        {
            if (b[4] != Piece.Make(Piece.King, Piece.White)) return n;
            int rook = Piece.Make(Piece.Rook, Piece.White);
            if ((Castling & CastleWK) != 0 && b[5] == 0 && b[6] == 0 && b[7] == rook
                && !IsAttacked(4, them) && !IsAttacked(5, them))
                buf[n++] = new Move(4, 6, 0, Move.FlagCastle);
            if ((Castling & CastleWQ) != 0 && b[3] == 0 && b[2] == 0 && b[1] == 0 && b[0] == rook
                && !IsAttacked(4, them) && !IsAttacked(3, them))
                buf[n++] = new Move(4, 2, 0, Move.FlagCastle);
        }
        else
        {
            if (b[60] != Piece.Make(Piece.King, Piece.Black)) return n;
            int rook = Piece.Make(Piece.Rook, Piece.Black);
            if ((Castling & CastleBK) != 0 && b[61] == 0 && b[62] == 0 && b[63] == rook
                && !IsAttacked(60, them) && !IsAttacked(61, them))
                buf[n++] = new Move(60, 62, 0, Move.FlagCastle);
            if ((Castling & CastleBQ) != 0 && b[59] == 0 && b[58] == 0 && b[57] == 0 && b[56] == rook
                && !IsAttacked(60, them) && !IsAttacked(59, them))
                buf[n++] = new Move(60, 58, 0, Move.FlagCastle);
        }
        return n;
    }

    public List<Move> LegalMoves()
    {
        var buf = new Move[256];
        int n = GeneratePseudo(buf);
        var list = new List<Move>(n);
        int us = SideToMove;
        for (int i = 0; i < n; i++)
        {
            MakeMove(buf[i]);
            if (!InCheck(us)) list.Add(buf[i]);
            UnmakeMove();
        }
        return list;
    }

    public bool IsCapture(Move m) => m.Flag == Move.FlagEnPassant || Board[m.To] != 0;

    public void MakeMove(Move m)
    {
        if (_ply >= _undo.Length) Array.Resize(ref _undo, _undo.Length * 2);
        ref Undo u = ref _undo[_ply++];
        u.Move = m; u.Castling = Castling; u.Ep = EpSquare; u.HalfMove = HalfMoveClock; u.Hash = Hash;

        int from = m.From, to = m.To, us = SideToMove, them = us ^ 1;
        int piece = Board[from];

        int capSq = to;
        if (m.Flag == Move.FlagEnPassant) capSq = to + (us == Piece.White ? -8 : 8);
        int captured = Board[capSq];
        u.Captured = captured;

        ulong h = Hash;
        if (EpSquare >= 0) h ^= Tables.ZEp[Square.File(EpSquare)];

        if (captured != 0)
        {
            Board[capSq] = 0;
            h ^= Tables.ZPiece[captured, capSq];
        }

        Board[from] = 0;
        h ^= Tables.ZPiece[piece, from];
        int placed = m.Promotion != 0 ? Piece.Make(m.Promotion, us) : piece;
        Board[to] = placed;
        h ^= Tables.ZPiece[placed, to];

        if (Piece.Type(piece) == Piece.King) _kingSq[us] = to;

        if (m.Flag == Move.FlagCastle)
        {
            int rf, rt;
            if (to > from) { rf = from + 3; rt = from + 1; }
            else { rf = from - 4; rt = from - 1; }
            int rook = Board[rf];
            Board[rf] = 0; Board[rt] = rook;
            h ^= Tables.ZPiece[rook, rf] ^ Tables.ZPiece[rook, rt];
        }

        h ^= Tables.ZCastle[Castling];
        Castling &= Tables.CastleMask[from] & Tables.CastleMask[to];
        h ^= Tables.ZCastle[Castling];

        EpSquare = -1;
        if (m.Flag == Move.FlagDoublePush)
        {
            int ep = (from + to) / 2;
            if (EpCapturePossible(ep, them))
            {
                EpSquare = ep;
                h ^= Tables.ZEp[Square.File(ep)];
            }
        }

        HalfMoveClock = Piece.Type(piece) == Piece.Pawn || captured != 0 ? 0 : HalfMoveClock + 1;
        if (us == Piece.Black) FullMoveNumber++;

        SideToMove = them;
        h ^= Tables.ZSide;
        Hash = h;
    }

    public void UnmakeMove()
    {
        ref Undo u = ref _undo[--_ply];
        Move m = u.Move;
        SideToMove ^= 1;
        int us = SideToMove;

        if (m.IsNull)
        {
            EpSquare = u.Ep; HalfMoveClock = u.HalfMove; Hash = u.Hash;
            return;
        }

        int from = m.From, to = m.To;
        int placed = Board[to];
        int piece = m.Promotion != 0 ? Piece.Make(Piece.Pawn, us) : placed;
        Board[from] = piece;
        Board[to] = 0;
        if (Piece.Type(piece) == Piece.King) _kingSq[us] = from;

        if (u.Captured != 0)
        {
            int capSq = m.Flag == Move.FlagEnPassant ? to + (us == Piece.White ? -8 : 8) : to;
            Board[capSq] = u.Captured;
        }

        if (m.Flag == Move.FlagCastle)
        {
            int rf, rt;
            if (to > from) { rf = from + 3; rt = from + 1; }
            else { rf = from - 4; rt = from - 1; }
            Board[rf] = Board[rt];
            Board[rt] = 0;
        }

        Castling = u.Castling; EpSquare = u.Ep; HalfMoveClock = u.HalfMove; Hash = u.Hash;
        if (us == Piece.Black) FullMoveNumber--;
    }

    public void MakeNullMove()
    {
        if (_ply >= _undo.Length) Array.Resize(ref _undo, _undo.Length * 2);
        ref Undo u = ref _undo[_ply++];
        u.Move = Move.Null; u.Castling = Castling; u.Ep = EpSquare; u.HalfMove = HalfMoveClock; u.Hash = Hash;
        u.Captured = 0;

        if (EpSquare >= 0) Hash ^= Tables.ZEp[Square.File(EpSquare)];
        EpSquare = -1;
        HalfMoveClock = 0;
        SideToMove ^= 1;
        Hash ^= Tables.ZSide;
    }

    public List<Move> MoveHistory()
    {
        var list = new List<Move>(_ply);
        for (int i = 0; i < _ply; i++)
            if (!_undo[i].Move.IsNull) list.Add(_undo[i].Move);
        return list;
    }

    public Move LastMove => _ply > 0 ? _undo[_ply - 1].Move : Move.Null;

    public bool IsRepetition()
    {
        int stop = Math.Max(0, _ply - HalfMoveClock);
        for (int i = _ply - 2; i >= stop; i -= 2)
            if (_undo[i].Hash == Hash) return true;
        return false;
    }

    public bool IsInsufficientMaterial()
    {
        int minors = 0;
        for (int sq = 0; sq < 64; sq++)
        {
            int t = Piece.Type(Board[sq]);
            if (t == Piece.Pawn || t == Piece.Rook || t == Piece.Queen) return false;
            if (t == Piece.Knight || t == Piece.Bishop) minors++;
        }
        return minors <= 1;
    }

    public bool HasNonPawnMaterial(int color)
    {
        for (int sq = 0; sq < 64; sq++)
        {
            int p = Board[sq];
            if (Piece.IsColor(p, color) && Piece.Type(p) is not (Piece.Pawn or Piece.King)) return true;
        }
        return false;
    }

    public bool SamePlacement(Position other)
    {
        for (int i = 0; i < 64; i++) if (Board[i] != other.Board[i]) return false;
        return true;
    }

    public long Perft(int depth)
    {
        if (depth == 0) return 1;
        var buf = new Move[256];
        int n = GeneratePseudo(buf);
        long total = 0;
        int us = SideToMove;
        for (int i = 0; i < n; i++)
        {
            MakeMove(buf[i]);
            if (!InCheck(us)) total += depth == 1 ? 1 : Perft(depth - 1);
            UnmakeMove();
        }
        return total;
    }
}
