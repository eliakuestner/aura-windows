using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AuraWindows.Models;

namespace AuraWindows.Core
{
    public interface IAgentUiCallback
    {
        void OnHudUpdate(bool running, int round, int maxRounds, string message, string phase);
        void OnResult(string text, bool speak);
        void OnToast(string text, string type);
        void OnVisualClick(int screenX, int screenY);
        Task<bool> AskConfirmAsync(string prompt);
        Task<bool> AskContinueAsync(string prompt);
        Task<string?> AskUserAsync(string question);
        Task<bool> HandoverAsync(string instruction);
    }

    public sealed class AgentEngine
    {
        private sealed record PreviousRunContext(string Goal, string Summary, List<string> Notes);

        private static readonly Regex SensitiveRe = new(
            @"\b(löschen|delete|remove|entfernen|kaufen|buy|bestellen|order|bezahlen|pay|senden|send|absenden|formatieren|deinstallieren|uninstall|reservier\w*|buch(?:en|t|e)?|book|reserve)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex CompletionBtnRe = new(
            @"\b(senden|send|absenden|posten|post|veröffentlichen|speichern|save|fertig|erstellen|create|bestätigen|confirm)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly UiaScanner _scanner;
        private readonly IAgentUiCallback _ui;
        private readonly object _pauseLock = new();

        private CancellationTokenSource? _cts;
        private TaskCompletionSource<bool>? _pauseGate;
        private readonly Queue<string> _pendingInterjections = new();
        private PreviousRunContext? _lastRunContext;

        private int _currentRound;
        private int _currentMaxRounds = 15;
        private string _currentThought = "";

        public bool IsRunning => _cts != null && !_cts.IsCancellationRequested;
        public bool IsPaused
        {
            get { lock (_pauseLock) return _pauseGate != null; }
        }

        public AgentEngine(UiaScanner scanner, IAgentUiCallback ui)
        {
            _scanner = scanner;
            _ui = ui;
        }

        public void Start(string goal) => LaunchGoal(goal, followUp: false);
        public void StartFollowUp(string goal) => LaunchGoal(goal, followUp: true);

        public void Pause()
        {
            if (!IsRunning) return;
            lock (_pauseLock)
            {
                if (_pauseGate != null) return;
                _pauseGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            AuraStorage.DebugLog("PAUSE", "Vom Nutzer pausiert – warte auf Zwischenruf oder Weiter.");
            _ui.OnHudUpdate(true, _currentRound, _currentMaxRounds, "Pausiert – Zwischenruf eingeben oder fortsetzen", "user_paused");
        }

        public void Resume()
        {
            TaskCompletionSource<bool>? gate;
            lock (_pauseLock)
            {
                gate = _pauseGate;
                _pauseGate = null;
            }
            if (gate != null)
            {
                AuraStorage.DebugLog("RESUME", "Fortgesetzt ohne Zwischenruf.");
                _ui.OnHudUpdate(true, _currentRound, _currentMaxRounds,
                    string.IsNullOrWhiteSpace(_currentThought) ? "Setze Auftrag fort…" : _currentThought, "thinking");
                gate.TrySetResult(false);
            }
        }

        public void InjectInterjectionAndResume(string interjection)
        {
            string clean = (interjection ?? "").Trim();
            if (string.IsNullOrWhiteSpace(clean))
            {
                Resume();
                return;
            }

            TaskCompletionSource<bool>? gate;
            lock (_pauseLock)
            {
                _pendingInterjections.Enqueue(clean);
                gate = _pauseGate;
                _pauseGate = null;
            }

            AuraStorage.DebugLog("ZWISCHENRUF", clean);
            _ui.OnHudUpdate(true, _currentRound, _currentMaxRounds, $"Zwischenruf übernommen: „{clean}“", "thinking");
            gate?.TrySetResult(true);
        }

        private async Task<bool> WaitIfPausedOrDrainInterjectionsAsync(List<string> history, CancellationToken ct)
        {
            TaskCompletionSource<bool>? gate;
            lock (_pauseLock) gate = _pauseGate;

            if (gate != null)
            {
                _ui.OnHudUpdate(true, _currentRound, _currentMaxRounds, "Pausiert – Zwischenruf eingeben oder fortsetzen", "user_paused");
                await gate.Task.WaitAsync(ct);
                if (_scanner.LastExternalHwnd != IntPtr.Zero && NativeMethods.IsWindow(_scanner.LastExternalHwnd))
                {
                    NativeMethods.SetForegroundWindow(_scanner.LastExternalHwnd);
                    await Task.Delay(160, ct);
                }
            }

            bool hadInterjection = false;
            lock (_pauseLock)
            {
                while (_pendingInterjections.Count > 0)
                {
                    string msg = _pendingInterjections.Dequeue();
                    history.Add($"WICHTIGER ZWISCHENRUF DES NUTZERS (SOFORT BEACHTEN & PLAN ANPASSEN): \"{msg}\"");
                    hadInterjection = true;
                }
            }
            return hadInterjection;
        }

        private void LaunchGoal(string goal, bool followUp)
        {
            Stop(silent: true);
            var cfg = AuraStorage.LoadConfig();
            string mode = (cfg.BackendMode ?? "agy").Trim().ToLowerInvariant();
            if (mode == "api" && string.IsNullOrWhiteSpace(cfg.ApiKey))
            {
                _ui.OnToast("Kein Gemini API-Key hinterlegt – bitte in den Einstellungen eintragen oder auf agy/gemini CLI wechseln.", "error");
                return;
            }
            if ((mode == "agy" || mode == "gemini")
                && CliBackend.DetectCliPath(mode) == null
                && CliBackend.DetectCliPath(mode == "agy" ? "gemini" : "agy") == null
                && string.IsNullOrWhiteSpace(cfg.ApiKey))
            {
                _ui.OnToast($"Weder '{mode}' CLI gefunden noch ein API-Key hinterlegt – bitte Einstellungen prüfen.", "error");
                return;
            }

            lock (_pauseLock)
            {
                _pauseGate = null;
                _pendingInterjections.Clear();
            }

            var prev = followUp ? _lastRunContext : null;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(() => RunLoopAsync(goal, cfg, prev, followUp, token), token);
        }

        public void Stop(bool silent = false)
        {
            lock (_pauseLock)
            {
                _pauseGate?.TrySetCanceled();
                _pauseGate = null;
                _pendingInterjections.Clear();
            }
            try { _cts?.Cancel(); } catch { }
            _cts = null;
            if (!silent)
            {
                AuraStorage.DebugFinishRun("Gestoppt", "Vom Nutzer gestoppt.");
                _ui.OnHudUpdate(false, 0, 0, "", "idle");
                _ui.OnToast("Gestoppt.", "info");
            }
        }

        // 5%-Coordinate Grid Quantization + ID Normalization for robust loop & ping-pong detection
        private static int Quantize5(double normVal) => (int)Math.Round(Math.Clamp(normVal, 0.0, 1.0) * 20.0) * 5;

        private static double NormalizeCoordForSig(double raw, int origin, int dim)
        {
            if (raw >= 0.0 && raw <= 1.0) return raw;
            if (raw > 1.0 && raw <= 1000.0) return raw / 1000.0;
            return (raw - origin) / Math.Max(1.0, dim);
        }

        private static string BuildNormalizedActionSignature(List<AgentAction> actions, ScreenSnapshot snap)
        {
            var parts = new List<string>(actions.Count);
            foreach (var a in actions)
            {
                string actName = a.Action;
                if (actName is "click" or "double_click" or "right_click" or "click_at")
                {
                    string normKind = actName == "click_at" ? "click" : actName;
                    UiElementInfo? el = a.Id.HasValue ? snap.Elements.FirstOrDefault(e => e.Id == a.Id.Value) : null;
                    if (el != null)
                    {
                        int qx = Quantize5(el.CenterXNorm);
                        int qy = Quantize5(el.CenterYNorm);
                        string lbl = el.Label.Trim().ToLowerInvariant();
                        parts.Add($"{normKind}:@{qx},{qy}:{lbl}");
                    }
                    else if (a.X.HasValue && a.Y.HasValue)
                    {
                        int qx = Quantize5(NormalizeCoordForSig(a.X.Value, snap.MonitorBounds.Left, snap.MonitorBounds.Width));
                        int qy = Quantize5(NormalizeCoordForSig(a.Y.Value, snap.MonitorBounds.Top, snap.MonitorBounds.Height));
                        parts.Add($"{normKind}:@{qx},{qy}:{a.Text.Trim().ToLowerInvariant()}");
                    }
                    else
                    {
                        parts.Add($"{normKind}:{a.Text.Trim().ToLowerInvariant()}");
                    }
                }
                else if (actName == "drag")
                {
                    int qx1 = Quantize5(NormalizeCoordForSig(a.X ?? 0.3, snap.MonitorBounds.Left, snap.MonitorBounds.Width));
                    int qy1 = Quantize5(NormalizeCoordForSig(a.Y ?? 0.5, snap.MonitorBounds.Top, snap.MonitorBounds.Height));
                    int qx2 = Quantize5(NormalizeCoordForSig(a.X2 ?? 0.7, snap.MonitorBounds.Left, snap.MonitorBounds.Width));
                    int qy2 = Quantize5(NormalizeCoordForSig(a.Y2 ?? 0.5, snap.MonitorBounds.Top, snap.MonitorBounds.Height));
                    parts.Add($"drag:{qx1},{qy1}->{qx2},{qy2}");
                }
                else if (actName == "type")
                {
                    UiElementInfo? el = a.Id.HasValue ? snap.Elements.FirstOrDefault(e => e.Id == a.Id.Value) : null;
                    string target = el != null ? el.Label.Trim().ToLowerInvariant() : "focus";
                    parts.Add($"type:{target}:{a.Text.Trim().ToLowerInvariant()}:{(a.Submit ? "1" : "0")}");
                }
                else
                {
                    parts.Add($"{actName}:{a.Text.Trim().ToLowerInvariant()}:{a.Query.Trim().ToLowerInvariant()}:{a.Path.Trim().ToLowerInvariant()}:{a.Target.Trim().ToLowerInvariant()}:{a.Command.Trim().ToLowerInvariant()}:{a.Direction.Trim().ToLowerInvariant()}");
                }
            }
            return string.Join("|", parts);
        }

        private async Task RunLoopAsync(string rawGoal, AuraConfig cfg, PreviousRunContext? prevCtx, bool isFollowUp, CancellationToken ct)
        {
            AuraStorage.DebugStartRun(rawGoal, isFollowUp);

            string effectiveGoal = prevCtx != null
                ? $"FOLGEAUFTRAG aufbauend auf vorherigem Auftrag (\"{prevCtx.Goal}\" -> Ergebnis: \"{prevCtx.Summary}\"): {rawGoal}"
                : rawGoal;

            var plan = new List<string>();
            var notes = prevCtx != null ? new List<string>(prevCtx.Notes) : new List<string>();
            var history = new List<string>();
            if (prevCtx != null)
            {
                history.Add($"KONTEXT: Vorheriger Auftrag war \"{prevCtx.Goal}\" (Ergebnis: \"{prevCtx.Summary}\"). Führe den Folgeauftrag direkt weiter.");
            }

            int maxRounds = Math.Clamp(cfg.MaxRounds, 4, 30);
            _currentMaxRounds = maxRounds;
            int round = 0;
            int completionGuardRejects = 0;
            bool lastActionWasUnsentType = false;
            bool forceVisionNext = false;
            bool escalateNext = false;
            var recentSigs = new List<string>();
            int stuckStreak = 0;
            int consecutiveWaits = 0;
            string lastFailureReason = "";
            string lastThought = "";
            bool finishedCleanly = false;

            try
            {
                if (_scanner.LastExternalHwnd != IntPtr.Zero && NativeMethods.IsWindow(_scanner.LastExternalHwnd))
                {
                    NativeMethods.SetForegroundWindow(_scanner.LastExternalHwnd);
                    await Task.Delay(180, ct);
                }

                while (!ct.IsCancellationRequested)
                {
                    if (await WaitIfPausedOrDrainInterjectionsAsync(history, ct))
                    {
                        forceVisionNext = true;
                        stuckStreak = 0;
                    }

                    round++;
                    _currentRound = round;
                    _currentMaxRounds = maxRounds;

                    if (stuckStreak >= 3 || round > maxRounds)
                    {
                        string promptMsg = stuckStreak >= 3
                            ? (string.IsNullOrWhiteSpace(lastFailureReason) ? "Keine Veränderung nach 3 Versuchen – weitermachen?" : $"{lastFailureReason} – weitermachen?")
                            : $"{maxRounds} Schritte erreicht – weitermachen?";

                        AuraStorage.DebugLog("PAUSE", $"Runde {round}: {promptMsg}");
                        _ui.OnHudUpdate(true, round, maxRounds, promptMsg, "paused");
                        bool wantsMore = await _ui.AskContinueAsync(promptMsg);
                        if (!wantsMore || ct.IsCancellationRequested)
                        {
                            finishedCleanly = true;
                            AuraStorage.DebugFinishRun("Pausiert", promptMsg);
                            _ui.OnHudUpdate(false, round, maxRounds, "", "idle");
                            _ui.OnToast("Pausiert.", "info");
                            return;
                        }
                        if (round > maxRounds) maxRounds += 10;
                        _currentMaxRounds = maxRounds;
                        stuckStreak = 0;
                        escalateNext = true;
                        forceVisionNext = true;
                    }

                    string displayMsg = string.IsNullOrWhiteSpace(lastThought) ? "Ich schaue mir deine Anfrage an…" : lastThought;
                    _currentThought = displayMsg;
                    _ui.OnHudUpdate(true, round, maxRounds, displayMsg, "thinking");

                    bool shouldCaptureVision = cfg.VisionEnabled && (round == 1 || forceVisionNext || escalateNext || stuckStreak > 0);
                    bool forceGrid = escalateNext || stuckStreak > 0;
                    var snap = _scanner.CaptureSnapshot(round, captureScreenshot: shouldCaptureVision, forceGrid: forceGrid);
                    int nonTitleBarCount = snap.Elements.Count(e => !e.IsTitleBar);
                    if (!shouldCaptureVision && cfg.VisionEnabled && nonTitleBarCount < 8)
                    {
                        snap.ScreenshotBase64 = ScreenCapture.CaptureMonitorBase64(snap.MonitorBounds, drawGrid: true);
                        snap.HasGridOverlay = true;
                    }
                    forceVisionNext = false;

                    bool isVisionOnlyApp = nonTitleBarCount < 6;
                    AuraStorage.DebugLog($"R{round}", $"App={snap.ProcessName} (\"{snap.WindowTitle}\") | Elem={snap.Elements.Count} (App={nonTitleBarCount}) | Medien={snap.MediaStatus} | Vision={snap.ScreenshotBase64 != null}{(snap.HasGridOverlay ? "+Grid" : "")}");

                    string phase = escalateNext
                        ? "escalate"
                        : (isVisionOnlyApp ? "vision_only" : (completionGuardRejects > 0 ? "verifying" : (round == 1 ? "thinking" : "acting")));
                    escalateNext = false;

                    var response = await GeminiClient.RequestNextStepAsync(
                        cfg, effectiveGoal, round, snap, plan, notes, history, phase,
                        status =>
                        {
                            AuraStorage.DebugLog("API", status);
                            if (!IsPaused)
                                _ui.OnHudUpdate(true, round, maxRounds, status, "thinking");
                        },
                        ct);

                    if (await WaitIfPausedOrDrainInterjectionsAsync(history, ct))
                    {
                        forceVisionNext = true;
                        stuckStreak = 0;
                        continue;
                    }

                    if (plan.Count == 0 && response.Plan.Count > 0) plan.AddRange(response.Plan.Take(6));
                    if (!string.IsNullOrWhiteSpace(response.SaveNote)) notes.Add(response.SaveNote.Trim());
                    if (!string.IsNullOrWhiteSpace(response.Thought)) lastThought = response.Thought.Trim();
                    _currentThought = lastThought;

                    AuraStorage.DebugLog("AI", $"[{response.UsedModel}] Gedanke: \"{lastThought}\" | done={response.Done} | fail={response.Fail} | Aktionen={response.Actions.Count}");
                    _ui.OnHudUpdate(true, round, maxRounds, lastThought, "acting");

                    if (response.Fail)
                    {
                        string msg = string.IsNullOrWhiteSpace(response.Summary) ? "Aufgabe konnte nicht abgeschlossen werden." : response.Summary;
                        finishedCleanly = true;
                        AuraStorage.DebugFinishRun("Fehler", msg);
                        _ui.OnHudUpdate(false, round, maxRounds, "", "idle");
                        _ui.OnToast(msg, "error");
                        return;
                    }

                    var actions = response.Actions.Take(6).ToList();

                    if (actions.Count > 0)
                    {
                        bool batchIsOnlyWait = actions.All(a => a.Action == "wait");
                        bool loopTriggeredThisRound = false;
                        if (batchIsOnlyWait)
                        {
                            consecutiveWaits++;
                            if (consecutiveWaits >= 4)
                            {
                                stuckStreak++;
                                loopTriggeredThisRound = true;
                                lastFailureReason = "Zu oft gewartet ohne sichtbaren Fortschritt";
                                AuraStorage.DebugLog("LOOP", $"{lastFailureReason} ({stuckStreak}/3)");
                                history.Add("LOOP_HINWEIS: 4× gewartet ohne Fortschritt – prüfe den Bildschirm und handle aktiv oder frage den Nutzer.");
                                forceVisionNext = true;
                            }
                        }
                        else
                        {
                            consecutiveWaits = 0;
                            string sig = BuildNormalizedActionSignature(actions, snap);
                            bool isDirectRepeat = recentSigs.LastOrDefault() == sig;
                            bool isPingPong = recentSigs.Count >= 2 && recentSigs[^2] == sig;
                            int repeatsInWindow = recentSigs.TakeLast(6).Count(s => s == sig);

                            if (isDirectRepeat || isPingPong || repeatsInWindow >= 2)
                            {
                                stuckStreak++;
                                loopTriggeredThisRound = true;
                                lastFailureReason = isPingPong ? "Ping-Pong-Schleife erkannt" : "Aktion wiederholt sich ohne Fortschritt";
                                AuraStorage.DebugLog("LOOP", $"{lastFailureReason} ({stuckStreak}/3): {sig}");
                                history.Add($"LOOP_HINWEIS: {lastFailureReason} ({stuckStreak}/3, 5%-Raster). Wähle eine völlig andere Strategie (Hotkey, anderes Menü oder Tool)!");
                                if (stuckStreak >= 2) escalateNext = true;
                                forceVisionNext = true;
                            }
                            recentSigs.Add(sig);
                            if (recentSigs.Count > 10) recentSigs.RemoveAt(0);
                        }

                        // Capture pre-batch screen fingerprint for real visual-change verification on GUI actions
                        bool batchHasGuiOnly = actions.Any(a => a.Action is "click" or "click_at" or "double_click" or "right_click" or "drag" or "hotkey" or "shortcut" or "press")
                            && !actions.Any(a => a.Action is "open_app" or "focus_window" or "open_url" or "search_web" or "open_folder" or "list_files" or "read_file" or "create_file" or "clipboard_write" or "media_control" or "open_settings" or "run_powershell" or "delegate_cli" or "ask_user" or "handover" or "remember_preference");
                        byte[]? beforeFp = (batchHasGuiOnly && (isVisionOnlyApp || actions.Any(a => a.Action == "click_at")))
                            ? ScreenCapture.CaptureFingerprint(snap.MonitorBounds)
                            : null;
                        IntPtr beforeHwnd = NativeMethods.GetForegroundWindow();

                        bool anyProgress = false;
                        bool anyActionFailed = false;
                        bool hasSubstantiveAction = false;
                        bool anyToolNeedsFollowUp = false;
                        bool interruptedByUserInput = false;

                        foreach (var act in actions)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (await WaitIfPausedOrDrainInterjectionsAsync(history, ct))
                            {
                                forceVisionNext = true;
                                stuckStreak = 0;
                                interruptedByUserInput = true;
                                break;
                            }

                            if (act.Action is not ("scroll" or "wait"))
                                hasSubstantiveAction = true;

                            // --- HUMAN-IN-THE-LOOP & PREFERENCE MEMORY ---
                            if (act.Action == "ask_user")
                            {
                                string q = string.IsNullOrWhiteSpace(act.Text) ? "Wie soll ich weitermachen?" : act.Text.Trim();
                                AuraStorage.DebugLog("ASK_USER", $"Frage: \"{q}\"");
                                _ui.OnHudUpdate(true, round, maxRounds, q, "ask_user");
                                string? answer = await _ui.AskUserAsync(q);
                                if (answer == null || ct.IsCancellationRequested)
                                {
                                    Stop(silent: false);
                                    return;
                                }
                                AuraStorage.DebugLog("ASK_USER", $"Antwort: \"{answer}\"");
                                history.Add($"NUTZER-ANTWORT auf Rückfrage (\"{q}\"): \"{answer}\"");
                                anyProgress = true;
                                anyToolNeedsFollowUp = true;
                                forceVisionNext = true;
                                stuckStreak = 0;
                                interruptedByUserInput = true;
                                if (_scanner.LastExternalHwnd != IntPtr.Zero && NativeMethods.IsWindow(_scanner.LastExternalHwnd))
                                {
                                    NativeMethods.SetForegroundWindow(_scanner.LastExternalHwnd);
                                    await Task.Delay(150, ct);
                                }
                                break;
                            }

                            if (act.Action == "handover")
                            {
                                string instr = string.IsNullOrWhiteSpace(act.Text)
                                    ? "Bitte führe den manuellen Schritt aus (Login/Captcha/Bestätigung) und klicke dann auf Weiter."
                                    : act.Text.Trim();
                                AuraStorage.DebugLog("HANDOVER", instr);
                                _ui.OnHudUpdate(true, round, maxRounds, instr, "handover");
                                bool resumed = await _ui.HandoverAsync(instr);
                                if (!resumed || ct.IsCancellationRequested)
                                {
                                    Stop(silent: false);
                                    return;
                                }
                                AuraStorage.DebugLog("HANDOVER", "Nutzer hat auf Weiter geklickt.");
                                history.Add($"HANDOVER ABGESCHLOSSEN: Nutzer hat manuelle Aktion (\"{instr}\") ausgeführt. Prüfe jetzt den neuen Bildschirmzustand.");
                                anyProgress = true;
                                anyToolNeedsFollowUp = true;
                                forceVisionNext = true;
                                stuckStreak = 0;
                                interruptedByUserInput = true;
                                await Task.Delay(250, ct);
                                break;
                            }

                            if (act.Action == "remember_preference")
                            {
                                var (added, detail) = AuraStorage.RememberPreference(act.Text);
                                AuraStorage.DebugLog("PREF", detail);
                                history.Add(detail);
                                if (added) anyProgress = true;
                                else anyActionFailed = true;
                                continue;
                            }

                            // --- STAGE 1: NATIVE WINDOWS TOOLS ---
                            ToolExecutionResult? toolRes = null;
                            switch (act.Action)
                            {
                                case "open_app":
                                    toolRes = WindowsTools.OpenApp(string.IsNullOrWhiteSpace(act.Text) ? act.Query : act.Text);
                                    break;
                                case "focus_window":
                                    toolRes = WindowsTools.FocusWindow(string.IsNullOrWhiteSpace(act.Text) ? act.Target : act.Text);
                                    break;
                                case "open_url":
                                    toolRes = WindowsTools.OpenUrl(string.IsNullOrWhiteSpace(act.Text) ? act.Target : act.Text);
                                    break;
                                case "search_web":
                                    toolRes = WindowsTools.SearchWeb(string.IsNullOrWhiteSpace(act.Query) ? act.Text : act.Query);
                                    break;
                                case "open_folder":
                                    toolRes = WindowsTools.OpenFolder(string.IsNullOrWhiteSpace(act.Path) ? act.Text : act.Path);
                                    break;
                                case "list_files":
                                    toolRes = WindowsTools.ListFiles(string.IsNullOrWhiteSpace(act.Path) ? act.Text : act.Path);
                                    break;
                                case "read_file":
                                    toolRes = WindowsTools.ReadFile(string.IsNullOrWhiteSpace(act.Path) ? act.Text : act.Path);
                                    break;
                                case "create_file":
                                {
                                    string targetPath = string.IsNullOrWhiteSpace(act.Path) ? "Desktop\\aura_notiz.txt" : act.Path;
                                    if (cfg.SafetyGuard && File.Exists(WindowsTools.ExpandUserPath(targetPath)))
                                    {
                                        bool okWrite = await _ui.AskConfirmAsync($"Datei überschreiben: {Path.GetFileName(targetPath)}?");
                                        if (!okWrite) { Stop(silent: false); return; }
                                    }
                                    toolRes = WindowsTools.CreateFile(targetPath, act.Text);
                                    break;
                                }
                                case "clipboard_write":
                                    toolRes = WindowsTools.WriteClipboard(act.Text);
                                    break;
                                case "media_control":
                                    toolRes = await WindowsTools.MediaControlAsync(string.IsNullOrWhiteSpace(act.Command) ? act.Text : act.Command);
                                    break;
                                case "open_settings":
                                    toolRes = WindowsTools.OpenSettings(string.IsNullOrWhiteSpace(act.Target) ? act.Text : act.Target);
                                    break;
                                case "run_powershell":
                                {
                                    string psCmd = string.IsNullOrWhiteSpace(act.Command) ? act.Text : act.Command;
                                    if (cfg.SafetyGuard)
                                    {
                                        string preview = psCmd.Length > 52 ? psCmd[..52] + "…" : psCmd;
                                        bool okPs = await _ui.AskConfirmAsync($"PowerShell ausführen: „{preview}“?");
                                        if (!okPs) { Stop(silent: false); return; }
                                    }
                                    toolRes = await WindowsTools.RunPowerShellAsync(psCmd);
                                    break;
                                }
                                case "delegate_cli":
                                {
                                    string cliTask = string.IsNullOrWhiteSpace(act.Text) ? act.Command : act.Text;
                                    if (string.IsNullOrWhiteSpace(cliTask)) cliTask = rawGoal;
                                    if (cfg.SafetyGuard)
                                    {
                                        string preview = cliTask.Length > 58 ? cliTask[..58] + "…" : cliTask;
                                        bool okCli = await _ui.AskConfirmAsync($"CLI-Agent starten: „{preview}“?");
                                        if (!okCli) { Stop(silent: false); return; }
                                    }
                                    toolRes = await CliBackend.RunDelegatedTaskAsync(
                                        cfg,
                                        cliTask,
                                        act.Path,
                                        notes,
                                        liveStep =>
                                        {
                                            if (!IsPaused)
                                                _ui.OnHudUpdate(true, round, maxRounds, liveStep, "acting");
                                        },
                                        ct);
                                    if (toolRes.Success && !string.IsNullOrWhiteSpace(toolRes.Log))
                                    {
                                        notes.Add(toolRes.Log.Length > 800 ? toolRes.Log[..800] : toolRes.Log);
                                    }
                                    break;
                                }
                            }

                            if (toolRes != null)
                            {
                                AuraStorage.DebugLog("TOOL", toolRes.Log);
                                history.Add(toolRes.Log);
                                if (toolRes.Success)
                                {
                                    anyProgress = true;
                                    lastActionWasUnsentType = false;
                                    if (toolRes.ForceVisionNext) forceVisionNext = true;
                                    if (toolRes.NeedsFollowUpClick) anyToolNeedsFollowUp = true;
                                }
                                else
                                {
                                    anyActionFailed = true;
                                    lastFailureReason = $"Tool '{act.Action}' fehlgeschlagen";
                                }
                                await Task.Delay(toolRes.DelayAfterMs, ct);
                                continue;
                            }

                            // --- STAGE 2 & 3: UI AUTOMATION + WIN32 INPUT ---
                            switch (act.Action)
                            {
                                case "click":
                                case "double_click":
                                case "right_click":
                                {
                                    int? resolvedId = act.Id ?? (!string.IsNullOrWhiteSpace(act.Text) ? _scanner.FindElementIdByLabel(act.Text) : null);
                                    var el = resolvedId.HasValue ? _scanner.GetElement(resolvedId.Value) : null;
                                    if (el != null)
                                    {
                                        if (cfg.SafetyGuard && SensitiveRe.IsMatch(el.Label))
                                        {
                                            bool allowed = await _ui.AskConfirmAsync($"„{el.Label}“ klicken?");
                                            if (!allowed) { Stop(silent: false); return; }
                                        }
                                        if (!el.Bounds.IsEmpty)
                                            _ui.OnVisualClick((int)Math.Round(el.Bounds.Left + el.Bounds.Width / 2.0), (int)Math.Round(el.Bounds.Top + el.Bounds.Height / 2.0));
                                        var (ok, detail) = await _scanner.ClickElementAsync(
                                            el,
                                            rightClick: act.Action == "right_click",
                                            doubleClick: act.Action == "double_click");
                                        AuraStorage.DebugLog("CLICK", detail);
                                        history.Add(detail);
                                        if (ok) { anyProgress = true; lastActionWasUnsentType = false; }
                                        else { anyActionFailed = true; }
                                    }
                                    else if (act.X.HasValue && act.Y.HasValue)
                                    {
                                        var pt = InputController.ResolveScreenPoint(act.X.Value, act.Y.Value, snap.MonitorBounds);
                                        _ui.OnVisualClick(pt.X, pt.Y);
                                        await InputController.ClickAbsoluteAsync(pt.X, pt.Y, act.Action == "right_click", act.Action == "double_click");
                                        anyProgress = true;
                                        lastActionWasUnsentType = false;
                                        forceVisionNext = true;
                                        AuraStorage.DebugLog("CLICK_FB", $"({act.X:0.00},{act.Y:0.00}) -> ({pt.X},{pt.Y})");
                                        history.Add($"click_at ({pt.X},{pt.Y}) -> ok");
                                    }
                                    else
                                    {
                                        anyActionFailed = true;
                                        lastFailureReason = $"Element \"{act.Text}\" nicht gefunden";
                                        AuraStorage.DebugLog("CLICK", $"FEHLER: id={act.Id}, text=\"{act.Text}\" nicht gefunden!");
                                        history.Add($"FEHLER: Element id={act.Id} (\"{act.Text}\") nicht gefunden. Nutze gültige ID oder click_at!");
                                    }
                                    break;
                                }

                                case "click_at":
                                {
                                    var pt = InputController.ResolveScreenPoint(act.X ?? 0.5, act.Y ?? 0.5, snap.MonitorBounds);
                                    _ui.OnVisualClick(pt.X, pt.Y);
                                    await InputController.ClickAbsoluteAsync(pt.X, pt.Y);
                                    anyProgress = true;
                                    lastActionWasUnsentType = false;
                                    forceVisionNext = true;
                                    AuraStorage.DebugLog("CLICK_AT", $"({act.X},{act.Y}) -> ({pt.X},{pt.Y})");
                                    history.Add($"click_at ({pt.X},{pt.Y}) -> ok");
                                    break;
                                }

                                case "drag":
                                {
                                    var p1 = InputController.ResolveScreenPoint(act.X ?? 0.3, act.Y ?? 0.5, snap.MonitorBounds);
                                    var p2 = InputController.ResolveScreenPoint(act.X2 ?? 0.7, act.Y2 ?? 0.5, snap.MonitorBounds);
                                    await InputController.DragAbsoluteAsync(p1.X, p1.Y, p2.X, p2.Y);
                                    anyProgress = true;
                                    forceVisionNext = true;
                                    AuraStorage.DebugLog("DRAG", $"({p1.X},{p1.Y}) -> ({p2.X},{p2.Y})");
                                    history.Add($"drag ({p1.X},{p1.Y}) -> ({p2.X},{p2.Y})");
                                    break;
                                }

                                case "type":
                                {
                                    var el = act.Id.HasValue ? _scanner.GetElement(act.Id.Value) : null;
                                    bool isComboBox = el != null && el.ControlType.Equals("ComboBox", StringComparison.OrdinalIgnoreCase);
                                    var (ok, detail) = await _scanner.TypeIntoElementAsync(el, act.Text, act.Submit);
                                    AuraStorage.DebugLog("TYPE", detail);
                                    history.Add(detail);
                                    if (ok)
                                    {
                                        anyProgress = true;
                                        lastActionWasUnsentType = !act.Submit && !isComboBox;
                                    }
                                    else
                                    {
                                        anyActionFailed = true;
                                    }
                                    break;
                                }

                                case "hotkey":
                                case "shortcut":
                                case "press":
                                {
                                    string combo = string.IsNullOrWhiteSpace(act.Text) ? "Enter" : act.Text;
                                    bool ok = await InputController.SendHotkeyAsync(combo);
                                    AuraStorage.DebugLog("HOTKEY", $"{combo} -> {ok}");
                                    history.Add($"hotkey {combo} -> {(ok ? "ok" : "fail")}");
                                    if (ok) { anyProgress = true; lastActionWasUnsentType = false; }
                                    else { anyActionFailed = true; }
                                    break;
                                }

                                case "scroll":
                                    await InputController.ScrollAsync(act.Direction);
                                    anyProgress = true;
                                    AuraStorage.DebugLog("SCROLL", act.Direction);
                                    history.Add($"scroll {act.Direction}");
                                    break;

                                case "wait":
                                    await Task.Delay(2400, ct);
                                    AuraStorage.DebugLog("WAIT", "2400ms");
                                    history.Add("wait (2.4s)");
                                    break;
                            }

                            await Task.Delay(260, ct);
                        }

                        if (interruptedByUserInput) continue;

                        bool visualNoOp = false;
                        if (beforeFp != null && anyProgress && !anyActionFailed)
                        {
                            await Task.Delay(180, ct);
                            IntPtr afterHwnd = NativeMethods.GetForegroundWindow();
                            byte[]? afterFp = ScreenCapture.CaptureFingerprint(snap.MonitorBounds);
                            double changeRatio = ScreenCapture.ComputeChangeRatio(beforeFp, afterFp);
                            if (afterHwnd == beforeHwnd && changeRatio < 0.0035)
                            {
                                visualNoOp = true;
                                lastFailureReason = "Klick/Hotkey bewirkte keine sichtbare Bildschirmänderung";
                                AuraStorage.DebugLog("NO-OP", $"Keine Bildschirmänderung erkannt (Diff={changeRatio:0.0000})");
                                history.Add($"NO-OP-WARNUNG: Deine letzte Aktion bewirkte KEINE sichtbare Änderung auf dem Bildschirm (Diff={changeRatio:0.0000})! Klicke nicht erneut auf dieselbe Stelle — nutze einen anderen Hotkey, lies das Cyan-Koordinatenraster (0.1–0.9) neu ab oder nutze PowerShell/Tools.");
                                forceVisionNext = true;
                            }
                        }

                        if (batchIsOnlyWait)
                        {
                            // Wait rounds neither reset nor double-increment stuckStreak (handled by consecutiveWaits)
                        }
                        else if (anyProgress && !anyActionFailed && !visualNoOp && !loopTriggeredThisRound)
                        {
                            stuckStreak = 0;
                        }
                        else if (!loopTriggeredThisRound)
                        {
                            stuckStreak++;
                            if (stuckStreak >= 2) escalateNext = true;
                            forceVisionNext = true;
                        }

                        if (response.Done)
                        {
                            if (anyProgress && !anyActionFailed && !visualNoOp && hasSubstantiveAction && !anyToolNeedsFollowUp && !lastActionWasUnsentType)
                            {
                                string msg = string.IsNullOrWhiteSpace(response.Summary) ? "Auftrag erledigt." : response.Summary;
                                _lastRunContext = new PreviousRunContext(rawGoal, msg, new List<string>(notes));
                                AuraStorage.SaveSessionMemory(rawGoal, msg, snap.ProcessName, response.Entities);
                                finishedCleanly = true;
                                AuraStorage.DebugFinishRun("Erledigt", msg);
                                _ui.OnHudUpdate(false, round, maxRounds, "", "idle");
                                _ui.OnResult(msg, cfg.TtsEnabled);
                                return;
                            }
                            else
                            {
                                string blockReason = anyActionFailed
                                    ? "mindestens eine Aktion im Batch fehlgeschlagen ist"
                                    : (!hasSubstantiveAction ? "reines Scrollen/Warten die Aufgabe nicht abschließt" : "noch ein Folgeschritt/Absenden aussteht");
                                AuraStorage.DebugLog("GUARD", $"Smart-Done blockiert ({blockReason}).");
                                history.Add($"SYSTEM_GUARD: done:true wurde blockiert, weil {blockReason}. Prüfe den aktuellen Bildschirm und korrigiere den Schritt.");
                                forceVisionNext = true;
                            }
                        }

                        await Task.Delay(220, ct);
                        continue;
                    }

                    if (response.Done)
                    {
                        bool isDirectAnswer = (round == 1 && prevCtx == null && history.Count == 0);
                        if (!isDirectAnswer && completionGuardRejects < 1)
                        {
                            var fresh = _scanner.CaptureSnapshot(round, captureScreenshot: false);
                            var openBtns = fresh.Elements
                                .Where(e => e.Enabled && !e.Blocked && e.Label.Length <= 28 && CompletionBtnRe.IsMatch(e.Label))
                                .Take(4)
                                .ToList();

                            if (lastActionWasUnsentType || openBtns.Count > 0)
                            {
                                completionGuardRejects++;
                                forceVisionNext = true;
                                string btnList = string.Join(", ", openBtns.Select(b => $"[#{b.Id} \"{b.Label}\"]"));
                                string reason = lastActionWasUnsentType
                                    ? "Letzte Aktion war 'type' ohne Absenden!"
                                    : $"Offene Abschluss-Buttons sichtbar: {btnList}.";
                                AuraStorage.DebugLog("GUARD", $"done:true geprüft: {reason}");
                                history.Add($"SYSTEM_CHECK: {reason} Klicke den Button, falls noch nötig; sonst antworte erneut mit done:true.");
                                await Task.Delay(350, ct);
                                continue;
                            }
                        }

                        string msg = string.IsNullOrWhiteSpace(response.Summary) ? "Auftrag erledigt." : response.Summary;
                        _lastRunContext = new PreviousRunContext(rawGoal, msg, new List<string>(notes));
                        AuraStorage.SaveSessionMemory(rawGoal, msg, snap.ProcessName, response.Entities);
                        finishedCleanly = true;
                        AuraStorage.DebugFinishRun("Erledigt", msg);
                        _ui.OnHudUpdate(false, round, maxRounds, "", "idle");
                        _ui.OnResult(msg, cfg.TtsEnabled);
                        return;
                    }

                    finishedCleanly = true;
                    AuraStorage.DebugFinishRun("Fehler", "Keine ausführbare Aktion erhalten.");
                    _ui.OnHudUpdate(false, round, maxRounds, "", "idle");
                    _ui.OnToast("Keine ausführbare Aktion erhalten.", "error");
                    return;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                finishedCleanly = true;
                AuraStorage.DebugFinishRun("Fehler", ex.Message);
                _ui.OnHudUpdate(false, round, maxRounds, "", "idle");
                _ui.OnToast(ex.Message, "error");
            }
            finally
            {
                if (!finishedCleanly)
                    _ui.OnHudUpdate(false, round, maxRounds, "", "idle");
            }
        }
    }
}
