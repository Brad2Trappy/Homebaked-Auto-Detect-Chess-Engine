using System.Text;

namespace ChessAssistant.Core.Chess;

public static class Notation
{
    public static string ToSan(Position pos, Move m)
    {
        var legal = pos.LegalMoves();
        var sb = new StringBuilder();
        int piece = pos.Board[m.From];
        int type = Piece.Type(piece);

        if (m.Flag == Move.FlagCastle)
        {
            sb.Append(m.To > m.From ? "O-O" : "O-O-O");
        }
        else
        {
            bool capture = pos.IsCapture(m);
            if (type == Piece.Pawn)
            {
                if (capture) sb.Append((char)('a' + Square.File(m.From))).Append('x');
                sb.Append(Square.Name(m.To));
                if (m.Promotion != 0) sb.Append('=').Append(Piece.SanLetter(m.Promotion));
            }
            else
            {
                sb.Append(Piece.SanLetter(type));
                bool clash = false, sameFile = false, sameRank = false;
                foreach (var o in legal)
                {
                    if (o.To != m.To || o.From == m.From || pos.Board[o.From] != piece) continue;
                    clash = true;
                    if (Square.File(o.From) == Square.File(m.From)) sameFile = true;
                    if (Square.Rank(o.From) == Square.Rank(m.From)) sameRank = true;
                }
                if (clash)
                {
                    if (!sameFile) sb.Append((char)('a' + Square.File(m.From)));
                    else if (!sameRank) sb.Append((char)('1' + Square.Rank(m.From)));
                    else sb.Append(Square.Name(m.From));
                }
                if (capture) sb.Append('x');
                sb.Append(Square.Name(m.To));
            }
        }

        pos.MakeMove(m);
        if (pos.InCheck())
            sb.Append(pos.LegalMoves().Count == 0 ? '#' : '+');
        pos.UnmakeMove();
        return sb.ToString();
    }

    public static List<string> ToSanLine(Position pos, IEnumerable<Move> moves)
    {
        var result = new List<string>();
        int made = 0;
        foreach (var m in moves)
        {
            result.Add(ToSan(pos, m));
            pos.MakeMove(m);
            made++;
        }
        for (int i = 0; i < made; i++) pos.UnmakeMove();
        return result;
    }

    public static string GameText(Position pos, int maxPlies = 60)
    {
        var moves = pos.MoveHistory();
        if (moves.Count == 0) return "";
        var root = pos.Clone();
        for (int i = 0; i < moves.Count; i++) root.UnmakeMove();
        var san = ToSanLine(root, moves);

        var parts = new List<string>();
        int number = root.FullMoveNumber;
        bool white = root.SideToMove == Piece.White;
        for (int i = 0; i < san.Count; i++)
        {
            if (white) parts.Add($"{number}. {san[i]}");
            else parts.Add(i == 0 ? $"{number}... {san[i]}" : san[i]);
            if (!white) number++;
            white = !white;
        }
        int skip = Math.Max(0, parts.Count - maxPlies);
        return (skip > 0 ? "… " : "") + string.Join(" ", parts.Skip(skip));
    }

    public static Move ParseUci(Position pos, string uci)
    {
        foreach (var m in pos.LegalMoves())
            if (m.ToUci() == uci) return m;
        return Move.Null;
    }
}
