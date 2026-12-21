using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace AuraWindows.UI
{
    /// <summary>
    /// Renders the exact 4-layer volumetric organic morphing liquid orb from the AURA browser extension:
    /// multi-harmonic polar deformation -> Catmull-Rom cubic Bezier closed blobs -> feathered GPU BlurEffect.
    /// Zero hard circular clipping!
    /// </summary>
    public sealed class LiquidOrbControl : Canvas
    {
        private readonly Path _layerOuter;
        private readonly Path _layerMid;
        private readonly Path _layerAccent;
        private readonly Path _layerCore;

        private readonly RadialGradientBrush _brushOuter;
        private readonly RadialGradientBrush _brushMid;
        private readonly RadialGradientBrush _brushAccent;
        private readonly RadialGradientBrush _brushCore;

        private readonly RotateTransform _wholeRotate = new(0);
        private readonly ScaleTransform _wholeScale = new(1, 1);

        private double _orbTime;
        private double _thinkBlend;
        private bool _isRunning;
        private bool _isThinking;

        public LiquidOrbControl()
        {
            Width = 104;
            Height = 104;
            Background = Brushes.Transparent;
            ClipToBounds = false;

            RenderTransformOrigin = new Point(0.5, 0.5);
            var tg = new TransformGroup();
            tg.Children.Add(_wholeScale);
            tg.Children.Add(_wholeRotate);
            RenderTransform = tg;

            _brushOuter = new RadialGradientBrush { RadiusX = 0.62, RadiusY = 0.62 };
            _brushOuter.GradientStops.Add(new GradientStop(Color.FromArgb(235, 115, 212, 252), 0.0));
            _brushOuter.GradientStops.Add(new GradientStop(Color.FromArgb(198, 52, 132, 246), 0.55));
            _brushOuter.GradientStops.Add(new GradientStop(Color.FromArgb(0, 118, 60, 232), 1.0));

            _brushMid = new RadialGradientBrush { RadiusX = 0.60, RadiusY = 0.60 };
            _brushMid.GradientStops.Add(new GradientStop(Color.FromArgb(242, 195, 246, 255), 0.0));
            _brushMid.GradientStops.Add(new GradientStop(Color.FromArgb(214, 78, 195, 250), 0.50));
            _brushMid.GradientStops.Add(new GradientStop(Color.FromArgb(30, 145, 92, 245), 1.0));

            _brushAccent = new RadialGradientBrush { RadiusX = 0.58, RadiusY = 0.58 };
            _brushAccent.GradientStops.Add(new GradientStop(Color.FromArgb(160, 185, 140, 255), 0.0));
            _brushAccent.GradientStops.Add(new GradientStop(Color.FromArgb(0, 150, 85, 245), 1.0));

            _brushCore = new RadialGradientBrush { GradientOrigin = new Point(0.42, 0.40), Center = new Point(0.48, 0.48), RadiusX = 0.55, RadiusY = 0.55 };
            _brushCore.GradientStops.Add(new GradientStop(Color.FromArgb(238, 255, 255, 255), 0.0));
            _brushCore.GradientStops.Add(new GradientStop(Color.FromArgb(145, 196, 238, 255), 0.62));
            _brushCore.GradientStops.Add(new GradientStop(Color.FromArgb(0, 100, 205, 252), 1.0));

            _layerOuter = new Path
            {
                Fill = _brushOuter,
                IsHitTestVisible = false,
                Effect = new BlurEffect { Radius = 13.5, KernelType = KernelType.Gaussian }
            };
            _layerMid = new Path
            {
                Fill = _brushMid,
                IsHitTestVisible = false,
                Effect = new BlurEffect { Radius = 6.5, KernelType = KernelType.Gaussian }
            };
            _layerAccent = new Path
            {
                Fill = _brushAccent,
                IsHitTestVisible = false,
                Effect = new BlurEffect { Radius = 6.0, KernelType = KernelType.Gaussian }
            };
            _layerCore = new Path
            {
                Fill = _brushCore,
                IsHitTestVisible = false,
                Effect = new BlurEffect { Radius = 4.0, KernelType = KernelType.Gaussian }
            };

            Children.Add(_layerOuter);
            Children.Add(_layerMid);
            Children.Add(_layerAccent);
            Children.Add(_layerCore);

            StepFrame();
        }

        public void SetState(bool running, bool thinking)
        {
            _isRunning = running;
            _isThinking = thinking;
        }

        public void StepFrame()
        {
            double targetThink = _isThinking ? 1.0 : 0.0;
            _thinkBlend += (targetThink - _thinkBlend) * 0.065;

            double speed = 0.024 + (_isRunning ? 0.026 : 0.0) + _thinkBlend * 0.068;
            _orbTime += speed;
            double t = _orbTime;

            double cx = Width * 0.5;
            double cy = Height * 0.5;

            // Subtle organic breathing & tilt
            double scaleAmp = _isThinking ? 0.09 : (_isRunning ? 0.055 : 0.025);
            double s = 1.0 + Math.Sin(t * 1.15) * scaleAmp;
            _wholeScale.ScaleX = s;
            _wholeScale.ScaleY = s;
            _wholeRotate.Angle = Math.Sin(t * 0.8) * (_isThinking ? 4.5 : (_isRunning ? 2.5 : 1.2));

            double hueShift = _thinkBlend * (Math.Sin(t * 0.85) * 52.0 + 44.0);
            double h1 = 198.0 + hueShift;
            double h2 = 224.0 + hueShift * 1.25;
            double h3 = 268.0 + Math.Sin(t * 0.9) * 28.0;
            double wobble = 5.4 + (_isRunning ? 1.9 : 0.0) + _thinkBlend * 3.4;

            // Update Layer 1: Soft diffused outer mist blob
            _layerOuter.Data = BuildBlobGeometry(cx, cy, 29.0, t * 0.92, 0.0, wobble * 1.15);
            _brushOuter.GradientOrigin = new Point(0.5 + Math.Cos(t * 0.7) * 0.14, 0.5 + Math.Sin(t * 0.8) * 0.14);
            _brushOuter.GradientStops[0].Color = HslToColor(h1, 0.95, 0.72, 235);
            _brushOuter.GradientStops[1].Color = HslToColor(h2, 0.90, 0.56, 200);
            _brushOuter.GradientStops[2].Color = HslToColor(h3, 0.88, 0.52, 0);

            // Update Layer 2: Counter-morphing liquid body
            _layerMid.Data = BuildBlobGeometry(cx, cy, 23.5, t * 1.12, 2.2, wobble * 0.95);
            _brushMid.GradientOrigin = new Point(0.5 + Math.Sin(t * 1.1) * 0.18, 0.5 + Math.Cos(t * 0.95) * 0.16);
            _brushMid.GradientStops[0].Color = HslToColor(186.0 + hueShift * 0.8, 1.0, 0.88, 242);
            _brushMid.GradientStops[1].Color = HslToColor(h1, 0.94, 0.64, 214);
            _brushMid.GradientStops[2].Color = HslToColor(h3, 0.90, 0.62, 32);

            // Update Layer 3: Drifting violet/cyan aurora accent lobe
            _layerAccent.Data = BuildBlobGeometry(cx, cy, 18.5, t * 1.38, 4.4, wobble * 1.05);
            _brushAccent.GradientOrigin = new Point(0.5 + Math.Cos(t * 1.3 + 1.5) * 0.22, 0.5 + Math.Sin(t * 1.15 + 2.4) * 0.20);
            byte accentAlpha = (byte)Math.Clamp((0.55 + _thinkBlend * 0.38) * 255.0, 0, 255);
            _brushAccent.GradientStops[0].Color = HslToColor(h3, 0.94, 0.78, accentAlpha);
            _brushAccent.GradientStops[1].Color = HslToColor(h3, 0.90, 0.60, 0);

            // Update Layer 4: Soft luminous inner core (living light)
            _layerCore.Data = BuildBlobGeometry(cx, cy, 12.8, t * 1.25, 1.1, wobble * 0.55);
            _brushCore.GradientStops[1].Color = HslToColor(h1, 1.0, 0.88, 145);
            _brushCore.GradientStops[2].Color = HslToColor(h1, 0.95, 0.70, 0);
        }

        private static StreamGeometry BuildBlobGeometry(double cx, double cy, double baseR, double t, double phaseOffset, double wobbleAmp)
        {
            const int N = 12;
            Span<Point> pts = stackalloc Point[N];

            for (int i = 0; i < N; i++)
            {
                double a = (i / (double)N) * Math.PI * 2.0;
                double deform =
                    Math.Sin(a * 2.0 + t * 1.15 + phaseOffset) * (wobbleAmp * 0.55) +
                    Math.Cos(a * 3.0 - t * 1.45 + phaseOffset * 1.7) * (wobbleAmp * 0.35) +
                    Math.Sin(a * 5.0 + t * 0.85 - phaseOffset) * (wobbleAmp * 0.18);
                double r = baseR + deform;
                pts[i] = new Point(cx + Math.Cos(a) * r, cy + Math.Sin(a) * r);
            }

            var geom = new StreamGeometry();
            using (var ctx = geom.Open())
            {
                ctx.BeginFigure(pts[0], isFilled: true, isClosed: true);
                for (int i = 0; i < N; i++)
                {
                    Point p0 = pts[(i - 1 + N) % N];
                    Point p1 = pts[i];
                    Point p2 = pts[(i + 1) % N];
                    Point p3 = pts[(i + 2) % N];

                    Point cp1 = new(p1.X + (p2.X - p0.X) / 6.0, p1.Y + (p2.Y - p0.Y) / 6.0);
                    Point cp2 = new(p2.X - (p3.X - p1.X) / 6.0, p2.Y - (p3.Y - p1.Y) / 6.0);
                    ctx.BezierTo(cp1, cp2, p2, isStroked: false, isSmoothJoin: true);
                }
            }
            geom.Freeze();
            return geom;
        }

        public static Color HslToColor(double hDeg, double s, double l, byte a)
        {
            double h = ((hDeg % 360.0) + 360.0) % 360.0 / 360.0;
            double r, g, b;
            if (s <= 0.0001)
            {
                r = g = b = l;
            }
            else
            {
                double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
                double p = 2.0 * l - q;
                r = HueToRgb(p, q, h + 1.0 / 3.0);
                g = HueToRgb(p, q, h);
                b = HueToRgb(p, q, h - 1.0 / 3.0);
            }
            return Color.FromArgb(a, (byte)Math.Clamp(r * 255.0, 0, 255), (byte)Math.Clamp(g * 255.0, 0, 255), (byte)Math.Clamp(b * 255.0, 0, 255));
        }

        private static double HueToRgb(double p, double q, double t)
        {
            if (t < 0.0) t += 1.0;
            if (t > 1.0) t -= 1.0;
            if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
            return p;
        }
    }
}
