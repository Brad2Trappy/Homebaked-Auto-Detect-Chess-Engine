namespace ChessAssistant.Core.Vision;

public sealed class SquareFeature
{
    public const int Grid = 24;
    public const int Cells = Grid * Grid;

    public float[] Fg { get; } = new float[Cells];
    public float[] Lum { get; } = new float[Cells];
    public float FgRatio { get; private set; }

    internal readonly float[] R = new float[Cells], G = new float[Cells], B = new float[Cells];
    internal float BgR, BgG, BgB;

    public static SquareFeature Sample(PixelImage img, BoardRect board, int row, int col)
    {
        var f = new SquareFeature();
        double sq = board.SquareSize;
        double x0 = board.X + col * sq, y0 = board.Y + row * sq;

        f.EstimateBackground(img, x0, y0, sq);

        double margin = sq * 0.06;
        double ix = x0 + margin, iy = y0 + margin, isz = sq - 2 * margin;
        double cell = isz / Grid;
        var d = img.Data;

        for (int cy = 0; cy < Grid; cy++)
        {
            int py0 = (int)Math.Floor(iy + cy * cell), py1 = Math.Max(py0 + 1, (int)Math.Floor(iy + (cy + 1) * cell));
            for (int cx = 0; cx < Grid; cx++)
            {
                int px0 = (int)Math.Floor(ix + cx * cell), px1 = Math.Max(px0 + 1, (int)Math.Floor(ix + (cx + 1) * cell));
                double r = 0, g = 0, b = 0; int n = 0;
                for (int y = Math.Max(0, py0); y < Math.Min(img.Height, py1); y++)
                {
                    int o = img.Offset(Math.Max(0, px0), y);
                    for (int x = Math.Max(0, px0); x < Math.Min(img.Width, px1); x++, o += 4)
                    {
                        b += d[o]; g += d[o + 1]; r += d[o + 2]; n++;
                    }
                }
                int i = cy * Grid + cx;
                if (n == 0) { f.R[i] = f.BgR; f.G[i] = f.BgG; f.B[i] = f.BgB; continue; }
                f.R[i] = (float)(r / n); f.G[i] = (float)(g / n); f.B[i] = (float)(b / n);
            }
        }
        return f;
    }

    private void EstimateBackground(PixelImage img, double x0, double y0, double sq)
    {
        int[] hr = new int[256], hg = new int[256], hb = new int[256];
        int total = 0;
        double inner = sq * 0.03, outer = sq * 0.10;
        int steps = Math.Max(8, (int)(sq / 2));
        var d = img.Data;

        void Add(double x, double y)
        {
            int xi = (int)x, yi = (int)y;
            if (xi < 0 || yi < 0 || xi >= img.Width || yi >= img.Height) return;
            int o = img.Offset(xi, yi);
            hb[d[o]]++; hg[d[o + 1]]++; hr[d[o + 2]]++; total++;
        }

        for (int s = 0; s < steps; s++)
        {
            double t = inner + (sq - 2 * inner) * s / (steps - 1);
            for (double band = inner; band <= outer; band += Math.Max(1, (outer - inner) / 3))
            {
                Add(x0 + t, y0 + band);
                Add(x0 + t, y0 + sq - band);
                Add(x0 + band, y0 + t);
                Add(x0 + sq - band, y0 + t);
            }
        }

        BgR = Median(hr, total); BgG = Median(hg, total); BgB = Median(hb, total);
    }

    private static float Median(int[] hist, int total)
    {
        int half = total / 2, acc = 0;
        for (int i = 0; i < 256; i++) { acc += hist[i]; if (acc > half) return i; }
        return 128;
    }

    internal float CellDistance(int i)
    {
        float dr = R[i] - BgR, dg = G[i] - BgG, db = B[i] - BgB;
        return MathF.Sqrt(dr * dr + dg * dg + db * db);
    }

    public void Finish(float threshold)
    {
        float sum = 0;
        for (int i = 0; i < Cells; i++)
        {
            float dist = CellDistance(i);
            float fg = Math.Clamp((dist - 0.5f * threshold) / threshold, 0f, 1f);
            Fg[i] = fg;
            Lum[i] = (0.299f * R[i] + 0.587f * G[i] + 0.114f * B[i]) / 255f;
            sum += fg;
        }
        FgRatio = sum / Cells;
    }

    public float ForegroundBrightness()
    {
        float w = 0, s = 0;
        for (int i = 0; i < Cells; i++) { w += Fg[i]; s += Fg[i] * Lum[i]; }
        return w > 0 ? s / w : 0.5f;
    }

    public static float Distance(SquareFeature a, SquareFeature b)
    {
        float cost = 0;
        var fa = a.Fg; var fb = b.Fg; var la = a.Lum; var lb = b.Lum;
        for (int i = 0; i < Cells; i++)
        {
            float x = fa[i], y = fb[i];
            cost += MathF.Abs(x - y) + MathF.Min(x, y) * MathF.Abs(la[i] - lb[i]) * 1.5f;
        }
        return cost / Cells;
    }

    internal void Write(BinaryWriter w)
    {
        for (int i = 0; i < Cells; i++) { w.Write(Fg[i]); w.Write(Lum[i]); }
        w.Write(FgRatio);
    }

    internal static SquareFeature Read(BinaryReader r)
    {
        var f = new SquareFeature();
        for (int i = 0; i < Cells; i++) { f.Fg[i] = r.ReadSingle(); f.Lum[i] = r.ReadSingle(); }
        f.FgRatio = r.ReadSingle();
        return f;
    }

    public static SquareFeature EmptyTemplate()
    {
        var f = new SquareFeature();
        for (int i = 0; i < Cells; i++) f.Lum[i] = 0.5f;
        return f;
    }
}
