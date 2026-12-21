using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AuraWindows.Core;

namespace AuraWindows.UI
{
    public partial class OverlayWindow : Window, IAgentUiCallback
    {
        private const int HotkeyToggleId = 9001;
        private const int HotkeyStopId = 9002;
        private const uint VkA = 0x41;
        private const uint VkS = 0x53;

        private readonly UiaScanner _scanner;
        private AgentEngine? _engine;
        private Action? _openSettingsAction;

        private HwndSource? _hwndSource;
        private IntPtr _hwnd;
        private readonly DispatcherTimer _orbTimer;
        private readonly DispatcherTimer _fgTrackerTimer;
        private readonly DispatcherTimer _toastTimer;

        private bool _running;
        private bool _thinking;
        private bool _pillOpen;
        private double _orbPhase;
        private double _bubbleXRatio = 0.5;
        private bool _isDragging;
        private bool _dragMoved;
        private Point _dragStartScreen;
        private double _dragStartLeft;

        private TaskCompletionSource<bool>? _pendingDialogTcs;

        public OverlayWindow(UiaScanner scanner)
        {
            InitializeComponent();
            _scanner = scanner;

            PromptInput.TextChanged += (_, _) =>
                PromptPlaceholder.Visibility = string.IsNullOrEmpty(PromptInput.Text) ? Visibility.Visible : Visibility.Collapsed;
            FollowUpInput.TextChanged += (_, _) =>
                FollowUpPlaceholder.Visibility = string.IsNullOrEmpty(FollowUpInput.Text) ? Visibility.Visible : Visibility.Collapsed;

            _orbTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(24) };
            _orbTimer.Tick += OrbTimer_Tick;

            _fgTrackerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
            _fgTrackerTimer.Tick += (_, _) => _scanner.TrackForegroundWindow();

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer.Stop();
                ToastBorder.Visibility = Visibility.Collapsed;
            };
        }

        public void AttachEngine(AgentEngine engine, Action openSettingsAction)
        {
            _engine = engine;
            _openSettingsAction = openSettingsAction;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);

            SetNoActivate(true);

            // Global Hotkeys: Alt+A (Toggle Prompt), Ctrl+Alt+S (Emergency Stop)
            NativeMethods.RegisterHotKey(_hwnd, HotkeyToggleId, NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, VkA);
            NativeMethods.RegisterHotKey(_hwnd, HotkeyStopId, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, VkS);

            ApplyConfig();
            _orbTimer.Start();
            _fgTrackerTimer.Start();
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            _orbTimer.Stop();
            _fgTrackerTimer.Stop();
            _toastTimer.Stop();
            if (_hwnd != IntPtr.Zero)
            {
                NativeMethods.UnregisterHotKey(_hwnd, HotkeyToggleId);
                NativeMethods.UnregisterHotKey(_hwnd, HotkeyStopId);
            }
            _hwndSource?.RemoveHook(WndProc);
        }

        private void SetNoActivate(bool noActivate)
        {
            if (_hwnd == IntPtr.Zero) return;
            int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            ex |= NativeMethods.WS_EX_TOOLWINDOW;
            if (noActivate) ex |= NativeMethods.WS_EX_NOACTIVATE;
            else ex &= ~NativeMethods.WS_EX_NOACTIVATE;
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);
        }

        public void ApplyConfig()
        {
            var cfg = AuraStorage.LoadConfig();
            _bubbleXRatio = Math.Clamp(cfg.BubbleXRatio, 0.08, 0.92);
            Visibility = cfg.AutoShowBubble ? Visibility.Visible : Visibility.Hidden;
            PositionOnPrimaryWorkArea();
        }

        public void ToggleBubbleVisibility()
        {
            var cfg = AuraStorage.LoadConfig();
            cfg.AutoShowBubble = !cfg.AutoShowBubble;
            AuraStorage.SaveConfig(cfg);
            ApplyConfig();
        }

        private void PositionOnPrimaryWorkArea()
        {
            var wa = SystemParameters.WorkArea;
            double targetCenterX = wa.Left + wa.Width * _bubbleXRatio;
            Left = Math.Clamp(targetCenterX - Width / 2.0, wa.Left + 8, wa.Right - Width - 8);
            Top = wa.Top + 4;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == HotkeyToggleId)
                {
                    TogglePromptPill();
                    handled = true;
                }
                else if (id == HotkeyStopId)
                {
                    _engine?.Stop();
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        private void OrbTimer_Tick(object? sender, EventArgs e)
        {
            if (Visibility != Visibility.Visible) return;
            double speed = _thinking ? 0.14 : (_running ? 0.08 : 0.04);
            _orbPhase += speed;

            double breath = Math.Sin(_orbPhase);
            double orbScale = 1.0 + breath * (_thinking ? 0.085 : (_running ? 0.055 : 0.03));
            double auraScale = 1.0 + Math.Cos(_orbPhase * 0.85) * (_thinking ? 0.18 : 0.10);

            OrbScale.ScaleX = orbScale;
            OrbScale.ScaleY = orbScale;
            AuraScale.ScaleX = auraScale;
            AuraScale.ScaleY = auraScale;

            // Smooth color pulse toward violet/cyan when thinking
            if (_thinking)
            {
                double mix = (Math.Sin(_orbPhase * 0.9) + 1.0) * 0.5;
                byte r = (byte)(56 + mix * 110);
                byte g = (byte)(189 - mix * 65);
                byte b = (byte)(248);
                OrbStop2.Color = Color.FromRgb(r, g, b);
                AuraStop1.Color = Color.FromArgb(165, r, g, b);
            }
            else
            {
                OrbStop2.Color = Color.FromRgb(56, 189, 248);
                AuraStop1.Color = Color.FromArgb(153, 125, 211, 252);
            }
        }

        public void TogglePromptPill(bool? forceOpen = null)
        {
            if (_running)
            {
                _engine?.Stop();
                return;
            }
            _pillOpen = forceOpen ?? !_pillOpen;
            if (_pillOpen)
            {
                _scanner.TrackForegroundWindow();
                Visibility = Visibility.Visible;
                ResultBorder.Visibility = Visibility.Collapsed;
                ToastBorder.Visibility = Visibility.Collapsed;
                PromptBorder.Visibility = Visibility.Visible;
                SetNoActivate(false);
                Activate();
                PromptInput.Focus();
            }
            else
            {
                PromptBorder.Visibility = Visibility.Collapsed;
                SetNoActivate(true);
            }
        }

        private void SubmitMainPrompt()
        {
            string goal = PromptInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(goal)) return;
            PromptInput.Text = "";
            TogglePromptPill(false);
            _engine?.Start(goal);
        }

        private void SubmitFollowUpPrompt()
        {
            string goal = FollowUpInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(goal)) return;
            FollowUpInput.Text = "";
            ResultBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
            _engine?.StartFollowUp(goal);
        }

        // --- Orb Drag & Click ---
        private void Orb_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDragging = true;
            _dragMoved = false;
            _dragStartScreen = PointToScreen(e.GetPosition(this));
            _dragStartLeft = Left;
            OrbContainer.CaptureMouse();
        }

        private void Orb_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDragging) return;
            var cur = PointToScreen(e.GetPosition(this));
            double dx = cur.X - _dragStartScreen.X;
            if (Math.Abs(dx) > 6) _dragMoved = true;
            if (_dragMoved)
            {
                var wa = SystemParameters.WorkArea;
                Left = Math.Clamp(_dragStartLeft + dx, wa.Left + 8, wa.Right - Width - 8);
            }
        }

        private void Orb_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging) return;
            _isDragging = false;
            OrbContainer.ReleaseMouseCapture();
            if (_dragMoved)
            {
                var wa = SystemParameters.WorkArea;
                _bubbleXRatio = Math.Clamp((Left + Width / 2.0 - wa.Left) / Math.Max(1.0, wa.Width), 0.08, 0.92);
                var cfg = AuraStorage.LoadConfig();
                cfg.BubbleXRatio = _bubbleXRatio;
                AuraStorage.SaveConfig(cfg);
            }
            else
            {
                if (_running) _engine?.Stop();
                else TogglePromptPill();
            }
        }

        private void Orb_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            _openSettingsAction?.Invoke();
        }

        // --- Input Events ---
        private void PromptInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; SubmitMainPrompt(); }
            else if (e.Key == Key.Escape) { e.Handled = true; TogglePromptPill(false); }
        }

        private void BtnSend_Click(object sender, RoutedEventArgs e) => SubmitMainPrompt();

        private async void BtnVoice_Click(object sender, RoutedEventArgs e)
        {
            // Triggers native Windows 11 Voice Typing (Win+H) right inside the focused prompt field!
            PromptInput.Focus();
            await Task.Delay(60);
            await InputController.SendHotkeyAsync("Win+H");
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e) => _engine?.Stop();

        private void FollowUpInput_GotFocus(object sender, RoutedEventArgs e)
        {
            SetNoActivate(false);
            Activate();
        }

        private void FollowUpInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; SubmitFollowUpPrompt(); }
            else if (e.Key == Key.Escape) { e.Handled = true; ResultBorder.Visibility = Visibility.Collapsed; SetNoActivate(true); }
        }

        private void BtnFollowUpSend_Click(object sender, RoutedEventArgs e) => SubmitFollowUpPrompt();

        private void BtnCopyResult_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(ResultText.Text))
            {
                try { Clipboard.SetText(ResultText.Text); } catch { }
                BtnCopyResult.Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252));
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
                t.Tick += (_, _) => { t.Stop(); BtnCopyResult.Foreground = new SolidColorBrush(Color.FromRgb(212, 212, 216)); };
                t.Start();
            }
        }

        private void BtnCloseResult_Click(object sender, RoutedEventArgs e)
        {
            ResultBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
        }

        private void ToastBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _toastTimer.Stop();
            ToastBorder.Visibility = Visibility.Collapsed;
        }

        private void BtnDialogAllow_Click(object sender, RoutedEventArgs e)
        {
            DialogBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
            _pendingDialogTcs?.TrySetResult(true);
            _pendingDialogTcs = null;
        }

        private void BtnDialogDeny_Click(object sender, RoutedEventArgs e)
        {
            DialogBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
            _pendingDialogTcs?.TrySetResult(false);
            _pendingDialogTcs = null;
        }

        // --- IAgentUiCallback Implementation (Thread-Safe via Dispatcher) ---
        public void OnHudUpdate(bool running, int round, int maxRounds, string message, string phase)
        {
            Dispatcher.Invoke(() =>
            {
                _running = running;
                _thinking = running && (phase == "thinking" || phase == "verifying");
                StopBadge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

                if (running)
                {
                    Visibility = Visibility.Visible;
                    PromptBorder.Visibility = Visibility.Collapsed;
                    ResultBorder.Visibility = Visibility.Collapsed;
                    ToastBorder.Visibility = Visibility.Collapsed;
                    _pillOpen = false;
                    SetNoActivate(true);

                    if (phase != "paused")
                    {
                        ThoughtStep.Text = maxRounds > 0 ? $"{round}/{maxRounds}" : $"#{round}";
                        if (!string.IsNullOrWhiteSpace(message)) ThoughtText.Text = message;
                        ThoughtBorder.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        ThoughtBorder.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    ThoughtBorder.Visibility = Visibility.Collapsed;
                    DialogBorder.Visibility = Visibility.Collapsed;
                    _pendingDialogTcs?.TrySetResult(false);
                    _pendingDialogTcs = null;
                }
            });
        }

        public void OnResult(string text, bool speak)
        {
            Dispatcher.Invoke(() =>
            {
                Visibility = Visibility.Visible;
                ThoughtBorder.Visibility = Visibility.Collapsed;
                ToastBorder.Visibility = Visibility.Collapsed;
                ResultText.Text = text;
                ResultBorder.Visibility = Visibility.Visible;
                SetNoActivate(false);
            });
            if (speak) InputController.SpeakAsync(text);
        }

        public void OnToast(string text, string type)
        {
            Dispatcher.Invoke(() =>
            {
                Visibility = Visibility.Visible;
                ToastText.Text = text;
                ToastText.Foreground = type switch
                {
                    "error" => new SolidColorBrush(Color.FromRgb(252, 165, 165)),
                    "success" => new SolidColorBrush(Color.FromRgb(167, 243, 208)),
                    _ => new SolidColorBrush(Color.FromRgb(250, 250, 250))
                };
                ToastBorder.Visibility = Visibility.Visible;
                _toastTimer.Stop();
                _toastTimer.Interval = TimeSpan.FromSeconds(type == "error" ? 7 : 4.5);
                _toastTimer.Start();
            });
        }

        public Task<bool> AskConfirmAsync(string prompt)
        {
            var tcs = new TaskCompletionSource<bool>();
            Dispatcher.Invoke(() =>
            {
                _pendingDialogTcs?.TrySetResult(false);
                _pendingDialogTcs = tcs;
                ThoughtBorder.Visibility = Visibility.Collapsed;
                DialogText.Text = prompt;
                BtnDialogAllow.Content = "Ausführen";
                BtnDialogDeny.Content = "Abbrechen";
                DialogBorder.Visibility = Visibility.Visible;
                SetNoActivate(false);
                Activate();
            });
            return tcs.Task;
        }

        public Task<bool> AskContinueAsync(string prompt)
        {
            var tcs = new TaskCompletionSource<bool>();
            Dispatcher.Invoke(() =>
            {
                _pendingDialogTcs?.TrySetResult(false);
                _pendingDialogTcs = tcs;
                ThoughtBorder.Visibility = Visibility.Collapsed;
                DialogText.Text = prompt;
                BtnDialogAllow.Content = "Weitermachen";
                BtnDialogDeny.Content = "Stoppen";
                DialogBorder.Visibility = Visibility.Visible;
                SetNoActivate(false);
                Activate();
            });
            return tcs.Task;
        }
    }
}
