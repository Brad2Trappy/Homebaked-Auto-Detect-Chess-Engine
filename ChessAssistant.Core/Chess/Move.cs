namespace ChessAssistant.Core.Chess;

public readonly struct Move : IEquatable<Move>
{
    public const int FlagNone = 0, FlagEnPassant = 1, FlagCastle = 2, FlagDoublePush = 3;

    public readonly int Data;

    public Move(int data) => Data = data;

    public Move(int from, int to, int promotion = 0, int flag = FlagNone)
        => Data = from | (to << 6) | (promotion << 12) | (flag << 15);

    public int From => Data & 63;
    public int To => (Data >> 6) & 63;
    public int Promotion => (Data >> 12) & 7;
    public int Flag => (Data >> 15) & 3;
    public bool IsNull => Data == 0;

    public static readonly Move Null = default;

    public string ToUci()
    {
        if (IsNull) return "0000";
        var s = Square.Name(From) + Square.Name(To);
        if (Promotion != 0) s += char.ToLowerInvariant(Piece.SanLetter(Promotion));
        return s;
    }

    public override string ToString() => ToUci();
    public bool Equals(Move other) => Data == other.Data;
    public override bool Equals(object? obj) => obj is Move m && m.Data == Data;
    public override int GetHashCode() => Data;
    public static bool operator ==(Move a, Move b) => a.Data == b.Data;
    public static bool operator !=(Move a, Move b) => a.Data != b.Data;
}
