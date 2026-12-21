using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Forms = System.Windows.Forms;

namespace AuraWindows.Core
{
    public static class ScreenCapture
    {
        public static Rectangle GetActiveMonitorBounds(IntPtr targetHwnd)
        {
            try
            {
                if (targetHwnd != IntPtr.Zero && NativeMethods.IsWindow(targetHwnd))
                {
                    var scr = Forms.Screen.FromHandle(targetHwnd);
                    if (scr != null && scr.Bounds.Width > 0 && scr.Bounds.Height > 0)
                        return scr.Bounds;
                }
            }
            catch { }

            return Forms.Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        }

        public static string? CaptureMonitorBase64(Rectangle bounds, int maxWidth = 1280, long jpegQuality = 58L)
        {
            try
            {
                if (bounds.Width <= 0 || bounds.Height <= 0) return null;

                using var raw = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(raw))
                {
                    g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                }

                Bitmap finalBmp = raw;
                Bitmap? resized = null;
                if (raw.Width > maxWidth)
                {
                    double scale = (double)maxWidth / raw.Width;
                    int newW = maxWidth;
                    int newH = Math.Max(1, (int)Math.Round(raw.Height * scale));
                    resized = new Bitmap(newW, newH, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(resized))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(raw, 0, 0, newW, newH);
                    }
                    finalBmp = resized;
                }

                try
                {
                    using var ms = new MemoryStream();
                    var jpgCodec = ImageCodecInfo.GetImageEncoders()
                        .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

                    if (jpgCodec != null)
                    {
                        using var ep = new EncoderParameters(1);
                        ep.Param[0] = new EncoderParameter(Encoder.Quality, jpegQuality);
                        finalBmp.Save(ms, jpgCodec, ep);
                    }
                    else
                    {
                        finalBmp.Save(ms, ImageFormat.Jpeg);
                    }
                    return Convert.ToBase64String(ms.ToArray());
                }
                finally
                {
                    resized?.Dispose();
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
