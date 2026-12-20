using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ChessAssistant;

internal static class ArrowDrawing
{
    public static void Add(Canvas canvas, Point from, Point to, Brush brush, double width)
    {
        var dir = to - from;
        double len = dir.Length;
        if (len < 1) return;
        dir /= len;
        var normal = new Vector(-dir.Y, dir.X);
        double head = width * 2.2;
        var shaftEnd = to - dir * head;

        canvas.Children.Add(new System.Windows.Shapes.Line
        {
            X1 = from.X, Y1 = from.Y, X2 = shaftEnd.X, Y2 = shaftEnd.Y,
            Stroke = brush,
            StrokeThickness = width,
            StrokeStartLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        });
        canvas.Children.Add(new System.Windows.Shapes.Polygon
        {
            Points = new PointCollection { to, shaftEnd + normal * head * 0.75, shaftEnd - normal * head * 0.75 },
            Fill = brush,
            IsHitTestVisible = false,
        });
    }

    public static Point Center(int screenSquare, double boardSize)
    {
        double sq = boardSize / 8;
        return new Point((screenSquare % 8 + 0.5) * sq, (screenSquare / 8 + 0.5) * sq);
    }
}
