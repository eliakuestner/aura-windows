using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace AuraWindows.UI
{
    /// <summary>
    /// Renders the 4-layer volumetric organic morphing liquid orb PLUS a top-edge liquid meniscus wave
    /// so the orb flows organically downward out of the top screen edge (and flows back up when hiding).
    /// Also reacts smoothly to live microphone audio levels and paused state.
    /// </summary>
    public sealed class LiquidOrbControl : Canvas
    {
        private readonly Path _layerWaveNeck;
        private readonly Path _layerOuter;
        private readonly Path _layerMid;
        private readonly Path _layerAccent;
        private readonly Path _layerCore;

        private readonly LinearGradientBrush _brushWaveNeck;
        private readonly RadialGradientBrush _brushOuter;
        private readonly RadialGradientBrush _brushMid;
        private readonly RadialGradientBrush _brushAccent;
        private readonly RadialGradientBrush _brushCore;

        private double _orbTime;
        private double _thinkBlend;
        private double _listenBlend;
        private double _pauseBlend;
        private double _audioLevelTarget;
        private double _audioLevelSmooth;
        private double _revealProgress; // 0 = hidden in top edge, 1 = fully floated out

        private bool _isRunning;
        private bool _isThinking;
        private bool _isPaused;
        private bool _isListening;

        public double RevealProgress
        {
            get => _revealProgress;
            set => _revealProgress = Math.Clamp(value, 0.0, 1.0);
        }

        public LiquidOrbControl()
        {
            Width = 220;
            Height = 112;
            Background = Brushes.Transparent;
            ClipToBounds = false;

            _brushWaveNeck = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0.0),
                EndPoint = new Point(0.5, 1.0)
            };
            _brushWaveNeck.GradientStops.Add(new GradientStop(Color.FromArgb(225, 125, 211, 252), 0.0));
            _brushWaveNeck.GradientStops.Add(new GradientStop(Color.FromArgb(190, 56, 189, 248), 0.52));
            _brushWaveNeck.GradientStops.Add(new GradientStop(Color.FromArgb(120, 99, 102, 241), 1.0));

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

            _layerWaveNeck = new Path
            {
                Fill = _brushWaveNeck,
                IsHitTestVisible = false,
                Effect = new BlurEffect { Radius = 11.0, KernelType = KernelType.Gaussian }
            };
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

            Children.Add(_layerWaveNeck);
            Children.Add(_layerOuter);
            Children.Add(_layerMid);
            Children.Add(_layerAccent);
            Children.Add(_layerCore);

            StepFrame();
        }

        public void SetState(bool running, bool thinking, bool paused, bool listening)
        {
            _isRunning = running;
            _isThinking = thinking && !paused;
            _isPaused = paused;
            _isListening = listening;
        }

        public void SetAudioLevel(double level)
        {
            _audioLevelTarget = Math.Clamp(level, 0.0, 1.0);
        }

        public void StepFrame()
        {
            _thinkBlend += ((_isThinking ? 1.0 : 0.0) - _thinkBlend) * 0.07;
            _listenBlend += ((_isListening ? 1.0 : 0.0) - _listenBlend) * 0.12;
            _pauseBlend += ((_isPaused ? 1.0 : 0.0) - _pauseBlend) * 0.08;
            _audioLevelSmooth += (_audioLevelTarget - _audioLevelSmooth) * 0.24;

            double speed = _isPaused
                ? 0.015
                : (0.024 + (_isRunning ? 0.024 : 0.0) + _thinkBlend * 0.064 + _listenBlend * (0.045 + _audioLevelSmooth * 0.08));
            _orbTime += speed;
            double t = _orbTime;

            double p = _revealProgress;
            if (p <= 0.004)
            {
                _layerWaveNeck.Visibility = Visibility.Collapsed;
                _layerOuter.Visibility = Visibility.Collapsed;
                _layerMid.Visibility = Visibility.Collapsed;
                _layerAccent.Visibility = Visibility.Collapsed;
                _layerCore.Visibility = Visibility.Collapsed;
                return;
            }

            _layerOuter.Visibility = Visibility.Visible;
            _layerMid.Visibility = Visibility.Visible;
            _layerAccent.Visibility = Visibility.Visible;
            _layerCore.Visibility = Visibility.Visible;

            // Smooth organic ease-out with slight liquid overshoot when emerging from top screen bezel
            double easeOut = 1.0 - Math.Pow(1.0 - p, 3.0);
            double overshoot = Math.Sin(p * Math.PI) * (p > 0.55 ? 4.5 : 0.0);

            double cx = Width * 0.5;
            double restCy = 56.0;
            double cy = -26.0 + (restCy + 26.0) * easeOut + overshoot;

            // Scale factor grows organically as droplet pours down from top bezel + pulses with voice/thinking
            double revealScale = 0.52 + 0.48 * easeOut;
            double voicePulse = _listenBlend * _audioLevelSmooth * 0.26;
            double breathe = Math.Sin(t * 1.15) * (_isThinking ? 0.085 : (_isRunning ? 0.05 : 0.026));
            double totalScale = revealScale * (1.0 + breathe + voicePulse);

            // Dynamic hues: Cyan/Sky -> Violet when thinking -> Vibrant Aqua/Pink-Violet when listening -> Soft Amber/Sky when paused
            double hueShift =
                _thinkBlend * (Math.Sin(t * 0.85) * 52.0 + 44.0) +
                _listenBlend * (Math.Sin(t * 1.6) * 42.0 + 92.0) -
                _pauseBlend * 145.0;

            double h1 = 198.0 + hueShift;
            double h2 = 224.0 + hueShift * 1.12;
            double h3 = 268.0 + Math.Sin(t * 0.9) * 28.0 + _listenBlend * 52.0 - _pauseBlend * 180.0;
            double wobble = (5.0 + (_isRunning ? 1.8 : 0.0) + _thinkBlend * 3.2 + _listenBlend * (2.6 + _audioLevelSmooth * 6.5)) * totalScale;

            // Top-Edge Liquid Meniscus Wave (bulges smoothly down from y=0 as orb emerges/retracts, then pinches off!)
            double neckStrength = Math.Sin(Math.Clamp(p, 0.0, 1.0) * Math.PI);
            // Keep a very subtle atmospheric glow kiss at the top edge even at p=1 when thinking/listening
            double edgeKiss = (_thinkBlend * 0.22 + _listenBlend * 0.28) * easeOut;
            double waveFactor = Math.Max(neckStrength, edgeKiss);

            if (waveFactor > 0.03)
            {
                _layerWaveNeck.Visibility = Visibility.Visible;
                double waveDepth = (cy + 14.0) * Math.Pow(neckStrength, 0.72) + edgeKiss * 22.0;
                double spreadHalfW = 92.0 * (1.0 - p * 0.42) + Math.Sin(t * 1.8) * 6.0;
                _layerWaveNeck.Data = BuildTopWaveMeniscus(cx, spreadHalfW, Math.Max(6.0, waveDepth), t);
                byte aTop = (byte)Math.Clamp(waveFactor * 230.0, 0, 235);
                byte aMid = (byte)Math.Clamp(waveFactor * 185.0, 0, 200);
                byte aBot = (byte)Math.Clamp(waveFactor * 115.0, 0, 140);
                _brushWaveNeck.GradientStops[0].Color = HslToColor(h1, 0.95, 0.76, aTop);
                _brushWaveNeck.GradientStops[1].Color = HslToColor(h2, 0.92, 0.60, aMid);
                _brushWaveNeck.GradientStops[2].Color = HslToColor(h3, 0.88, 0.56, aBot);
            }
            else
            {
                _layerWaveNeck.Visibility = Visibility.Collapsed;
            }

            double alphaFade = Math.Clamp(p * 1.65, 0.0, 1.0);

            // Layer 1: Soft diffused outer mist blob
            _layerOuter.Data = BuildBlobGeometry(cx, cy, 29.0 * totalScale, t * 0.92, 0.0, wobble * 1.15);
            _brushOuter.GradientOrigin = new Point(0.5 + Math.Cos(t * 0.7) * 0.14, 0.5 + Math.Sin(t * 0.8) * 0.14);
            _brushOuter.GradientStops[0].Color = HslToColor(h1, 0.95, 0.72, (byte)(235 * alphaFade));
            _brushOuter.GradientStops[1].Color = HslToColor(h2, 0.90, 0.56, (byte)(200 * alphaFade));
            _brushOuter.GradientStops[2].Color = HslToColor(h3, 0.88, 0.52, 0);

            // Layer 2: Counter-morphing liquid body
            _layerMid.Data = BuildBlobGeometry(cx, cy, 23.5 * totalScale, t * 1.12, 2.2, wobble * 0.95);
            _brushMid.GradientOrigin = new Point(0.5 + Math.Sin(t * 1.1) * 0.18, 0.5 + Math.Cos(t * 0.95) * 0.16);
            _brushMid.GradientStops[0].Color = HslToColor(186.0 + hueShift * 0.8, 1.0, 0.88, (byte)(242 * alphaFade));
            _brushMid.GradientStops[1].Color = HslToColor(h1, 0.94, 0.64, (byte)(214 * alphaFade));
            _brushMid.GradientStops[2].Color = HslToColor(h3, 0.90, 0.62, (byte)(32 * alphaFade));

            // Layer 3: Drifting aurora accent lobe
            _layerAccent.Data = BuildBlobGeometry(cx, cy, 18.5 * totalScale, t * 1.38, 4.4, wobble * 1.05);
            _brushAccent.GradientOrigin = new Point(0.5 + Math.Cos(t * 1.3 + 1.5) * 0.22, 0.5 + Math.Sin(t * 1.15 + 2.4) * 0.20);
            byte accentAlpha = (byte)Math.Clamp((0.55 + _thinkBlend * 0.36 + _listenBlend * 0.35) * 255.0 * alphaFade, 0, 255);
            _brushAccent.GradientStops[0].Color = HslToColor(h3, 0.94, 0.78, accentAlpha);
            _brushAccent.GradientStops[1].Color = HslToColor(h3, 0.90, 0.60, 0);

            // Layer 4: Luminous inner core
            _layerCore.Data = BuildBlobGeometry(cx, cy, 12.8 * totalScale * (1.0 + voicePulse * 0.45), t * 1.25, 1.1, wobble * 0.55);
            _brushCore.GradientStops[0].Color = Color.FromArgb((byte)(238 * alphaFade), 255, 255, 255);
            _brushCore.GradientStops[1].Color = HslToColor(h1, 1.0, 0.88, (byte)(145 * alphaFade));
            _brushCore.GradientStops[2].Color = HslToColor(h1, 0.95, 0.70, 0);
        }

        private static StreamGeometry BuildTopWaveMeniscus(double cx, double halfWidth, double depth, double t)
        {
            double leftX = cx - halfWidth;
            double rightX = cx + halfWidth;
            double sway = Math.Sin(t * 2.1) * 5.0;

            var geom = new StreamGeometry();
            using (var ctx = geom.Open())
            {
                ctx.BeginFigure(new Point(leftX, -4.0), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(rightX, -4.0), isStroked: false, isSmoothJoin: false);
                ctx.BezierTo(
                    new Point(cx + halfWidth * 0.52, 0.0),
                    new Point(cx + halfWidth * 0.34 + sway, depth),
                    new Point(cx + sway * 0.5, depth),
                    isStroked: false,
                    isSmoothJoin: true);
                ctx.BezierTo(
                    new Point(cx - halfWidth * 0.34 + sway, depth),
                    new Point(cx - halfWidth * 0.52, 0.0),
                    new Point(leftX, -4.0),
                    isStroked: false,
                    isSmoothJoin: true);
            }
            geom.Freeze();
            return geom;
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
                double r = Math.Max(2.0, baseR + deform);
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
