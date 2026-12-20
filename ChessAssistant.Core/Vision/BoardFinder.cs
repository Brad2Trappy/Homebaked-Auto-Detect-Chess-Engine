namespace ChessAssistant.Core.Vision;

public static class BoardFinder
{
    public sealed record Found(BoardRect Rect, double Score);

    private const int EdgeThreshold = 40;
    private const int GapTolerance = 2;

    private readonly record struct Run(int X, int Y0, int Y1)
    {
        public int Length => Y1 - Y0 + 1;
    }

    public static Found? Find(PixelImage img, int minBoardSize = 160)
    {
        var runs = VerticalRuns(img, minBoardSize);
        if (runs.Count < 7) return null;

        Found? best = null;
        foreach (var group in GroupBySpan(runs))
        {
            if (group.Count < 6) continue;
            var cand = FitProgression(group);
            if (cand == null) continue;
            var rect = cand.Value;
            if (rect.X < 0 || rect.Y < 0 || rect.X + rect.Size > img.Width + 1 || rect.Y + rect.Size > img.Height + 1) continue;

            double check = CheckerboardScore(img, rect);
            if (check <= 0) continue;
            if (best == null || rect.Size > best.Rect.Size + 4 || (Math.Abs(rect.Size - best.Rect.Size) <= 4 && check > best.Score))
                best = new Found(rect, check);
        }
        return best;
    }

    public static bool LooksLikeBoard(PixelImage img, BoardRect rect) => CheckerboardScore(img, rect) > 0;

    public static void Mask(PixelImage img, int x, int y, int w, int h)
    {
        int x0 = Math.Max(0, x), y0 = Math.Max(0, y), x1 = Math.Min(img.Width, x + w), y1 = Math.Min(img.Height, y + h);
        for (int yy = y0; yy < y1; yy++)
        {
            int o = img.Offset(x0, yy);
            for (int xx = x0; xx < x1; xx++, o += 4)
            {
                img.Data[o] = 0; img.Data[o + 1] = 0; img.Data[o + 2] = 0;
            }
        }
    }

    private static List<Run> VerticalRuns(PixelImage img, int minLen)
    {
        int w = img.Width - 1, h = img.Height;
        var start = new int[w];
        var last = new int[w];
        Array.Fill(start, -1);
        var runs = new List<Run>();
        var d = img.Data;

        for (int y = 0; y < h; y++)
        {
            int o = img.Offset(0, y);
            for (int x = 0; x < w; x++, o += 4)
            {
                int diff = Math.Abs(d[o] - d[o + 4]) + Math.Abs(d[o + 1] - d[o + 5]) + Math.Abs(d[o + 2] - d[o + 6]);
                if (diff > EdgeThreshold)
                {
                    if (start[x] < 0) start[x] = y;
                    last[x] = y;
                }
                else if (start[x] >= 0 && y - last[x] > GapTolerance)
                {
                    if (last[x] - start[x] + 1 >= minLen) runs.Add(new Run(x, start[x], last[x]));
                    start[x] = -1;
                }
            }
        }
        for (int x = 0; x < w; x++)
            if (start[x] >= 0 && last[x] - start[x] + 1 >= minLen) runs.Add(new Run(x, start[x], last[x]));
        return runs;
    }

    private static List<List<Run>> GroupBySpan(List<Run> runs)
    {
        runs.Sort((a, b) => a.Y0 != b.Y0 ? a.Y0.CompareTo(b.Y0) : a.Y1.CompareTo(b.Y1));
        var groups = new List<List<Run>>();
        var used = new bool[runs.Count];
        for (int i = 0; i < runs.Count; i++)
        {
            if (used[i]) continue;
            var g = new List<Run> { runs[i] };
            used[i] = true;
            for (int j = i + 1; j < runs.Count && runs[j].Y0 - runs[i].Y0 <= 4; j++)
            {
                if (used[j] || Math.Abs(runs[j].Y1 - runs[i].Y1) > 4) continue;
                g.Add(runs[j]);
                used[j] = true;
            }
            groups.Add(g);
        }
        return groups;
    }

    private static BoardRect? FitProgression(List<Run> group)
    {
        var xs = group.Select(r => (double)r.X).OrderBy(x => x).ToList();
        var lines = new List<double>();
        foreach (var x in xs)
        {
            if (lines.Count > 0 && x - lines[^1] <= 1.5) lines[^1] = (lines[^1] + x) / 2;
            else lines.Add(x);
        }
        if (lines.Count < 6) return null;

        var lengths = group.Select(r => r.Length).OrderBy(l => l).ToList();
        int len = lengths[lengths.Count / 2];
        int top = group.Select(r => r.Y0).OrderBy(y => y).ElementAt(group.Count / 2);
        double sq = len / 8.0;
        double tol = Math.Max(2, sq * 0.06);

        double bestX = 0; int bestCount = 0;
        foreach (var anchor in lines)
        {
            for (int k = 0; k <= 8; k++)
            {
                double x0 = anchor - k * sq + 1;
                int count = 0;
                for (int j = 1; j <= 7; j++)
                {
                    double target = x0 + j * sq - 1;
                    if (lines.Any(l => Math.Abs(l - target) <= tol)) count++;
                }
                if (count > bestCount) { bestCount = count; bestX = x0; }
            }
        }
        return bestCount >= 6 ? new BoardRect(bestX, top, len) : null;
    }

    private static double CheckerboardScore(PixelImage img, BoardRect rect)
    {
        var colors = new (float r, float g, float b)[64];
        double sq = rect.SquareSize;
        for (int row = 0; row < 8; row++)
            for (int col = 0; col < 8; col++)
            {
                double x0 = rect.X + col * sq, y0 = rect.Y + row * sq, inset = sq * 0.12;
                var samples = new[]
                {
                    Pixel(img, x0 + inset, y0 + inset), Pixel(img, x0 + sq - inset, y0 + inset),
                    Pixel(img, x0 + inset, y0 + sq - inset), Pixel(img, x0 + sq - inset, y0 + sq - inset),
                };
                colors[row * 8 + col] = MedianColor(samples);
            }

        var even = Enumerable.Range(0, 64).Where(i => (i / 8 + i % 8) % 2 == 0).Select(i => colors[i]).ToArray();
        var odd = Enumerable.Range(0, 64).Where(i => (i / 8 + i % 8) % 2 == 1).Select(i => colors[i]).ToArray();
        var a = MedianColor(even);
        var b = MedianColor(odd);
        double contrast = Dist(a, b);
        if (contrast < 35) return 0;

        int consistent = 0;
        for (int i = 0; i < 64; i++)
        {
            var own = (i / 8 + i % 8) % 2 == 0 ? a : b;
            var other = (i / 8 + i % 8) % 2 == 0 ? b : a;
            if (Dist(colors[i], own) < Dist(colors[i], other)) consistent++;
        }
        return consistent >= 56 ? contrast * consistent / 64.0 : 0;
    }

    private static (float r, float g, float b) Pixel(PixelImage img, double x, double y)
    {
        int xi = Math.Clamp((int)x, 0, img.Width - 1), yi = Math.Clamp((int)y, 0, img.Height - 1);
        int o = img.Offset(xi, yi);
        return (img.Data[o + 2], img.Data[o + 1], img.Data[o]);
    }

    private static (float r, float g, float b) MedianColor((float r, float g, float b)[] c)
    {
        float Med(Func<(float r, float g, float b), float> f)
        {
            var v = c.Select(f).OrderBy(x => x).ToArray();
            return v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
        }
        return (Med(p => p.r), Med(p => p.g), Med(p => p.b));
    }

    private static double Dist((float r, float g, float b) p, (float r, float g, float b) q)
    {
        double dr = p.r - q.r, dg = p.g - q.g, db = p.b - q.b;
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }
}
