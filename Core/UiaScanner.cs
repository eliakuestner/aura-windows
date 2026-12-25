using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using AuraWindows.Models;

namespace AuraWindows.Core
{
    public sealed class UiaScanner
    {
        private readonly Dictionary<int, UiElementInfo> _elementMap = new();
        private readonly Dictionary<string, int> _blockedSignatures = new(StringComparer.OrdinalIgnoreCase);
        private static readonly int CurrentPid = Environment.ProcessId;

        private static readonly HashSet<string> TitleBarLabels = new(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Minimieren", "Maximieren", "Wiederherstellen", "Schließen", "Schliessen",
            "Minimize", "Maximize", "Restore", "Close"
        };

        private static readonly HashSet<ControlType> InteractiveTypes = new()
        {
            ControlType.Button,
            ControlType.Edit,
            ControlType.Document,
            ControlType.MenuItem,
            ControlType.ListItem,
            ControlType.TabItem,
            ControlType.CheckBox,
            ControlType.RadioButton,
            ControlType.ComboBox,
            ControlType.Hyperlink,
            ControlType.TreeItem,
            ControlType.Slider,
            ControlType.SplitButton
        };

        public IntPtr LastExternalHwnd { get; private set; } = IntPtr.Zero;

        public void TrackForegroundWindow()
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero) return;
            NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
            if ((int)pid != CurrentPid)
            {
                LastExternalHwnd = fg;
            }
        }

        public void MarkElementBlocked(int id, int untilRound)
        {
            if (_elementMap.TryGetValue(id, out var info) && !string.IsNullOrWhiteSpace(info.Label))
            {
                _blockedSignatures[info.Label] = untilRound;
            }
        }

        public UiElementInfo? GetElement(int id) => _elementMap.TryGetValue(id, out var el) ? el : null;

        public int? FindElementIdByLabel(string query)
        {
            string q = query.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(q)) return null;
            int? partial = null;
            foreach (var kv in _elementMap)
            {
                string l = kv.Value.Label.ToLowerInvariant();
                if (l == q) return kv.Key;
                if (partial == null && l.Contains(q)) partial = kv.Key;
            }
            return partial;
        }

        public static List<OpenWindowInfo> GetOpenWindows(int maxCount = 12)
        {
            var windows = new List<OpenWindowInfo>();
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (windows.Count >= maxCount) return false;
                if (!NativeMethods.IsWindowVisible(hwnd)) return true;
                int len = NativeMethods.GetWindowTextLength(hwnd);
                if (len <= 0) return true;
                NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if ((int)pid == CurrentPid) return true;

                var sb = new StringBuilder(len + 1);
                NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(title) || title == "Program Manager") return true;

                string procName = "";
                try { procName = Process.GetProcessById((int)pid).ProcessName; } catch { }
                if (procName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase)) return true;

                windows.Add(new OpenWindowInfo { Hwnd = hwnd, Title = title, ProcessName = procName });
                return true;
            }, IntPtr.Zero);
            return windows;
        }

        public ScreenSnapshot CaptureSnapshot(int currentRound, bool captureScreenshot, bool forceGrid = false)
        {
            _elementMap.Clear();
            TrackForegroundWindow();

            IntPtr targetHwnd = NativeMethods.GetForegroundWindow();
            NativeMethods.GetWindowThreadProcessId(targetHwnd, out uint fgPid);
            if ((int)fgPid == CurrentPid && LastExternalHwnd != IntPtr.Zero && NativeMethods.IsWindow(LastExternalHwnd))
            {
                targetHwnd = LastExternalHwnd;
            }

            string procName = "Desktop";
            string winTitle = "";
            if (targetHwnd != IntPtr.Zero)
            {
                NativeMethods.GetWindowThreadProcessId(targetHwnd, out uint pid);
                try { procName = Process.GetProcessById((int)pid).ProcessName; } catch { }
                int len = NativeMethods.GetWindowTextLength(targetHwnd);
                if (len > 0)
                {
                    var sb = new StringBuilder(len + 1);
                    NativeMethods.GetWindowText(targetHwnd, sb, sb.Capacity);
                    winTitle = sb.ToString().Trim();
                }
            }

            Rectangle monBounds = ScreenCapture.GetActiveMonitorBounds(targetHwnd);
            var elements = new List<UiElementInfo>();
            var textSnippets = new List<string>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Fast time-budgeted BFS traversal using ControlViewWalker (never hangs on huge Electron/Browser DOMs!)
            if (targetHwnd != IntPtr.Zero)
            {
                try
                {
                    var root = AutomationElement.FromHandle(targetHwnd);
                    if (root != null)
                    {
                        var walker = TreeWalker.ControlViewWalker;
                        var queue = new Queue<(AutomationElement Node, int Depth)>();
                        queue.Enqueue((root, 0));

                        var sw = Stopwatch.StartNew();
                        int visited = 0;
                        int nextId = 1;

                        while (queue.Count > 0 && visited < 220 && elements.Count < 75 && sw.ElapsedMilliseconds < 1100)
                        {
                            var (node, depth) = queue.Dequeue();
                            visited++;

                            try
                            {
                                var cur = node.Current;
                                if (cur.IsOffscreen) continue;

                                var rect = cur.BoundingRectangle;
                                bool validRect = !rect.IsEmpty && !double.IsInfinity(rect.Width) && !double.IsInfinity(rect.Height)
                                    && rect.Width >= 6 && rect.Height >= 6
                                    && rect.Right > monBounds.Left && rect.Left < monBounds.Right
                                    && rect.Bottom > monBounds.Top && rect.Top < monBounds.Bottom;

                                string name = (cur.Name ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                                if (name.Length > 72) name = name[..72];

                                if (cur.ControlType == ControlType.Text && !string.IsNullOrWhiteSpace(name) && textSnippets.Count < 55)
                                {
                                    textSnippets.Add(name);
                                }

                                bool isInteractive = InteractiveTypes.Contains(cur.ControlType);
                                if (validRect && isInteractive && (!string.IsNullOrWhiteSpace(name) || cur.ControlType == ControlType.Edit || cur.ControlType == ControlType.Document))
                                {
                                    string label = string.IsNullOrWhiteSpace(name) ? "(Eingabefeld)" : name;
                                    double cx = rect.Left + rect.Width / 2.0;
                                    double cy = rect.Top + rect.Height / 2.0;
                                    double cxNorm = Math.Clamp((cx - monBounds.Left) / Math.Max(1.0, monBounds.Width), 0.0, 1.0);
                                    double cyNorm = Math.Clamp((cy - monBounds.Top) / Math.Max(1.0, monBounds.Height), 0.0, 1.0);

                                    string dedupKey = $"{cur.ControlType.ProgrammaticName}|{label}|{(int)(cx / 22)}|{(int)(cy / 22)}";
                                    if (seenKeys.Add(dedupKey))
                                    {
                                        string val = "";
                                        bool editable = cur.ControlType == ControlType.Edit || cur.ControlType == ControlType.Document || cur.ControlType == ControlType.ComboBox;
                                        if (editable && node.TryGetCurrentPattern(ValuePattern.Pattern, out object valObj))
                                        {
                                            try { val = (((ValuePattern)valObj).Current.Value ?? "").Trim(); } catch { }
                                            if (val.Length > 48) val = val[..48];
                                        }

                                        bool checkable = false;
                                        bool isChecked = false;
                                        if (node.TryGetCurrentPattern(TogglePattern.Pattern, out object togObj))
                                        {
                                            checkable = true;
                                            try { isChecked = ((TogglePattern)togObj).Current.ToggleState == ToggleState.On; } catch { }
                                        }

                                        bool blocked = _blockedSignatures.TryGetValue(label, out int until) && until >= currentRound;
                                        bool isTitleBar = (cy - monBounds.Top) <= 44.0 && TitleBarLabels.Contains(label);
                                        int id = nextId++;
                                        var info = new UiElementInfo
                                        {
                                            Id = id,
                                            ControlType = cur.ControlType.ProgrammaticName.Replace("ControlType.", ""),
                                            Label = label,
                                            Value = val,
                                            Clickable = true,
                                            Editable = editable,
                                            Checkable = checkable,
                                            Checked = isChecked,
                                            Enabled = cur.IsEnabled,
                                            Blocked = blocked,
                                            IsTitleBar = isTitleBar,
                                            Bounds = rect,
                                            CenterXNorm = cxNorm,
                                            CenterYNorm = cyNorm,
                                            Element = node
                                        };
                                        elements.Add(info);
                                        _elementMap[id] = info;
                                    }
                                }

                                if (depth < 9)
                                {
                                    AutomationElement? child = walker.GetFirstChild(node);
                                    int childGuard = 0;
                                    while (child != null && childGuard < 40)
                                    {
                                        queue.Enqueue((child, depth + 1));
                                        child = walker.GetNextSibling(child);
                                        childGuard++;
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }

            int nonTitleBarCount = elements.Count(e => !e.IsTitleBar);
            bool drawGrid = captureScreenshot && (forceGrid || nonTitleBarCount < 8);
            string? screenshot = captureScreenshot ? ScreenCapture.CaptureMonitorBase64(monBounds, drawGrid: drawGrid) : null;

            return new ScreenSnapshot
            {
                ForegroundHwnd = targetHwnd,
                ProcessName = procName,
                WindowTitle = winTitle,
                MonitorBounds = monBounds,
                MediaStatus = MediaStatusHelper.GetMediaStatus(),
                ScreenText = string.Join(" · ", textSnippets.Distinct()).Length > 1800
                    ? string.Join(" · ", textSnippets.Distinct())[..1800]
                    : string.Join(" · ", textSnippets.Distinct()),
                Elements = elements,
                OpenWindows = GetOpenWindows(10),
                ScreenshotBase64 = screenshot,
                HasGridOverlay = drawGrid
            };
        }

        public async Task<(bool Ok, string Detail)> ClickElementAsync(UiElementInfo info, bool rightClick = false, bool doubleClick = false)
        {
            // Try native UIA patterns for single left click first (most reliable even when obscured)
            if (!rightClick && !doubleClick && info.Element != null)
            {
                try
                {
                    if (info.Checkable && info.Element.TryGetCurrentPattern(TogglePattern.Pattern, out object togObj))
                    {
                        ((TogglePattern)togObj).Toggle();
                        await Task.Delay(180);
                        return (true, $"UIA Toggle [#{info.Id} \"{info.Label}\"]");
                    }
                    if (info.Element.TryGetCurrentPattern(InvokePattern.Pattern, out object invObj))
                    {
                        ((InvokePattern)invObj).Invoke();
                        await Task.Delay(180);
                        return (true, $"UIA Invoke [#{info.Id} \"{info.Label}\"]");
                    }
                    if (info.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object selObj))
                    {
                        ((SelectionItemPattern)selObj).Select();
                        await Task.Delay(180);
                        return (true, $"UIA Select [#{info.Id} \"{info.Label}\"]");
                    }
                }
                catch { }
            }

            // Fallback to real Win32 SendInput click at element center
            int cx = (int)Math.Round(info.Bounds.Left + info.Bounds.Width / 2.0);
            int cy = (int)Math.Round(info.Bounds.Top + info.Bounds.Height / 2.0);
            await InputController.ClickAbsoluteAsync(cx, cy, rightClick, doubleClick);
            return (true, $"Mouse {(rightClick ? "RightClick" : doubleClick ? "DoubleClick" : "Click")} [#{info.Id} \"{info.Label}\"] ({cx},{cy})");
        }

        public async Task<(bool Ok, string Detail)> TypeIntoElementAsync(UiElementInfo? info, string text, bool submit)
        {
            string safeVal = text.Replace("\r", " ").Replace("\n", " ").Trim();
            string preview = safeVal.Length > 48 ? safeVal[..48] + "…" : safeVal;
            string targetDesc = info != null ? $"[#{info.Id} \"{info.Label}\"]" : "[focus]";

            if (info?.Element != null && text.Trim() != "{{CLIPBOARD}}")
            {
                try
                {
                    info.Element.SetFocus();
                    if (!submit && info.Element.TryGetCurrentPattern(ValuePattern.Pattern, out object valObj))
                    {
                        var vp = (ValuePattern)valObj;
                        if (!vp.Current.IsReadOnly)
                        {
                            vp.SetValue(text);
                            await Task.Delay(120);
                            return (true, $"Eingetragen {targetDesc} = \"{preview}\" (UIA)");
                        }
                    }
                }
                catch { }
            }

            if (info != null && !info.Bounds.IsEmpty)
            {
                int cx = (int)Math.Round(info.Bounds.Left + info.Bounds.Width / 2.0);
                int cy = (int)Math.Round(info.Bounds.Top + info.Bounds.Height / 2.0);
                await InputController.ClickAbsoluteAsync(cx, cy);
                await Task.Delay(120);
            }

            await InputController.TypeUnicodeTextAsync(text, submit);
            return (true, $"Eingetragen {targetDesc} = \"{preview}\"{(submit ? " + Enter" : "")}");
        }
    }
}
