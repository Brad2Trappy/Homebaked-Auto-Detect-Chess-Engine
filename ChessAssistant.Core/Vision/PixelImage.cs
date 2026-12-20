namespace ChessAssistant.Core.Vision;

public sealed class PixelImage
{
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public byte[] Data { get; }

    public PixelImage(int width, int height, int stride, byte[] data)
    {
        if (data.Length < stride * height) throw new ArgumentException("Pixel buffer too small");
        Width = width; Height = height; Stride = stride; Data = data;
    }

    public static PixelImage FromRawFile(string path, int width, int height) =>
        new(width, height, width * 4, File.ReadAllBytes(path));

    public int Offset(int x, int y) => y * Stride + x * 4;
}

public readonly record struct BoardRect(double X, double Y, double Size)
{
    public double SquareSize => Size / 8.0;
    public BoardRect Offset(double dx, double dy) => this with { X = X + dx, Y = Y + dy };
    public override string ToString() => $"({X:F1}, {Y:F1}) {Size:F1}px";
}
