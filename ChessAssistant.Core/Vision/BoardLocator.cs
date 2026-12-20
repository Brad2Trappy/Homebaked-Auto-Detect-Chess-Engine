namespace ChessAssistant.Core.Vision;

public static class BoardLocator
{
    public sealed record Result(BoardRect Rect, double Confidence);

    public static Result Refine(PixelImage img, BoardRect rough)
    {
        double s0 = rough.SquareSize;
        double searchPad = Math.Max(6, s0 * 0.5);

        int ya = (int)Math.Max(0, rough.Y + rough.Size * 0.1), yb = (int)Math.Min(img.Height - 1, rough.Y + rough.Size * 0.9);
        int xa = (int)Math.Max(0, rough.X + rough.Size * 0.1), xb = (int)Math.Min(img.Width - 1, rough.X + rough.Size * 0.9);

        var colProfile = Profile(img, vertical: true, xa: 0, xb: img.Width - 1, ya, yb);
        var rowProfile = Profile(img, vertical: false, xa, xb, ya: 0, yb: img.Height - 1);

        double bestScore = double.MinValue, bestX = rough.X, bestY = rough.Y, bestS = s0;
        var allScores = new List<double>();

        for (double s = s0 * 0.88; s <= s0 * 1.12; s += 0.25)
        {
            var (sx, px) = BestOffset(colProfile, rough.X, searchPad, s);
            var (sy, py) = BestOffset(rowProfile, rough.Y, searchPad, s);
            double total = sx + sy;
            allScores.Add(total);
            if (total > bestScore) { bestScore = total; bestX = px; bestY = py; bestS = s; }
        }

        allScores.Sort();
        double median = allScores[allScores.Count / 2];
        double confidence = median > 0 ? bestScore / median : 0;
        return new Result(new BoardRect(bestX, bestY, bestS * 8), confidence);
    }

    private static double[] Profile(PixelImage img, bool vertical, int xa, int xb, int ya, int yb)
    {
        var d = img.Data;
        int len = vertical ? img.Width - 1 : img.Height - 1;
        var p = new double[Math.Max(1, len)];
        if (vertical)
        {
            for (int y = ya; y <= yb; y++)
            {
                int o = img.Offset(0, y);
                for (int x = 0; x < len; x++, o += 4)
                    p[x] += Math.Abs(d[o] - d[o + 4]) + Math.Abs(d[o + 1] - d[o + 5]) + Math.Abs(d[o + 2] - d[o + 6]);
            }
        }
        else
        {
            for (int y = 0; y < len; y++)
            {
                int o1 = img.Offset(xa, y), o2 = img.Offset(xa, y + 1);
                double sum = 0;
                for (int x = xa; x <= xb; x++, o1 += 4, o2 += 4)
                    sum += Math.Abs(d[o1] - d[o2]) + Math.Abs(d[o1 + 1] - d[o2 + 1]) + Math.Abs(d[o1 + 2] - d[o2 + 2]);
                p[y] = sum;
            }
        }
        return p;
    }

    private static (double score, double offset) BestOffset(double[] profile, double guess, double pad, double step)
    {
        double best = double.MinValue, bestOff = guess;
        for (double off = guess - pad; off <= guess + pad; off += 0.5)
        {
            double score = 0;
            for (int k = 0; k <= 8; k++)
            {
                double pos = off + k * step - 0.5;
                int i = (int)Math.Round(pos);
                double v = Math.Max(At(profile, i), Math.Max(At(profile, i - 1), At(profile, i + 1)) * 0.6);
                score += k is 0 or 8 ? v * 0.5 : v;
            }
            if (score > best) { best = score; bestOff = off; }
        }
        return (best, bestOff);
    }

    private static double At(double[] p, int i) => i >= 0 && i < p.Length ? p[i] : 0;
}
