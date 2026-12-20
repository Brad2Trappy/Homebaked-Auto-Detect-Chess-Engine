using ChessAssistant.Core.Chess;

namespace ChessAssistant.Core.Vision;

public sealed class DetectionFrame
{
    public float[,] Cost { get; } = new float[64, Piece.ClassCount];

    public float[,] Background { get; } = new float[64, 3];

    public List<int> HighlightedSquares(float threshold = 28f)
    {
        var result = new List<int>();
        var med = new float[2, 3];
        for (int parity = 0; parity < 2; parity++)
            for (int ch = 0; ch < 3; ch++)
            {
                var v = new List<float>();
                for (int s = 0; s < 64; s++)
                    if ((s / 8 + s % 8) % 2 == parity) v.Add(Background[s, ch]);
                v.Sort();
                med[parity, ch] = v[v.Count / 2];
            }
        for (int s = 0; s < 64; s++)
        {
            int p = (s / 8 + s % 8) % 2;
            float dr = Background[s, 0] - med[p, 0], dg = Background[s, 1] - med[p, 1], db = Background[s, 2] - med[p, 2];
            if (MathF.Sqrt(dr * dr + dg * dg + db * db) > threshold) result.Add(s);
        }
        return result;
    }

    public int BestClass(int screenSq)
    {
        int best = 0;
        for (int c = 1; c < Piece.ClassCount; c++)
            if (Cost[screenSq, c] < Cost[screenSq, best]) best = c;
        return best;
    }
}

public sealed class Calibration
{
    private const int FileVersion = 2;
    private const int MaxTemplatesPerClass = 8;

    public float Threshold { get; private set; }
    public List<SquareFeature>[] Templates { get; } =
        Enumerable.Range(0, Piece.ClassCount).Select(_ => new List<SquareFeature>()).ToArray();

    public sealed record CalibrationOutcome(Calibration? Calibration, bool WhiteAtBottom, string Message);

    public static CalibrationOutcome FromStartingPosition(PixelImage img, BoardRect board)
    {
        var squares = new SquareFeature[64];
        for (int row = 0; row < 8; row++)
            for (int col = 0; col < 8; col++)
                squares[row * 8 + col] = SquareFeature.Sample(img, board, row, col);

        var noise = new List<float>();
        for (int row = 2; row < 6; row++)
            for (int col = 0; col < 8; col++)
            {
                var f = squares[row * 8 + col];
                for (int i = 0; i < SquareFeature.Cells; i++) noise.Add(f.CellDistance(i));
            }
        noise.Sort();
        float p95 = noise[(int)(noise.Count * 0.95)];
        float threshold = Math.Clamp(p95 * 1.5f + 14f, 22f, 90f);

        foreach (var f in squares) f.Finish(threshold);

        float minOccupied = float.MaxValue, maxEmpty = 0;
        for (int row = 0; row < 8; row++)
            for (int col = 0; col < 8; col++)
            {
                float r = squares[row * 8 + col].FgRatio;
                if (row is >= 2 and <= 5) maxEmpty = Math.Max(maxEmpty, r);
                else minOccupied = Math.Min(minOccupied, r);
            }
        if (minOccupied < 0.06f || minOccupied < maxEmpty * 2f)
            return new(null, true,
                "That doesn't look like the starting position. Set up a new game (or the analysis board at the start), " +
                "make sure the selection covers exactly the 8×8 squares, and try again.");

        float top = 0, bottom = 0;
        for (int col = 0; col < 8; col++)
        {
            top += squares[col].ForegroundBrightness() + squares[8 + col].ForegroundBrightness();
            bottom += squares[48 + col].ForegroundBrightness() + squares[56 + col].ForegroundBrightness();
        }
        bool whiteAtBottom = bottom > top;
        if (Math.Abs(bottom - top) / 16f < 0.08f)
            return new(null, true, "Couldn't tell the white pieces from the black ones. Try a board theme with clearer piece colours.");

        var cal = new Calibration { Threshold = threshold };
        var start = Position.Start();
        for (int row = 0; row < 8; row++)
            for (int col = 0; col < 8; col++)
            {
                int boardSq = ScreenToBoard(row * 8 + col, whiteAtBottom);
                int cls = Piece.ToClass(start.Board[boardSq]);
                var list = cal.Templates[cls];
                if (list.Count < MaxTemplatesPerClass) list.Add(squares[row * 8 + col]);
            }
        cal.Templates[0].Add(SquareFeature.EmptyTemplate());

        var frame = cal.Detect(img, board);
        int errors = 0;
        for (int s = 0; s < 64; s++)
            if (frame.BestClass(s) != Piece.ToClass(start.Board[ScreenToBoard(s, whiteAtBottom)])) errors++;
        if (errors > 0)
            return new(null, whiteAtBottom, $"Calibration self-check failed on {errors} square(s). Re-select the board more precisely and try again.");

        return new(cal, whiteAtBottom, "Calibrated");
    }

    public static int ScreenToBoard(int screenSq, bool whiteAtBottom)
    {
        int row = screenSq / 8, col = screenSq % 8;
        return whiteAtBottom ? Square.Make(col, 7 - row) : Square.Make(7 - col, row);
    }

    public static int BoardToScreen(int boardSq, bool whiteAtBottom)
    {
        int f = Square.File(boardSq), r = Square.Rank(boardSq);
        return whiteAtBottom ? (7 - r) * 8 + f : r * 8 + (7 - f);
    }

    public DetectionFrame Detect(PixelImage img, BoardRect board)
    {
        var frame = new DetectionFrame();
        Parallel.For(0, 64, s =>
        {
            var f = SquareFeature.Sample(img, board, s / 8, s % 8);
            f.Finish(Threshold);
            frame.Background[s, 0] = f.BgR;
            frame.Background[s, 1] = f.BgG;
            frame.Background[s, 2] = f.BgB;
            for (int cls = 0; cls < Piece.ClassCount; cls++)
            {
                float best = float.MaxValue;
                foreach (var t in Templates[cls])
                    best = Math.Min(best, SquareFeature.Distance(f, t));
                frame.Cost[s, cls] = best;
            }
        });
        return frame;
    }

    public void Save(Stream stream)
    {
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write("CHESSCAL");
        w.Write(FileVersion);
        w.Write(SquareFeature.Grid);
        w.Write(Threshold);
        for (int cls = 0; cls < Piece.ClassCount; cls++)
        {
            w.Write(Templates[cls].Count);
            foreach (var t in Templates[cls]) t.Write(w);
        }
    }

    public static Calibration? Load(Stream stream)
    {
        try
        {
            using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            if (r.ReadString() != "CHESSCAL" || r.ReadInt32() != FileVersion || r.ReadInt32() != SquareFeature.Grid)
                return null;
            var cal = new Calibration { Threshold = r.ReadSingle() };
            for (int cls = 0; cls < Piece.ClassCount; cls++)
            {
                int n = r.ReadInt32();
                for (int i = 0; i < n; i++) cal.Templates[cls].Add(SquareFeature.Read(r));
            }
            return cal.Templates.All(t => t.Count > 0) ? cal : null;
        }
        catch
        {
            return null;
        }
    }
}
