using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ChessAssistant.Core.Vision;

namespace ChessAssistant;

internal static class ScreenGrabber
{
    public static PixelImage Capture(ScreenRect r)
    {
        int w = Math.Max(1, r.Width), h = Math.Max(1, r.Height);
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(r.X, r.Y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
        }

        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            var buffer = new byte[stride * h];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            return new PixelImage(w, h, stride, buffer);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }
}
