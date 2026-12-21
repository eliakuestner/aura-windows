using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using AuraWindows.Models;

namespace AuraWindows.Core
{
    public static class WindowsTools
    {
        private static readonly Dictionary<string, string> SettingsUriMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["wifi"] = "ms-settings:network-wifi",
            ["wlan"] = "ms-settings:network-wifi",
            ["network"] = "ms-settings:network-status",
            ["netzwerk"] = "ms-settings:network-status",
            ["bluetooth"] = "ms-settings:bluetooth",
            ["sound"] = "ms-settings:sound",
            ["ton"] = "ms-settings:sound",
            ["audio"] = "ms-settings:sound",
            ["display"] = "ms-settings:display",
            ["bildschirm"] = "ms-settings:display",
            ["anzeige"] = "ms-settings:display",
            ["apps"] = "ms-settings:appsfeatures",
            ["update"] = "ms-settings:windowsupdate",
            ["windowsupdate"] = "ms-settings:windowsupdate",
            ["battery"] = "ms-settings:powersleep",
            ["akku"] = "ms-settings:powersleep",
            ["energie"] = "ms-settings:powersleep",
            ["notifications"] = "ms-settings:notifications",
            ["benachrichtigungen"] = "ms-settings:notifications",
            ["personalization"] = "ms-settings:personalization",
            ["design"] = "ms-settings:personalization"
        };

        public static string ExpandUserPath(string rawPath)
        {
            string p = rawPath.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(p)) return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (p.Equals("desktop", StringComparison.OrdinalIgnoreCase)) return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (p.Equals("documents", StringComparison.OrdinalIgnoreCase) || p.Equals("dokumente", StringComparison.OrdinalIgnoreCase))
                return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (p.Equals("downloads", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (p.StartsWith("~/") || p.StartsWith("~\\"))
                p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), p[2..]);
            return Environment.ExpandEnvironmentVariables(p);
        }

        public static ToolExecutionResult OpenApp(string query)
        {
            // First check if an already running window matches -> focus it instead of spawning duplicates!
            var running = UiaScanner.GetOpenWindows(20);
            var existing = running.FirstOrDefault(w =>
                w.ProcessName.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                w.Title.Contains(query, StringComparison.OrdinalIgnoreCase));

            var resolved = DeviceScanner.ResolveApp(query);
            if (resolved == null)
            {
                if (existing != null) return FocusWindow(query);
                // Last resort: try raw executable name
                try
                {
                    Process.Start(new ProcessStartInfo(query) { UseShellExecute = true });
                    return new ToolExecutionResult { Success = true, Log = $"open_app \"{query}\" (direkt) -> ok", DelayAfterMs = 1300, ForceVisionNext = true };
                }
                catch (Exception ex)
                {
                    return new ToolExecutionResult { Success = false, Log = $"open_app \"{query}\" -> App nicht gefunden ({ex.Message})", DelayAfterMs = 300 };
                }
            }

            try
            {
                if (resolved.Kind == "uwp")
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", resolved.LaunchTarget) { UseShellExecute = true });
                }
                else
                {
                    Process.Start(new ProcessStartInfo(resolved.LaunchTarget) { UseShellExecute = true });
                }
                return new ToolExecutionResult
                {
                    Success = true,
                    Log = $"open_app \"{resolved.Name}\" ({resolved.Kind}) -> gestartet",
                    DelayAfterMs = 1500,
                    ForceVisionNext = true
                };
            }
            catch (Exception ex)
            {
                return new ToolExecutionResult { Success = false, Log = $"open_app \"{resolved.Name}\" -> Fehler: {ex.Message}", DelayAfterMs = 300 };
            }
        }

        public static ToolExecutionResult FocusWindow(string query)
        {
            string q = query.Trim();
            var windows = UiaScanner.GetOpenWindows(25);
            var match = windows.FirstOrDefault(w =>
                w.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                w.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase));

            if (match == null)
            {
                return new ToolExecutionResult { Success = false, Log = $"focus_window \"{q}\" -> Kein offenes Fenster gefunden.", DelayAfterMs = 250 };
            }

            if (NativeMethods.IsIconic(match.Hwnd))
                NativeMethods.ShowWindow(match.Hwnd, NativeMethods.SW_RESTORE);
            else
                NativeMethods.ShowWindow(match.Hwnd, NativeMethods.SW_SHOW);

            NativeMethods.SetForegroundWindow(match.Hwnd);
            return new ToolExecutionResult
            {
                Success = true,
                Log = $"focus_window -> \"{match.Title}\" ({match.ProcessName}) in den Vordergrund geholt.",
                DelayAfterMs = 650,
                ForceVisionNext = true
            };
        }

        public static ToolExecutionResult OpenUrl(string url)
        {
            string u = url.Trim();
            if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                u = "https://" + u;
            try
            {
                Process.Start(new ProcessStartInfo(u) { UseShellExecute = true });
                return new ToolExecutionResult { Success = true, Log = $"open_url \"{u}\" -> im Standard-Browser geöffnet", DelayAfterMs = 1600, ForceVisionNext = true };
            }
            catch (Exception ex)
            {
                return new ToolExecutionResult { Success = false, Log = $"open_url Fehler: {ex.Message}", DelayAfterMs = 300 };
            }
        }

        public static ToolExecutionResult SearchWeb(string query)
        {
            string url = $"https://www.google.com/search?q={Uri.EscapeDataString(query.Trim())}";
            return OpenUrl(url);
        }

        public static ToolExecutionResult OpenFolder(string rawPath)
        {
            string path = ExpandUserPath(rawPath);
            if (!Directory.Exists(path))
                return new ToolExecutionResult { Success = false, Log = $"open_folder -> Ordner nicht gefunden: {path}", DelayAfterMs = 250 };
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
                return new ToolExecutionResult { Success = true, Log = $"open_folder \"{path}\" -> im Explorer geöffnet", DelayAfterMs = 1100, ForceVisionNext = true };
            }
            catch (Exception ex)
            {
                return new ToolExecutionResult { Success = false, Log = $"open_folder Fehler: {ex.Message}", DelayAfterMs = 300 };
            }
        }

        public static ToolExecutionResult ListFiles(string rawPath)
        {
            string path = ExpandUserPath(rawPath);
            if (!Directory.Exists(path))
                return new ToolExecutionResult { Success = false, Log = $"list_files -> Ordner nicht gefunden: {path}", DelayAfterMs = 200 };
            try
            {
                var dirs = Directory.EnumerateDirectories(path).Select(d => "[Ordner] " + Path.GetFileName(d)).Take(15);
                var files = Directory.EnumerateFiles(path).Select(f => Path.GetFileName(f)).Take(25);
                var all = dirs.Concat(files).ToList();
                string listing = all.Count > 0 ? string.Join(", ", all) : "(Ordner ist leer)";
                return new ToolExecutionResult { Success = true, Log = $"list_files \"{path}\" ({all.Count} Einträge): {listing}", DelayAfterMs = 200 };
            }
            catch (Exception ex)
            {
                return new ToolExecutionResult { Success = false, Log = $"list_files Fehler: {ex.Message}", DelayAfterMs = 200 };
            }
        }

        public static ToolExecutionResult ReadFile(string rawPath)
        {
            string path = ExpandUserPath(rawPath);
            if (!File.Exists(path))
                return new ToolExecutionResult { Success = false, Log = $"read_file -> Datei nicht gefunden: {path}", DelayAfterMs = 200 };
            try
            {
                string content = File.ReadAllText(path, Encoding.UTF8);
                if (content.Length > 1200) content = content[..1200] + "… (gekürzt)";
                return new ToolExecutionResult { Success = true, Log = $"read_file \"{path}\":\n{content}", DelayAfterMs = 200 };
            }
            catch (Exception ex)
            {
                return new ToolExecutionResult { Success = false, Log = $"read_file Fehler: {ex.Message}", DelayAfterMs = 200 };
            }
        }

        public static ToolExecutionResult CreateFile(string rawPath, string content)
        {
            string path = ExpandUserPath(rawPath);
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, content, Encoding.UTF8);
                return new ToolExecutionResult { Success = true, Log = $"create_file \"{path}\" ({content.Length} Zeichen) -> gespeichert", DelayAfterMs = 250 };
            }
            catch (Exception ex)
            {
                return new ToolExecutionResult { Success = false, Log = $"create_file Fehler: {ex.Message}", DelayAfterMs = 250 };
            }
        }

        public static string ReadClipboardSafe()
        {
            string result = "";
            try
            {
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    if (Clipboard.ContainsText()) result = Clipboard.GetText() ?? "";
                });
            }
            catch { }
            return result.Trim();
        }

        public static ToolExecutionResult WriteClipboard(string text)
        {
            try
            {
                Application.Current?.Dispatcher.Invoke(() => Clipboard.SetText(text));
                return new ToolExecutionResult { Success = true, Log = $"clipboard_write -> \"{text.Substring(0, Math.Min(60, text.Length))}\" in Zwischenablage kopiert", DelayAfterMs = 150 };
            }
            catch (Exception ex)
            {
                return new ToolExecutionResult { Success = false, Log = $"clipboard_write Fehler: {ex.Message}", DelayAfterMs = 150 };
            }
        }

        public static async Task<ToolExecutionResult> MediaControlAsync(string command)
        {
            string key = command.Trim().ToLowerInvariant() switch
            {
                "play" or "pause" or "play_pause" => "media_play_pause",
                "next" or "skip" => "media_next",
                "prev" or "previous" or "back" => "media_prev",
                "volume_up" or "vol_up" or "lauter" => "volume_up",
                "volume_down" or "vol_down" or "leiser" => "volume_down",
                "mute" or "stumm" => "volume_mute",
                _ => "media_play_pause"
            };
            int repeat = (key is "volume_up" or "volume_down") ? 4 : 1;
            for (int i = 0; i < repeat; i++)
            {
                await InputController.SendHotkeyAsync(key);
            }
            return new ToolExecutionResult { Success = true, Log = $"media_control \"{command}\" -> ausgeführt", DelayAfterMs = 300 };
        }

        public static ToolExecutionResult OpenSettings(string section)
        {
            string uri = SettingsUriMap.TryGetValue(section.Trim(), out string? mapped) ? mapped : "ms-settings:";
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return new ToolExecutionResult
                {
                    Success = true,
                    Log = $"open_settings \"{section}\" ({uri}) -> Windows Einstellungen geöffnet",
                    DelayAfterMs = 1300,
                    NeedsFollowUpClick = true,
                    ForceVisionNext = true
                };
            }
            catch (Exception ex)
            {
                return new ToolExecutionResult { Success = false, Log = $"open_settings Fehler: {ex.Message}", DelayAfterMs = 300 };
            }
        }

        public static async Task<ToolExecutionResult> RunPowerShellAsync(string command)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{command.Replace("\"", "\\\"")}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                using var proc = Process.Start(psi);
                if (proc == null)
                    return new ToolExecutionResult { Success = false, Log = "run_powershell -> Prozess konnte nicht gestartet werden." };

                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();
                bool exited = await Task.Run(() => proc.WaitForExit(12000));
                if (!exited)
                {
                    try { proc.Kill(true); } catch { }
                    return new ToolExecutionResult { Success = false, Log = "run_powershell -> Timeout nach 12s." };
                }

                string stdout = (await stdoutTask).Trim();
                string stderr = (await stderrTask).Trim();
                string combined = !string.IsNullOrWhiteSpace(stdout) ? stdout : stderr;
                if (combined.Length > 700) combined = combined[..700] + "…";
                return new ToolExecutionResult
                {
                    Success = proc.ExitCode == 0,
                    Log = $"run_powershell (Exit={proc.ExitCode}): {(string.IsNullOrWhiteSpace(combined) ? "(keine Ausgabe)" : combined)}",
                    DelayAfterMs = 350
                };
            }
            catch (Exception ex)
            {
                return new ToolExecutionResult { Success = false, Log = $"run_powershell Fehler: {ex.Message}", DelayAfterMs = 300 };
            }
        }
    }
}
