using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AuraWindows.Models;

namespace AuraWindows.Core
{
    public static class DeviceScanner
    {
        private static readonly Dictionary<string, (string Name, string Target)> BuiltinAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["explorer"] = ("Windows Explorer", "explorer.exe"),
            ["datei-explorer"] = ("Windows Explorer", "explorer.exe"),
            ["rechner"] = ("Rechner", "calc.exe"),
            ["calculator"] = ("Rechner", "calc.exe"),
            ["editor"] = ("Editor (Notepad)", "notepad.exe"),
            ["notepad"] = ("Editor (Notepad)", "notepad.exe"),
            ["paint"] = ("Paint", "mspaint.exe"),
            ["einstellungen"] = ("Windows Einstellungen", "ms-settings:"),
            ["settings"] = ("Windows Einstellungen", "ms-settings:"),
            ["task-manager"] = ("Task-Manager", "taskmgr.exe"),
            ["taskmanager"] = ("Task-Manager", "taskmgr.exe"),
            ["terminal"] = ("Windows Terminal", "wt.exe"),
            ["powershell"] = ("PowerShell", "powershell.exe"),
            ["cmd"] = ("Eingabeaufforderung", "cmd.exe"),
            ["snipping tool"] = ("Snipping Tool", "ms-screenclip:")
        };

        public static DeviceProfileData ScanDevice()
        {
            var apps = new List<InstalledApp>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddApp(string name, string target, string kind)
            {
                string clean = name.Trim();
                if (string.IsNullOrWhiteSpace(clean) || string.IsNullOrWhiteSpace(target)) return;
                if (clean.Contains("uninstall", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("deinstall", StringComparison.OrdinalIgnoreCase)) return;
                if (seen.Add(clean))
                {
                    apps.Add(new InstalledApp { Name = clean, LaunchTarget = target, Kind = kind });
                }
            }

            // 1. Scan Start Menu .lnk shortcuts (All Users + Current User)
            string[] startMenuRoots =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs")
            };

            foreach (string root in startMenuRoots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (string lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileNameWithoutExtension(lnk);
                        AddApp(name, lnk, "shortcut");
                    }
                }
                catch { }
            }

            // 2. Scan UWP / Microsoft Store & Start Apps via fast PowerShell Get-StartApps (5s timeout)
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -NonInteractive -Command \"Get-StartApps | Select-Object Name, AppID | ConvertTo-Json -Compress\"",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    string json = proc.StandardOutput.ReadToEnd();
                    if (proc.WaitForExit(5000) && !string.IsNullOrWhiteSpace(json))
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in doc.RootElement.EnumerateArray())
                            {
                                string n = item.TryGetProperty("Name", out var np) ? np.GetString() ?? "" : "";
                                string a = item.TryGetProperty("AppID", out var ap) ? ap.GetString() ?? "" : "";
                                if (!string.IsNullOrWhiteSpace(n) && !string.IsNullOrWhiteSpace(a))
                                    AddApp(n, $"shell:AppsFolder\\{a}", "uwp");
                            }
                        }
                    }
                }
            }
            catch { }

            // 3. Ensure built-in Windows tools exist
            foreach (var kv in BuiltinAliases)
            {
                AddApp(kv.Value.Name, kv.Value.Target, "builtin");
            }

            apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            var profile = new DeviceProfileData
            {
                MachineName = Environment.MachineName,
                OsVersion = $"Windows 11 ({Environment.OSVersion.Version})",
                ScannedAt = DateTime.Now.ToString("dd.MM.yyyy HH:mm"),
                Apps = apps
            };

            AuraStorage.SaveDeviceProfile(profile);
            return profile;
        }

        public static DeviceProfileData GetOrScanProfile()
        {
            var existing = AuraStorage.LoadDeviceProfile();
            if (existing != null && existing.Apps.Count > 0) return existing;
            return ScanDevice();
        }

        public static InstalledApp? ResolveApp(string query)
        {
            string q = query.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(q)) return null;

            if (BuiltinAliases.TryGetValue(q, out var alias))
                return new InstalledApp { Name = alias.Name, LaunchTarget = alias.Target, Kind = "builtin" };

            var profile = GetOrScanProfile();

            // Exact match
            var exact = profile.Apps.FirstOrDefault(a => a.Name.Equals(q, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            // Common shorthand mappings
            if (q is "vs code" or "vscode" or "code")
                return profile.Apps.FirstOrDefault(a => a.Name.Contains("Visual Studio Code", StringComparison.OrdinalIgnoreCase))
                    ?? new InstalledApp { Name = "Visual Studio Code", LaunchTarget = "code", Kind = "builtin" };

            if (q is "edge" or "microsoft edge")
                return profile.Apps.FirstOrDefault(a => a.Name.Contains("Microsoft Edge", StringComparison.OrdinalIgnoreCase))
                    ?? new InstalledApp { Name = "Microsoft Edge", LaunchTarget = "msedge.exe", Kind = "builtin" };

            if (q is "firefox" or "mozilla firefox")
                return profile.Apps.FirstOrDefault(a => a.Name.Contains("Firefox", StringComparison.OrdinalIgnoreCase));

            // Scored fuzzy match (prefix > substring > token match > Levenshtein <= 2)
            var qTokens = q.Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
            InstalledApp? best = null;
            int bestScore = 0;

            foreach (var app in profile.Apps)
            {
                string l = app.Name.ToLowerInvariant();
                int score = 0;
                if (l.StartsWith(q)) score = 92;
                else if (l.Contains(q)) score = 80;
                else if (qTokens.Length > 0 && qTokens.All(t => l.Contains(t))) score = 70;
                else if (q.Length >= 4 && Levenshtein(q, l) <= 2) score = 62;

                if (score > 0 && app.Kind == "shortcut") score += 4;
                if (score > bestScore || (score == bestScore && score > 0 && best != null && app.Name.Length < best.Name.Length))
                {
                    bestScore = score;
                    best = app;
                }
            }
            return best;
        }

        private static int Levenshtein(string a, string b)
        {
            if (a == b) return 0;
            if (a.Length == 0) return b.Length;
            if (b.Length == 0) return a.Length;
            if (Math.Abs(a.Length - b.Length) > 3) return 99;
            int[] prev = new int[b.Length + 1];
            int[] curr = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                curr[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                }
                Array.Copy(curr, prev, b.Length + 1);
            }
            return prev[b.Length];
        }

        public static string BuildCompactSummary()
        {
            var p = GetOrScanProfile();
            var notable = p.Apps
                .Where(a => new[] { "Firefox", "Edge", "Chrome", "Code", "WhatsApp", "Spotify", "Word", "Excel", "PowerPoint", "Outlook", "Teams", "Figma", "Blender", "Ableton", "Discord", "Rechner", "Editor" }
                    .Any(k => a.Name.Contains(k, StringComparison.OrdinalIgnoreCase)))
                .Select(a => a.Name)
                .Distinct()
                .Take(16)
                .ToList();
            return $"PC: {p.MachineName} ({p.OsVersion}) · {p.Apps.Count} installierte Apps indexiert\nWICHTIGE APPS: {(notable.Count > 0 ? string.Join(", ", notable) : "Standard Windows-Apps")}";
        }
    }
}
