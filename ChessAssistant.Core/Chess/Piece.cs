namespace ChessAssistant.Core.Chess;

public static class Piece
{
    public const int None = 0;
    public const int Pawn = 1, Knight = 2, Bishop = 3, Rook = 4, Queen = 5, King = 6;

    public const int White = 0, Black = 1;

    public static int Make(int type, int color) => type | (color << 3);
    public static int Type(int piece) => piece & 7;
    public static int Color(int piece) => piece >> 3;
    public static bool Is(int piece, int type, int color) => piece == Make(type, color);
    public static bool IsColor(int piece, int color) => piece != 0 && (piece >> 3) == color;

    public const int ClassCount = 13;

    public static int ToClass(int piece) =>
        piece == 0 ? 0 : Color(piece) * 6 + Type(piece);

    public static int FromClass(int cls) =>
        cls == 0 ? 0 : Make((cls - 1) % 6 + 1, (cls - 1) / 6);

    public static char ToFenChar(int piece)
    {
        char c = Type(piece) switch
        {
            Pawn => 'p', Knight => 'n', Bishop => 'b', Rook => 'r', Queen => 'q', King => 'k',
            _ => '.'
        };
        return Color(piece) == White ? char.ToUpperInvariant(c) : c;
    }

    public static int FromFenChar(char c)
    {
        int color = char.IsUpper(c) ? White : Black;
        int type = char.ToLowerInvariant(c) switch
        {
            'p' => Pawn, 'n' => Knight, 'b' => Bishop, 'r' => Rook, 'q' => Queen, 'k' => King,
            _ => None
        };
        return type == None ? None : Make(type, color);
    }

    public static char SanLetter(int type) => type switch
    {
        Knight => 'N', Bishop => 'B', Rook => 'R', Queen => 'Q', King => 'K', _ => ' '
    };

    public static string ToUnicode(int piece) => piece switch
    {
        1 => "\u2659", 2 => "\u2658", 3 => "\u2657", 4 => "\u2656", 5 => "\u2655", 6 => "\u2654",
        9 => "\u265F", 10 => "\u265E", 11 => "\u265D", 12 => "\u265C", 13 => "\u265B", 14 => "\u265A",
        _ => ""
    };

    public static readonly int[] OrderValue = { 0, 100, 320, 330, 500, 900, 20000 };
}

public static class Square
{
    public static int File(int sq) => sq & 7;
    public static int Rank(int sq) => sq >> 3;
    public static int Make(int file, int rank) => rank * 8 + file;

    public static string Name(int sq) => $"{(char)('a' + File(sq))}{(char)('1' + Rank(sq))}";

    public static int Parse(string s)
    {
        if (s.Length < 2) return -1;
        int f = s[0] - 'a', r = s[1] - '1';
        return f is >= 0 and < 8 && r is >= 0 and < 8 ? Make(f, r) : -1;
    }
}
