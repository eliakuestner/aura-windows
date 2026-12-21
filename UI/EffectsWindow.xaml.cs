using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AuraWindows.Core;

namespace AuraWindows.UI
{
    public sealed class ThinkingFieldCanvas : FrameworkElement
    {
        private sealed class ClickRipple
        {
            public double X;
            public double Y;
            public double Progress; // 0..1
        }

        // Pre-allocated frozen brush buckets (cyan -> sky -> pearl-lavender across alpha steps) for smooth 0-GC rendering
        private const int HueBuckets = 6;
        private const int AlphaBuckets = 10;
        private static readonly SolidColorBrush[,] DotBrushes = new SolidColorBrush[HueBuckets, AlphaBuckets];

        static ThinkingFieldCanvas()
        {
            double[] hues = { 188, 196, 204, 214, 224, 238 };
            for (int hi = 0; hi < HueBuckets; hi++)
            {
                for (int ai = 0; ai < AlphaBuckets; ai++)
                {
                    byte alpha = (byte)Math.Clamp(((ai + 1) / (double)AlphaBuckets) * 145.0, 8, 175);
                    var b = new SolidColorBrush(LiquidOrbControl.HslToColor(hues[hi], 0.96, 0.88, alpha));
                    b.Freeze();
                    DotBrushes[hi, ai] = b;
                }
            }
        }

        private readonly List<ClickRipple> _ripples = new();

        public double MorphTime { get; set; }
        public double MorphOpacity { get; set; }
        public double OriginX { get; set; } = 960;
        public double OriginY { get; set; } = 54;

        public bool HasActiveRipples => _ripples.Count > 0;

        public void AddClickRipple(double localX, double localY)
        {
            _ripples.Add(new ClickRipple { X = localX, Y = localY, Progress = 0.0 });
            InvalidateVisual();
        }

        public void StepRipples()
        {
            for (int i = _ripples.Count - 1; i >= 0; i--)
            {
                _ripples[i].Progress += 0.065;
                if (_ripples[i].Progress >= 1.0) _ripples.RemoveAt(i);
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 10 || h <= 10) return;

            double masterAlpha = MorphOpacity;
            if (masterAlpha > 0.01)
            {
                double t = MorphTime;
                double ox = OriginX;
                double oy = OriginY;
                double maxR = Math.Sqrt(Math.Pow(Math.Max(ox, w - ox), 2) + h * h);

                // 1. 3 expanding organic wobbly liquid wave rings radiating from the orb
                for (int i = 0; i < 3; i++)
                {
                    double progress = (t * 0.22 + i / 3.0) % 1.0;
                    double baseRadius = progress * maxR * 1.12;
                    double envelope = Math.Sin(progress * Math.PI);
                    if (envelope < 0.03) continue;

                    byte outerStrokeA = (byte)Math.Clamp(envelope * 34.0 * masterAlpha, 0, 255);
                    byte innerStrokeA = (byte)Math.Clamp(envelope * 64.0 * masterAlpha, 0, 255);

                    var geom = new StreamGeometry();
                    using (var ctx = geom.Open())
                    {
                        const int segs = 56;
                        for (int s = 0; s <= segs; s++)
                        {
                            double ang = (s / (double)segs) * Math.PI * 2.0;
                            double wobble =
                                Math.Sin(ang * 3.0 + t * 1.4 + i * 2.1) * 30.0 +
                                Math.Cos(ang * 5.0 - t * 1.9 + i) * 17.0;
                            double r = Math.Max(0.0, baseRadius + wobble * envelope);
                            Point pt = new(ox + Math.Cos(ang) * r, oy + Math.Sin(ang) * r);
                            if (s == 0) ctx.BeginFigure(pt, isFilled: false, isClosed: true);
                            else ctx.LineTo(pt, isStroked: true, isSmoothJoin: true);
                        }
                    }
                    geom.Freeze();

                    // Wide soft glow band + luminous caustic crest
                    var glowPen = new Pen(new SolidColorBrush(Color.FromArgb(outerStrokeA, 125, 211, 252)), 44.0 * envelope + 12.0);
                    var crestPen = new Pen(new SolidColorBrush(Color.FromArgb(innerStrokeA, 224, 242, 254)), 10.0 * envelope + 2.5);
                    dc.DrawGeometry(null, glowPen, geom);
                    dc.DrawGeometry(null, crestPen, geom);
                }

                // 2. Organic 3D-warped undulating shimmer field (multi-octave liquid displacement, same math as overlay.js!)
                const double spacing = 42.0;
                int cols = (int)Math.Ceiling(w / spacing) + 1;
                int rows = (int)Math.Ceiling(h / spacing) + 1;

                for (int r = 0; r < rows; r++)
                {
                    double baseY = r * spacing;
                    for (int c = 0; c < cols; c++)
                    {
                        double baseX = c * spacing;
                        double dx = baseX - ox;
                        double dy = baseY - oy;
                        double dist = Math.Sqrt(dx * dx + dy * dy);
                        if (dist < 1.0) dist = 1.0;
                        double ang = Math.Atan2(dy, dx);

                        double radialWarp = dist + Math.Sin(ang * 3.0 + t * 1.2) * 38.0 + Math.Cos(ang * 2.0 - t * 0.9) * 24.0;
                        double w1 = Math.Sin(radialWarp * 0.014 - t * 2.6);
                        double w2 = Math.Cos(baseX * 0.009 + Math.Sin(baseY * 0.008 + t * 1.1) * 1.8 - t * 1.4);
                        double w3 = Math.Sin((baseX - baseY) * 0.006 + t * 1.5);
                        double height = w1 * 0.58 + w2 * 0.28 + w3 * 0.14;

                        if (height < 0.14) continue;

                        double pushRadial = height * 14.5;
                        double pushSwirl = w2 * 6.8;
                        double px = baseX + (dx / dist) * pushRadial - (dy / dist) * pushSwirl;
                        double py = baseY + (dy / dist) * pushRadial + (dx / dist) * pushSwirl;

                        double dotRadius = 1.1 + Math.Pow(height, 1.2) * 2.3;
                        double normAlpha = Math.Pow(height, 1.15) * masterAlpha;

                        int ai = Math.Clamp((int)(normAlpha * AlphaBuckets), 0, AlphaBuckets - 1);
                        int hi = Math.Clamp((int)(((w3 + 1.0) * 0.5) * HueBuckets), 0, HueBuckets - 1);

                        dc.DrawEllipse(DotBrushes[hi, ai], null, new Point(px, py), dotRadius, dotRadius);
                    }
                }
            }

            // 3. Expanding sky-blue luminous click ripples
            foreach (var rip in _ripples)
            {
                double ease = 1.0 - Math.Pow(1.0 - rip.Progress, 3.0);
                double rad = 8.0 + ease * 38.0;
                byte a = (byte)Math.Clamp((1.0 - rip.Progress) * 235.0, 0, 255);
                var haloPen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(a / 3), 56, 189, 248)), 7.0);
                var ringPen = new Pen(new SolidColorBrush(Color.FromArgb(a, 125, 211, 252)), 2.2);
                dc.DrawEllipse(null, haloPen, new Point(rip.X, rip.Y), rad, rad);
                dc.DrawEllipse(null, ringPen, new Point(rip.X, rip.Y), rad, rad);
            }
        }
    }

    public partial class EffectsWindow : Window
    {
        private readonly DispatcherTimer _animTimer;
        private bool _enabled = true;
        private bool _running;
        private bool _thinking;
        private double _edgeOpacity;
        private double _breathPhase;

        public EffectsWindow()
        {
            InitializeComponent();
            _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(28) };
            _animTimer.Tick += AnimTimer_Tick;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            ex |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, ex);

            // Hide effects overlay from Vision screenshots so Gemini always sees a crystal-clear desktop!
            NativeMethods.ExcludeFromCapture(hwnd);
            SyncBoundsToPrimary();
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            if (!enabled)
            {
                _running = false;
                _thinking = false;
                _edgeOpacity = 0;
                EdgeGlowLayer.Opacity = 0;
                FieldCanvas.MorphOpacity = 0;
                FieldCanvas.InvalidateVisual();
                _animTimer.Stop();
                Visibility = Visibility.Hidden;
            }
        }

        public void SyncBoundsToPrimary()
        {
            Left = 0;
            Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;
        }

        public void SetOrbOrigin(double dipX, double dipY)
        {
            FieldCanvas.OriginX = dipX - Left;
            FieldCanvas.OriginY = dipY - Top;
        }

        public void SetAgentState(bool running, bool thinking)
        {
            if (!_enabled) return;
            _running = running;
            _thinking = running && thinking;

            if (_running || FieldCanvas.MorphOpacity > 0.01 || FieldCanvas.HasActiveRipples)
            {
                SyncBoundsToPrimary();
                if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
                if (!_animTimer.IsEnabled) _animTimer.Start();
            }
        }

        public void TriggerClickRipple(int screenPxX, int screenPxY)
        {
            if (!_enabled) return;
            try
            {
                var source = PresentationSource.FromVisual(this);
                double dpiX = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
                double dpiY = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;
                double localX = screenPxX * dpiX - Left;
                double localY = screenPxY * dpiY - Top;
                if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
                FieldCanvas.AddClickRipple(localX, localY);
                if (!_animTimer.IsEnabled) _animTimer.Start();
            }
            catch { }
        }

        private void AnimTimer_Tick(object? sender, EventArgs e)
        {
            _breathPhase += 0.065;

            // Smooth fade for inward screen-edge glow
            double targetEdge = _running ? (0.76 + Math.Sin(_breathPhase) * 0.22) : 0.0;
            _edgeOpacity += (targetEdge - _edgeOpacity) * (_running ? 0.12 : 0.08);
            EdgeGlowLayer.Opacity = Math.Clamp(_edgeOpacity, 0.0, 1.0);

            // Smooth fade for wabernder 3D thinking wave field
            double targetMorph = _thinking ? 1.0 : 0.0;
            FieldCanvas.MorphOpacity += (targetMorph - FieldCanvas.MorphOpacity) * (_thinking ? 0.08 : 0.055);
            if (FieldCanvas.MorphOpacity > 0.008)
            {
                FieldCanvas.MorphTime += 0.036;
            }
            else
            {
                FieldCanvas.MorphOpacity = 0.0;
            }

            FieldCanvas.StepRipples();
            FieldCanvas.InvalidateVisual();

            // Stop timer & hide completely when all animations have faded out (0% idle CPU!)
            if (!_running && !_thinking && _edgeOpacity < 0.01 && FieldCanvas.MorphOpacity < 0.01 && !FieldCanvas.HasActiveRipples)
            {
                _edgeOpacity = 0.0;
                EdgeGlowLayer.Opacity = 0.0;
                _animTimer.Stop();
                Visibility = Visibility.Hidden;
            }
        }
    }
}
