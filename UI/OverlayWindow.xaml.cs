using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
        private readonly NativeAudioRecorder _recorder = new();
        private EffectsWindow? _effectsWindow;
        private AgentEngine? _engine;
        private Action? _openSettingsAction;

        private HwndSource? _hwndSource;
        private IntPtr _hwnd;
        private readonly DispatcherTimer _orbTimer;
        private readonly DispatcherTimer _fgTrackerTimer;
        private readonly DispatcherTimer _toastTimer;

        private bool _alwaysShowOrb;
        private bool _running;
        private bool _thinking;
        private bool _userPaused;
        private bool _pillOpen;
        private bool _isListening;

        private double _revealProgress;
        private double _revealTarget;
        private double _bubbleXRatio = 0.5;
        private bool _isDragging;
        private bool _dragMoved;
        private Point _dragStartScreen;
        private double _dragStartLeft;

        private TaskCompletionSource<bool>? _pendingDialogTcs;
        private TaskCompletionSource<string?>? _pendingAskUserTcs;
        private TaskCompletionSource<bool>? _pendingHandoverTcs;

        public OverlayWindow(UiaScanner scanner)
        {
            InitializeComponent();
            _scanner = scanner;

            PromptInput.TextChanged += (_, _) =>
                PromptPlaceholder.Visibility = string.IsNullOrEmpty(PromptInput.Text) ? Visibility.Visible : Visibility.Collapsed;
            FollowUpInput.TextChanged += (_, _) =>
                FollowUpPlaceholder.Visibility = string.IsNullOrEmpty(FollowUpInput.Text) ? Visibility.Visible : Visibility.Collapsed;
            InterjectionInput.TextChanged += (_, _) =>
                InterjectionPlaceholder.Visibility = string.IsNullOrEmpty(InterjectionInput.Text) ? Visibility.Visible : Visibility.Collapsed;
            AskUserInput.TextChanged += (_, _) =>
                AskUserPlaceholder.Visibility = string.IsNullOrEmpty(AskUserInput.Text) ? Visibility.Visible : Visibility.Collapsed;

            _recorder.OnAudioLevel += level =>
            {
                Dispatcher.BeginInvoke(() => LiquidOrb.SetAudioLevel(level));
            };

            _orbTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(22) };
            _orbTimer.Tick += OrbTimer_Tick;

            _fgTrackerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
            _fgTrackerTimer.Tick += (_, _) => _scanner.TrackForegroundWindow();

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
            _toastTimer.Tick += (_, _) =>
            {
                _toastTimer.Stop();
                ToastBorder.Visibility = Visibility.Collapsed;
                CheckAutoHideOverlay();
            };
        }

        public void AttachEngine(AgentEngine engine, Action openSettingsAction, EffectsWindow effectsWindow)
        {
            _engine = engine;
            _openSettingsAction = openSettingsAction;
            _effectsWindow = effectsWindow;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);

            SetNoActivate(true);
            NativeMethods.ExcludeFromCapture(_hwnd);

            NativeMethods.RegisterHotKey(_hwnd, HotkeyToggleId, NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, VkA);
            NativeMethods.RegisterHotKey(_hwnd, HotkeyStopId, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, VkS);

            ApplyConfig();
            _fgTrackerTimer.Start();
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            _orbTimer.Stop();
            _fgTrackerTimer.Stop();
            _toastTimer.Stop();
            _recorder.Dispose();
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
            _alwaysShowOrb = cfg.AlwaysShowOrb;
            _bubbleXRatio = Math.Clamp(cfg.BubbleXRatio, 0.08, 0.92);
            _effectsWindow?.SetEnabled(cfg.ScreenEffectsEnabled);
            PositionFlushAtTopEdge();

            if (_alwaysShowOrb || IsAnySurfaceActive())
            {
                RevealOverlay();
            }
            else
            {
                _revealProgress = 0.0;
                _revealTarget = 0.0;
                LiquidOrb.RevealProgress = 0.0;
                Visibility = Visibility.Hidden;
                _orbTimer.Stop();
            }
        }

        public void ToggleAlwaysShowOrb()
        {
            var cfg = AuraStorage.LoadConfig();
            cfg.AlwaysShowOrb = !cfg.AlwaysShowOrb;
            AuraStorage.SaveConfig(cfg);
            ApplyConfig();
        }

        private bool IsAnySurfaceActive()
        {
            return _running
                || _pillOpen
                || _isListening
                || ResultBorder.Visibility == Visibility.Visible
                || ToastBorder.Visibility == Visibility.Visible
                || DialogBorder.Visibility == Visibility.Visible
                || AskUserBorder.Visibility == Visibility.Visible
                || HandoverBorder.Visibility == Visibility.Visible;
        }

        private void RevealOverlay()
        {
            PositionFlushAtTopEdge();
            _revealTarget = 1.0;
            if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
            if (!_orbTimer.IsEnabled) _orbTimer.Start();
        }

        private void CheckAutoHideOverlay()
        {
            if (_alwaysShowOrb || IsAnySurfaceActive()) return;
            _revealTarget = 0.0;
            if (!_orbTimer.IsEnabled && Visibility == Visibility.Visible) _orbTimer.Start();
        }

        private void SyncEffectsOrigin()
        {
            _effectsWindow?.SetOrbOrigin(Left + Width / 2.0, Top + 54.0);
        }

        private void PositionFlushAtTopEdge()
        {
            var wa = SystemParameters.WorkArea;
            double targetCenterX = wa.Left + wa.Width * _bubbleXRatio;
            Left = Math.Clamp(targetCenterX - Width / 2.0, wa.Left + 8, wa.Right - Width - 8);
            // Flush with top monitor edge so the liquid wave bulges seamlessly from the bezel!
            Top = wa.Top;
            SyncEffectsOrigin();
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
                    _recorder.StopEarly();
                    _engine?.Stop();
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        private void OrbTimer_Tick(object? sender, EventArgs e)
        {
            double diff = _revealTarget - _revealProgress;
            double stepRate = _revealTarget > _revealProgress ? 0.14 : 0.16;
            if (Math.Abs(diff) < 0.008)
                _revealProgress = _revealTarget;
            else
                _revealProgress += diff * stepRate;

            LiquidOrb.RevealProgress = _revealProgress;
            LiquidOrb.SetState(_running, _thinking, _userPaused, _isListening);
            LiquidOrb.StepFrame();

            // Synchronize SurfaceStack entrance/exit smoothly with the top-edge liquid wave!
            double surfAlpha = Math.Clamp((_revealProgress - 0.25) / 0.75, 0.0, 1.0);
            SurfaceStack.Opacity = surfAlpha;
            SurfaceSlide.Y = (1.0 - surfAlpha) * -18.0;

            if (_revealTarget <= 0.0 && _revealProgress <= 0.005)
            {
                _revealProgress = 0.0;
                LiquidOrb.RevealProgress = 0.0;
                Visibility = Visibility.Hidden;
                _orbTimer.Stop();
            }
        }

        public void TogglePromptPill(bool? forceOpen = null)
        {
            if (_running)
            {
                // When Alt+A is pressed during a run, toggle Pause/Zwischenruf!
                if (_engine?.IsPaused == true) _engine.Resume();
                else _engine?.Pause();
                return;
            }

            _pillOpen = forceOpen ?? !_pillOpen;
            if (_pillOpen)
            {
                _scanner.TrackForegroundWindow();
                ResultBorder.Visibility = Visibility.Collapsed;
                ToastBorder.Visibility = Visibility.Collapsed;
                PromptBorder.Visibility = Visibility.Visible;
                RevealOverlay();
                SetNoActivate(false);
                Activate();
                PromptInput.Focus();
            }
            else
            {
                _recorder.StopEarly();
                PromptBorder.Visibility = Visibility.Collapsed;
                SetNoActivate(true);
                CheckAutoHideOverlay();
            }
        }

        private void SubmitMainPrompt()
        {
            string goal = PromptInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(goal)) return;
            _recorder.StopEarly();
            PromptInput.Text = "";
            _pillOpen = false;
            PromptBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
            _engine?.Start(goal);
        }

        private void SubmitFollowUpPrompt()
        {
            string goal = FollowUpInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(goal)) return;
            _recorder.StopEarly();
            FollowUpInput.Text = "";
            ResultBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
            _engine?.StartFollowUp(goal);
        }

        private void SubmitInterjection()
        {
            string text = InterjectionInput.Text.Trim();
            _recorder.StopEarly();
            InterjectionInput.Text = "";
            if (string.IsNullOrWhiteSpace(text))
            {
                _engine?.Resume();
            }
            else
            {
                _engine?.InjectInterjectionAndResume(text);
            }
        }

        // --- Native Clean Voice Recording (Win32 winmm.dll -> Gemini Audio Transcription, zero Win+H popup!) ---
        private async Task ToggleNativeVoiceAsync(TextBox targetBox, TextBlock placeholder, Button micBtn, Action onCompleteSubmit)
        {
            if (_isListening)
            {
                _recorder.StopEarly();
                return;
            }

            var cfg = AuraStorage.LoadConfig();
            bool hasCli = CliBackend.DetectCliPath("agy") != null || CliBackend.DetectCliPath("gemini") != null;
            if (string.IsNullOrWhiteSpace(cfg.ApiKey) && !hasCli)
            {
                OnToast("Kein API-Key und keine lokale CLI ('agy'/'gemini') gefunden – bitte Einstellungen prüfen.", "error");
                return;
            }

            string origPlaceholder = placeholder.Text;
            _isListening = true;
            micBtn.Background = new SolidColorBrush(Color.FromRgb(239, 68, 68));
            micBtn.Foreground = Brushes.White;
            if (string.IsNullOrEmpty(targetBox.Text)) placeholder.Text = "Höre zu… (klicken zum Stoppen)";
            RevealOverlay();

            try
            {
                byte[]? wav = await _recorder.RecordWavAsync();
                _isListening = false;
                ResetMicButtonStyle(micBtn);

                if (wav == null || wav.Length < 400)
                {
                    placeholder.Text = origPlaceholder;
                    return;
                }

                placeholder.Text = "Transkribiere…";
                var (ok, textOrErr) = await GeminiClient.TranscribeAudioAsync(cfg, wav);
                placeholder.Text = origPlaceholder;

                if (!ok)
                {
                    OnToast($"Spracherkennung: {textOrErr}", "error");
                    return;
                }

                if (!string.IsNullOrWhiteSpace(textOrErr))
                {
                    targetBox.Text = textOrErr;
                    targetBox.CaretIndex = targetBox.Text.Length;
                    onCompleteSubmit();
                }
            }
            catch (Exception ex)
            {
                _isListening = false;
                ResetMicButtonStyle(micBtn);
                placeholder.Text = origPlaceholder;
                OnToast(ex.Message, "error");
            }
            finally
            {
                LiquidOrb.SetAudioLevel(0.0);
            }
        }

        private static void ResetMicButtonStyle(Button micBtn)
        {
            micBtn.Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
            micBtn.Foreground = new SolidColorBrush(Color.FromRgb(228, 228, 231));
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
                SyncEffectsOrigin();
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
                if (_running)
                {
                    if (_engine?.IsPaused == true) _engine.Resume();
                    else _engine?.Pause();
                }
                else
                {
                    TogglePromptPill();
                }
            }
        }

        private void Orb_MouseRightButtonUp(object sender, MouseButtonEventArgs e) => _openSettingsAction?.Invoke();

        // --- Input Events ---
        private void PromptInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; SubmitMainPrompt(); }
            else if (e.Key == Key.Escape) { e.Handled = true; TogglePromptPill(false); }
        }

        private void BtnSend_Click(object sender, RoutedEventArgs e) => SubmitMainPrompt();

        private async void BtnVoice_Click(object sender, RoutedEventArgs e) =>
            await ToggleNativeVoiceAsync(PromptInput, PromptPlaceholder, BtnVoice, SubmitMainPrompt);

        private void BtnPauseToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_engine == null || !_engine.IsRunning) return;
            if (_engine.IsPaused) _engine.Resume();
            else _engine.Pause();
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            _recorder.StopEarly();
            _engine?.Stop();
        }

        private void InterjectionInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; SubmitInterjection(); }
            else if (e.Key == Key.Escape) { e.Handled = true; _engine?.Resume(); }
        }

        private void BtnInterjectSend_Click(object sender, RoutedEventArgs e) => SubmitInterjection();

        private async void BtnInterjectVoice_Click(object sender, RoutedEventArgs e) =>
            await ToggleNativeVoiceAsync(InterjectionInput, InterjectionPlaceholder, BtnInterjectVoice, SubmitInterjection);

        private void FollowUpInput_GotFocus(object sender, RoutedEventArgs e)
        {
            SetNoActivate(false);
            Activate();
        }

        private void FollowUpInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; SubmitFollowUpPrompt(); }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                ResultBorder.Visibility = Visibility.Collapsed;
                SetNoActivate(true);
                CheckAutoHideOverlay();
            }
        }

        private void BtnFollowUpSend_Click(object sender, RoutedEventArgs e) => SubmitFollowUpPrompt();

        private async void BtnFollowUpVoice_Click(object sender, RoutedEventArgs e) =>
            await ToggleNativeVoiceAsync(FollowUpInput, FollowUpPlaceholder, BtnFollowUpVoice, SubmitFollowUpPrompt);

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
            _recorder.StopEarly();
            ResultBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
            CheckAutoHideOverlay();
        }

        private void ToastBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _toastTimer.Stop();
            ToastBorder.Visibility = Visibility.Collapsed;
            CheckAutoHideOverlay();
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

        private void SubmitAskUserAnswer()
        {
            string ans = AskUserInput.Text.Trim();
            if (string.IsNullOrWhiteSpace(ans)) return;
            _recorder.StopEarly();
            AskUserInput.Text = "";
            AskUserBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
            _pendingAskUserTcs?.TrySetResult(ans);
            _pendingAskUserTcs = null;
        }

        private void AskUserInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; SubmitAskUserAnswer(); }
            else if (e.Key == Key.Escape) { e.Handled = true; BtnAskUserCancel_Click(sender, e); }
        }

        private void BtnAskUserSend_Click(object sender, RoutedEventArgs e) => SubmitAskUserAnswer();

        private async void BtnAskUserVoice_Click(object sender, RoutedEventArgs e) =>
            await ToggleNativeVoiceAsync(AskUserInput, AskUserPlaceholder, BtnAskUserVoice, SubmitAskUserAnswer);

        private void BtnAskUserCancel_Click(object sender, RoutedEventArgs e)
        {
            _recorder.StopEarly();
            AskUserInput.Text = "";
            AskUserBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
            _pendingAskUserTcs?.TrySetResult(null);
            _pendingAskUserTcs = null;
        }

        private void BtnHandoverContinue_Click(object sender, RoutedEventArgs e)
        {
            HandoverBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
            _pendingHandoverTcs?.TrySetResult(true);
            _pendingHandoverTcs = null;
        }

        private void BtnHandoverCancel_Click(object sender, RoutedEventArgs e)
        {
            HandoverBorder.Visibility = Visibility.Collapsed;
            SetNoActivate(true);
            _pendingHandoverTcs?.TrySetResult(false);
            _pendingHandoverTcs = null;
        }

        // --- IAgentUiCallback Implementation ---
        public void OnHudUpdate(bool running, int round, int maxRounds, string message, string phase)
        {
            Dispatcher.Invoke(() =>
            {
                _running = running;
                bool isWaitingForUser = running && (phase == "user_paused" || phase == "ask_user" || phase == "handover");
                _userPaused = isWaitingForUser;
                _thinking = running && !isWaitingForUser && (phase == "thinking" || phase == "verifying");

                LiquidOrb.SetState(_running, _thinking, _userPaused, _isListening);
                SyncEffectsOrigin();
                _effectsWindow?.SetAgentState(_running && !isWaitingForUser, _thinking);

                if (running)
                {
                    RevealOverlay();
                    PromptBorder.Visibility = Visibility.Collapsed;
                    ResultBorder.Visibility = Visibility.Collapsed;
                    ToastBorder.Visibility = Visibility.Collapsed;
                    _pillOpen = false;

                    if (phase is "paused" or "ask_user" or "handover")
                    {
                        ThoughtBorder.Visibility = Visibility.Collapsed;
                        InterjectionBar.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        ThoughtStep.Text = maxRounds > 0 ? $"{round}/{maxRounds}" : $"#{round}";
                        if (!string.IsNullOrWhiteSpace(message)) ThoughtText.Text = message;
                        ThoughtBorder.Visibility = Visibility.Visible;

                        if (_userPaused)
                        {
                            BtnPauseToggle.Content = "▶";
                            BtnPauseToggle.Background = new SolidColorBrush(Color.FromArgb(65, 125, 211, 252));
                            BtnPauseToggle.Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252));
                            InterjectionBar.Visibility = Visibility.Visible;
                            SetNoActivate(false);
                            Activate();
                            InterjectionInput.Focus();
                        }
                        else
                        {
                            BtnPauseToggle.Content = "⏸";
                            BtnPauseToggle.Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
                            BtnPauseToggle.Foreground = new SolidColorBrush(Color.FromRgb(228, 228, 231));
                            InterjectionBar.Visibility = Visibility.Collapsed;
                            SetNoActivate(true);
                        }
                    }
                }
                else
                {
                    ThoughtBorder.Visibility = Visibility.Collapsed;
                    InterjectionBar.Visibility = Visibility.Collapsed;
                    DialogBorder.Visibility = Visibility.Collapsed;
                    AskUserBorder.Visibility = Visibility.Collapsed;
                    HandoverBorder.Visibility = Visibility.Collapsed;
                    _pendingDialogTcs?.TrySetResult(false);
                    _pendingDialogTcs = null;
                    _pendingAskUserTcs?.TrySetResult(null);
                    _pendingAskUserTcs = null;
                    _pendingHandoverTcs?.TrySetResult(false);
                    _pendingHandoverTcs = null;
                    CheckAutoHideOverlay();
                }
            });
        }

        public void OnResult(string text, bool speak)
        {
            Dispatcher.Invoke(() =>
            {
                RevealOverlay();
                ThoughtBorder.Visibility = Visibility.Collapsed;
                InterjectionBar.Visibility = Visibility.Collapsed;
                ToastBorder.Visibility = Visibility.Collapsed;
                ResultText.Text = text;
                ResultBorder.Visibility = Visibility.Visible;
                SetNoActivate(false);
            });
            if (speak) InputController.SpeakAsync(text);
        }

        public void OnVisualClick(int screenX, int screenY)
        {
            Dispatcher.BeginInvoke(() => _effectsWindow?.TriggerClickRipple(screenX, screenY));
        }

        public void OnToast(string text, string type)
        {
            Dispatcher.Invoke(() =>
            {
                RevealOverlay();
                ToastText.Text = text;
                ToastText.Foreground = type switch
                {
                    "error" => new SolidColorBrush(Color.FromRgb(252, 165, 165)),
                    "success" => new SolidColorBrush(Color.FromRgb(167, 243, 208)),
                    _ => new SolidColorBrush(Color.FromRgb(250, 250, 250))
                };
                ToastBorder.Visibility = Visibility.Visible;
                _toastTimer.Stop();
                _toastTimer.Interval = TimeSpan.FromSeconds(type == "error" ? 6.5 : 3.5);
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
                RevealOverlay();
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
                RevealOverlay();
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

        public Task<string?> AskUserAsync(string question)
        {
            var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.Invoke(() =>
            {
                _pendingAskUserTcs?.TrySetResult(null);
                _pendingAskUserTcs = tcs;
                RevealOverlay();
                ThoughtBorder.Visibility = Visibility.Collapsed;
                DialogBorder.Visibility = Visibility.Collapsed;
                HandoverBorder.Visibility = Visibility.Collapsed;
                AskUserQuestion.Text = question;
                AskUserInput.Text = "";
                AskUserBorder.Visibility = Visibility.Visible;
                SetNoActivate(false);
                Activate();
                AskUserInput.Focus();
            });
            return tcs.Task;
        }

        public Task<bool> HandoverAsync(string instruction)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.Invoke(() =>
            {
                _pendingHandoverTcs?.TrySetResult(false);
                _pendingHandoverTcs = tcs;
                RevealOverlay();
                ThoughtBorder.Visibility = Visibility.Collapsed;
                DialogBorder.Visibility = Visibility.Collapsed;
                AskUserBorder.Visibility = Visibility.Collapsed;
                HandoverText.Text = instruction;
                HandoverBorder.Visibility = Visibility.Visible;
                // Keep non-activating so the user can interact directly with Login / Captcha / 2FA windows!
                SetNoActivate(true);
            });
            return tcs.Task;
        }
    }
}
