using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace AuraWindows.Core
{
    public static class InputController
    {
        private static readonly int InputSize = Marshal.SizeOf(typeof(NativeMethods.INPUT));

        private static readonly Dictionary<string, ushort> KeyMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrl"] = 0x11, ["control"] = 0x11, ["strg"] = 0x11,
            ["shift"] = 0x10,
            ["alt"] = 0x12,
            ["win"] = 0x5B, ["lwin"] = 0x5B, ["meta"] = 0x5B, ["cmd"] = 0x5B,
            ["enter"] = 0x0D, ["return"] = 0x0D,
            ["tab"] = 0x09,
            ["esc"] = 0x1B, ["escape"] = 0x1B,
            ["space"] = 0x20, ["leertaste"] = 0x20,
            ["backspace"] = 0x08, ["back"] = 0x08,
            ["delete"] = 0x2E, ["del"] = 0x2E, ["entf"] = 0x2E,
            ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
            ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22,
            ["f1"] = 0x70, ["f2"] = 0x71, ["f3"] = 0x72, ["f4"] = 0x73,
            ["f5"] = 0x74, ["f6"] = 0x75, ["f7"] = 0x76, ["f8"] = 0x77,
            ["f9"] = 0x78, ["f10"] = 0x79, ["f11"] = 0x7A, ["f12"] = 0x7B,
            ["volume_mute"] = 0xAD, ["mute"] = 0xAD,
            ["volume_down"] = 0xAE, ["vol_down"] = 0xAE,
            ["volume_up"] = 0xAF, ["vol_up"] = 0xAF,
            ["media_next"] = 0xB0, ["next"] = 0xB0,
            ["media_prev"] = 0xB1, ["prev"] = 0xB1,
            ["media_play_pause"] = 0xB3, ["play_pause"] = 0xB3, ["play"] = 0xB3, ["pause"] = 0xB3,
            [","] = 0xBC, ["comma"] = 0xBC, ["komma"] = 0xBC,
            ["."] = 0xBE, ["period"] = 0xBE, ["dot"] = 0xBE, ["punkt"] = 0xBE,
            ["-"] = 0xBD, ["minus"] = 0xBD, ["dash"] = 0xBD,
            ["+"] = 0xBB, ["plus"] = 0xBB, ["="] = 0xBB, ["equals"] = 0xBB,
            ["/"] = 0xBF, ["slash"] = 0xBF,
            [";"] = 0xBA, ["semicolon"] = 0xBA,
            ["["] = 0xDB, ["]"] = 0xDD, ["\\"] = 0xDC, ["'"] = 0xDE, ["`"] = 0xC0,
            ["insert"] = 0x2D, ["ins"] = 0x2D, ["einfg"] = 0x2D,
            ["printscreen"] = 0x2C, ["prtsc"] = 0x2C,
            ["numpad0"] = 0x60, ["numpad1"] = 0x61, ["numpad2"] = 0x62, ["numpad3"] = 0x63,
            ["numpad4"] = 0x64, ["numpad5"] = 0x65, ["numpad6"] = 0x66, ["numpad7"] = 0x67,
            ["numpad8"] = 0x68, ["numpad9"] = 0x69
        };

        public static Point ResolveScreenPoint(double rawX, double rawY, Rectangle monitorBounds)
        {
            int px = rawX switch
            {
                >= 0.0 and <= 1.0 => monitorBounds.Left + (int)Math.Round(rawX * monitorBounds.Width),
                > 1.0 and <= 1000.0 => monitorBounds.Left + (int)Math.Round((rawX / 1000.0) * monitorBounds.Width),
                _ => (int)Math.Round(rawX)
            };
            int py = rawY switch
            {
                >= 0.0 and <= 1.0 => monitorBounds.Top + (int)Math.Round(rawY * monitorBounds.Height),
                > 1.0 and <= 1000.0 => monitorBounds.Top + (int)Math.Round((rawY / 1000.0) * monitorBounds.Height),
                _ => (int)Math.Round(rawY)
            };
            px = Math.Clamp(px, monitorBounds.Left + 2, monitorBounds.Right - 2);
            py = Math.Clamp(py, monitorBounds.Top + 2, monitorBounds.Bottom - 2);
            return new Point(px, py);
        }

        private static (int dx, int dy) ToVirtualDeskCoords(int absX, int absY)
        {
            int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            int vw = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
            int vh = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));

            int dx = (int)Math.Round(((absX - vx) * 65535.0) / Math.Max(1, vw - 1));
            int dy = (int)Math.Round(((absY - vy) * 65535.0) / Math.Max(1, vh - 1));
            return (dx, dy);
        }

        private static void MoveMouseAbsolute(int absX, int absY)
        {
            var (dx, dy) = ToVirtualDeskCoords(absX, absY);
            var inputs = new[]
            {
                new NativeMethods.INPUT
                {
                    type = NativeMethods.INPUT_MOUSE,
                    U = new NativeMethods.InputUnion
                    {
                        mi = new NativeMethods.MOUSEINPUT
                        {
                            dx = dx,
                            dy = dy,
                            dwFlags = NativeMethods.MOUSEEVENTF_MOVE | NativeMethods.MOUSEEVENTF_ABSOLUTE | NativeMethods.MOUSEEVENTF_VIRTUALDESK
                        }
                    }
                }
            };
            NativeMethods.SendInput(1, inputs, InputSize);
            NativeMethods.SetCursorPos(absX, absY);
        }

        public static async Task ClickAbsoluteAsync(int absX, int absY, bool rightClick = false, bool doubleClick = false)
        {
            MoveMouseAbsolute(absX, absY);
            await Task.Delay(55);

            uint down = rightClick ? NativeMethods.MOUSEEVENTF_RIGHTDOWN : NativeMethods.MOUSEEVENTF_LEFTDOWN;
            uint up = rightClick ? NativeMethods.MOUSEEVENTF_RIGHTUP : NativeMethods.MOUSEEVENTF_LEFTUP;

            void DoClick()
            {
                var clickInputs = new[]
                {
                    new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE, U = new NativeMethods.InputUnion { mi = new NativeMethods.MOUSEINPUT { dwFlags = down } } },
                    new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE, U = new NativeMethods.InputUnion { mi = new NativeMethods.MOUSEINPUT { dwFlags = up } } }
                };
                NativeMethods.SendInput((uint)clickInputs.Length, clickInputs, InputSize);
            }

            DoClick();
            if (doubleClick)
            {
                await Task.Delay(70);
                DoClick();
            }
            await Task.Delay(120);
        }

        public static async Task DragAbsoluteAsync(int x1, int y1, int x2, int y2)
        {
            MoveMouseAbsolute(x1, y1);
            await Task.Delay(60);

            var down = new[] { new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE, U = new NativeMethods.InputUnion { mi = new NativeMethods.MOUSEINPUT { dwFlags = NativeMethods.MOUSEEVENTF_LEFTDOWN } } } };
            NativeMethods.SendInput(1, down, InputSize);
            await Task.Delay(60);

            const int steps = 12;
            for (int i = 1; i <= steps; i++)
            {
                int ix = x1 + (int)Math.Round((x2 - x1) * (i / (double)steps));
                int iy = y1 + (int)Math.Round((y2 - y1) * (i / (double)steps));
                MoveMouseAbsolute(ix, iy);
                await Task.Delay(18);
            }

            var up = new[] { new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE, U = new NativeMethods.InputUnion { mi = new NativeMethods.MOUSEINPUT { dwFlags = NativeMethods.MOUSEEVENTF_LEFTUP } } } };
            NativeMethods.SendInput(1, up, InputSize);
            await Task.Delay(120);
        }

        public static async Task ScrollAsync(string direction, int notches = 5)
        {
            int delta = direction.Equals("up", StringComparison.OrdinalIgnoreCase) ? 120 * notches : -120 * notches;
            var inputs = new[]
            {
                new NativeMethods.INPUT
                {
                    type = NativeMethods.INPUT_MOUSE,
                    U = new NativeMethods.InputUnion
                    {
                        mi = new NativeMethods.MOUSEINPUT
                        {
                            mouseData = unchecked((uint)delta),
                            dwFlags = NativeMethods.MOUSEEVENTF_WHEEL
                        }
                    }
                }
            };
            NativeMethods.SendInput(1, inputs, InputSize);
            await Task.Delay(220);
        }

        public static async Task TypeUnicodeTextAsync(string text, bool submit = false)
        {
            if (text.Trim() == "{{CLIPBOARD}}")
            {
                await SendHotkeyAsync("Ctrl+V");
                if (submit)
                {
                    await Task.Delay(140);
                    await SendHotkeyAsync("Enter");
                }
                return;
            }

            foreach (char c in text)
            {
                if (c == '\r') continue;
                if (c == '\n')
                {
                    await SendVirtualKeyAsync(0x0D);
                    continue;
                }
                var inputs = new[]
                {
                    new NativeMethods.INPUT
                    {
                        type = NativeMethods.INPUT_KEYBOARD,
                        U = new NativeMethods.InputUnion
                        {
                            ki = new NativeMethods.KEYBDINPUT { wVk = 0, wScan = c, dwFlags = NativeMethods.KEYEVENTF_UNICODE }
                        }
                    },
                    new NativeMethods.INPUT
                    {
                        type = NativeMethods.INPUT_KEYBOARD,
                        U = new NativeMethods.InputUnion
                        {
                            ki = new NativeMethods.KEYBDINPUT { wVk = 0, wScan = c, dwFlags = NativeMethods.KEYEVENTF_UNICODE | NativeMethods.KEYEVENTF_KEYUP }
                        }
                    }
                };
                NativeMethods.SendInput(2, inputs, InputSize);
                await Task.Delay(6);
            }

            if (submit)
            {
                await Task.Delay(140);
                await SendVirtualKeyAsync(0x0D);
            }
        }

        public static async Task SendVirtualKeyAsync(ushort vk)
        {
            var inputs = new[]
            {
                new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD, U = new NativeMethods.InputUnion { ki = new NativeMethods.KEYBDINPUT { wVk = vk } } },
                new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD, U = new NativeMethods.InputUnion { ki = new NativeMethods.KEYBDINPUT { wVk = vk, dwFlags = NativeMethods.KEYEVENTF_KEYUP } } }
            };
            NativeMethods.SendInput(2, inputs, InputSize);
            await Task.Delay(70);
        }

        public static async Task<bool> SendHotkeyAsync(string combo)
        {
            string normalized = (combo ?? "").Trim();
            if (string.IsNullOrEmpty(normalized)) return false;

            // Preserve trailing '+' in combos like "Ctrl++" or "Ctrl+Shift++"
            if (normalized == "+")
            {
                normalized = "plus";
            }
            else if (normalized.EndsWith("++", StringComparison.Ordinal))
            {
                normalized = normalized[..^1] + "plus";
            }

            var parts = normalized.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return false;

            var vks = new List<ushort>();
            foreach (string raw in parts)
            {
                if (KeyMap.TryGetValue(raw, out ushort mapped))
                {
                    vks.Add(mapped);
                }
                else if (raw.Length == 1 && char.IsLetterOrDigit(raw[0]))
                {
                    vks.Add((ushort)char.ToUpperInvariant(raw[0]));
                }
                else if (raw.Length == 1)
                {
                    short vkScan = NativeMethods.VkKeyScanW(raw[0]);
                    if (vkScan == -1) return false;
                    ushort vk = (ushort)(vkScan & 0xFF);
                    byte shiftState = (byte)((vkScan >> 8) & 0xFF);
                    if ((shiftState & 1) != 0 && !vks.Contains(0x10)) vks.Add(0x10); // Shift
                    vks.Add(vk);
                }
                else
                {
                    return false;
                }
            }

            // Press down in order, release in reverse
            foreach (ushort vk in vks)
            {
                var down = new[] { new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD, U = new NativeMethods.InputUnion { ki = new NativeMethods.KEYBDINPUT { wVk = vk } } } };
                NativeMethods.SendInput(1, down, InputSize);
                await Task.Delay(22);
            }
            await Task.Delay(35);
            for (int i = vks.Count - 1; i >= 0; i--)
            {
                var up = new[] { new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD, U = new NativeMethods.InputUnion { ki = new NativeMethods.KEYBDINPUT { wVk = vks[i], dwFlags = NativeMethods.KEYEVENTF_KEYUP } } } };
                NativeMethods.SendInput(1, up, InputSize);
                await Task.Delay(20);
            }
            await Task.Delay(110);
            return true;
        }

        public static void SpeakAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
                    if (sapiType == null) return;
                    dynamic? voice = Activator.CreateInstance(sapiType);
                    voice?.Speak(text.Length > 240 ? text[..240] : text, 1);
                }
                catch { }
            });
        }
    }
}
