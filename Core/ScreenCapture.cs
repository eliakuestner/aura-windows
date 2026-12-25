using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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

        /// <summary>
        /// Captures a fast 64x36 grayscale fingerprint (~2.3 KB) of the monitor to detect whether
        /// a GUI click or hotkey actually caused any visible change on screen (prevents silent NO-OP loops!).
        /// </summary>
        public static byte[]? CaptureFingerprint(Rectangle bounds)
        {
            try
            {
                if (bounds.Width <= 0 || bounds.Height <= 0) return null;
                const int fw = 64;
                const int fh = 36;

                using var raw = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(raw))
                {
                    g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                }

                using var small = new Bitmap(fw, fh, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.DrawImage(raw, 0, 0, fw, fh);
                }

                var rect = new Rectangle(0, 0, fw, fh);
                var data = small.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int stride = data.Stride;
                    byte[] rgb = new byte[stride * fh];
                    Marshal.Copy(data.Scan0, rgb, 0, rgb.Length);

                    byte[] gray = new byte[fw * fh];
                    for (int y = 0; y < fh; y++)
                    {
                        int row = y * stride;
                        int outRow = y * fw;
                        for (int x = 0; x < fw; x++)
                        {
                            int idx = row + x * 3;
                            gray[outRow + x] = (byte)((rgb[idx] * 29 + rgb[idx + 1] * 150 + rgb[idx + 2] * 77) >> 8);
                        }
                    }
                    return gray;
                }
                finally
                {
                    small.UnlockBits(data);
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Returns normalized Mean Absolute Difference (0.0 = identical, 1.0 = completely different).
        /// </summary>
        public static double ComputeChangeRatio(byte[]? before, byte[]? after)
        {
            if (before == null || after == null || before.Length != after.Length || before.Length == 0)
                return 1.0;

            long totalDiff = 0;
            for (int i = 0; i < before.Length; i++)
            {
                totalDiff += Math.Abs(before[i] - after[i]);
            }
            return totalDiff / (before.Length * 255.0);
        }

        public static string? CaptureMonitorBase64(Rectangle bounds, bool drawGrid = false, int maxWidth = 1280, long jpegQuality = 62L)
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
                    if (drawGrid)
                    {
                        DrawCoordinateGrid(finalBmp);
                    }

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

        /// <summary>
        /// Draws a crisp 10% normalized coordinate grid (0.1..0.9) plus fine top-edge markers (0.04, 0.08)
        /// directly onto the screenshot sent to Gemini when UIA has very few elements (e.g. Blender/Canvas apps).
        /// </summary>
        private static void DrawCoordinateGrid(Bitmap bmp)
        {
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = bmp.Width;
            int h = bmp.Height;

            using var majorPen = new Pen(Color.FromArgb(115, 56, 189, 248), 1f);
            using var minorPen = new Pen(Color.FromArgb(65, 250, 204, 21), 1f) { DashStyle = DashStyle.Dot };
            using var bgBrush = new SolidBrush(Color.FromArgb(185, 12, 14, 18));
            using var textBrush = new SolidBrush(Color.FromArgb(245, 125, 211, 252));
            using var warnBrush = new SolidBrush(Color.FromArgb(245, 253, 224, 71));
            using var font = new Font("Consolas", 9.5f, FontStyle.Bold);

            // Fine horizontal marker at y=0.04 (typical app menu bar right below Windows title bar)
            int yMenu = (int)Math.Round(h * 0.04);
            g.DrawLine(minorPen, 0, yMenu, w, yMenu);
            g.FillRectangle(bgBrush, w - 76, Math.Max(0, yMenu - 8), 74, 16);
            g.DrawString("y=0.04", font, warnBrush, w - 73, Math.Max(0, yMenu - 7));

            // 10% vertical & horizontal grid lines with crisp labels
            for (int i = 1; i <= 9; i++)
            {
                double norm = i / 10.0;
                string lbl = norm.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

                int x = (int)Math.Round(w * norm);
                g.DrawLine(majorPen, x, 0, x, h);
                g.FillRectangle(bgBrush, x - 14, 2, 28, 15);
                g.DrawString(lbl, font, textBrush, x - 12, 2);

                int y = (int)Math.Round(h * norm);
                g.DrawLine(majorPen, 0, y, w, y);
                g.FillRectangle(bgBrush, 2, y - 8, 28, 15);
                g.DrawString(lbl, font, textBrush, 4, y - 8);
            }
        }
    }
}
