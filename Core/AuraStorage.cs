using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AuraWindows.Models;

namespace AuraWindows.Core
{
    public static class AuraStorage
    {
        private static readonly object SyncLock = new();
        private static readonly string AppDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AURA"
        );
        private static readonly string ConfigPath = Path.Combine(AppDir, "config.json");
        private static readonly string QuotaPath = Path.Combine(AppDir, "quota.json");
        private static readonly string MemoryPath = Path.Combine(AppDir, "session_memory.json");
        private static readonly string DebugPath = Path.Combine(AppDir, "debug_reports.json");
        private static readonly string DevicePath = Path.Combine(AppDir, "device_profile.json");

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public static readonly Dictionary<string, int> ModelDailyLimits = new()
        {
            ["gemini-3.1-flash-lite"] = 500,
            ["gemini-3.8-flash"] = 250,
            ["gemma-4-26b-a4b-it"] = 14400,
            ["gemma-4-31b-it"] = 14400,
            ["gemini-3.5-flash-lite"] = 500,
            ["gemini-4-hydrogen"] = 20
        };

        // Proven ultra-fast UIA pool (1-2s latency): 3.1-flash-lite #1, 3.5-flash-lite #2, 3.8-flash #3
        private static readonly string[] FastPool =
        {
            "gemini-3.1-flash-lite",
            "gemini-3.5-flash-lite",
            "gemini-3.8-flash"
        };

        // High-accuracy Vision/Escalation pool (all support Vision + fast LOW thinking; no slow image-less Hydrogen!)
        private static readonly string[] VisionPool =
        {
            "gemini-3.8-flash",
            "gemini-3.1-flash-lite",
            "gemini-3.5-flash-lite",
            "gemma-4-26b-a4b-it",
            "gemma-4-31b-it"
        };

        // Automatic fallback chain (all fast & vision-capable; gemini-4-hydrogen stays manual-only to prevent 30s freezes)
        private static readonly string[] FallbackChain =
        {
            "gemini-3.1-flash-lite",
            "gemini-3.5-flash-lite",
            "gemini-3.8-flash",
            "gemma-4-26b-a4b-it",
            "gemma-4-31b-it"
        };

        private static readonly Dictionary<string, List<long>> ModelCallTimestamps = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, long> ModelCooldownUntilMs = new(StringComparer.OrdinalIgnoreCase);
        private static int _fastPoolCursor;

        private const long SessionTtlMs = 45L * 60L * 1000L;
        private const int MaxReports = 25;
        private const int MaxEntriesPerReport = 200;

        private static string? _activeRunId;
        private static string? _lastRunId;

        public static event Action? OnDebugReportsChanged;
        public static event Action? OnConfigChanged;

        static AuraStorage()
        {
            Directory.CreateDirectory(AppDir);
        }

        private static T ReadJson<T>(string path, Func<T> fallback)
        {
            lock (SyncLock)
            {
                try
                {
                    if (!File.Exists(path)) return fallback();
                    string raw = File.ReadAllText(path, Encoding.UTF8);
                    return JsonSerializer.Deserialize<T>(raw, JsonOpts) ?? fallback();
                }
                catch
                {
                    return fallback();
                }
            }
        }

        private static void WriteJson<T>(string path, T value)
        {
            lock (SyncLock)
            {
                Directory.CreateDirectory(AppDir);
                File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOpts), Encoding.UTF8);
            }
        }

        // --- Config ---
        public static AuraConfig LoadConfig()
        {
            var cfg = ReadJson(ConfigPath, () => new AuraConfig());
            bool changed = false;
            if (string.Equals(cfg.Model, "gemma-4-26b", StringComparison.OrdinalIgnoreCase))
            {
                cfg.Model = "gemma-4-26b-a4b-it";
                changed = true;
            }
            else if (string.Equals(cfg.Model, "gemini-3.6-flash", StringComparison.OrdinalIgnoreCase))
            {
                cfg.Model = "gemini-3.8-flash";
                changed = true;
            }
            if (changed) SaveConfig(cfg);
            return cfg;
        }
        public static void SaveConfig(AuraConfig cfg)
        {
            WriteJson(ConfigPath, cfg);
            OnConfigChanged?.Invoke();
        }

        public static (bool Added, string Detail) RememberPreference(string rawPreference, int maxEntries = 15)
        {
            string clean = (rawPreference ?? "").Replace("\r", " ").Replace("\n", " ").Trim().TrimStart('-', '•', '*').Trim();
            if (clean.Length < 4)
                return (false, "Präferenz zu kurz oder leer – ignoriert.");
            if (clean.Length > 180) clean = clean[..180].Trim();

            lock (SyncLock)
            {
                var cfg = LoadConfig();
                var existingLines = (cfg.UserKnowledge ?? "")
                    .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .ToList();

                string normNew = clean.ToLowerInvariant();
                bool duplicate = existingLines.Any(line =>
                {
                    string normLine = line.TrimStart('-', '•', '*').Trim().ToLowerInvariant();
                    return normLine == normNew || (normLine.Length >= 8 && normLine.Contains(normNew)) || (normNew.Length >= 8 && normNew.Contains(normLine));
                });

                if (duplicate)
                    return (true, $"Präferenz bereits im Profil gespeichert: \"{clean}\"");

                existingLines.Insert(0, $"- {clean}");
                if (existingLines.Count > maxEntries)
                    existingLines = existingLines.Take(maxEntries).ToList();

                cfg.UserKnowledge = string.Join(Environment.NewLine, existingLines);
                WriteJson(ConfigPath, cfg);
            }
            OnConfigChanged?.Invoke();
            return (true, $"Dauerhaft im Profil gemerkt: \"{clean}\"");
        }

        // --- Device Profile ---
        public static DeviceProfileData? LoadDeviceProfile() => ReadJson<DeviceProfileData?>(DevicePath, () => null);
        public static void SaveDeviceProfile(DeviceProfileData profile) => WriteJson(DevicePath, profile);

        // --- Quota & Dual-Pool Auto-Routing ---
        public static QuotaState GetQuotaState()
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            var q = ReadJson(QuotaPath, () => new QuotaState { Date = today });
            if (q.Date != today)
            {
                q = new QuotaState { Date = today, Counts = new Dictionary<string, int>() };
                WriteJson(QuotaPath, q);
            }
            return q;
        }

        public static void IncrementQuota(string model)
        {
            var q = GetQuotaState();
            q.Counts[model] = q.Counts.TryGetValue(model, out int c) ? c + 1 : 1;
            WriteJson(QuotaPath, q);
        }

        public static void RecordModelCall(string model)
        {
            lock (SyncLock)
            {
                if (!ModelCallTimestamps.TryGetValue(model, out var list))
                {
                    list = new List<long>();
                    ModelCallTimestamps[model] = list;
                }
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                list.RemoveAll(ts => now - ts > 60000);
                list.Add(now);
            }
        }

        public static int GetRecentRpm(string model)
        {
            lock (SyncLock)
            {
                if (!ModelCallTimestamps.TryGetValue(model, out var list)) return 0;
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                list.RemoveAll(ts => now - ts > 60000);
                return list.Count;
            }
        }

        public static void MarkModelCooldown(string model, int seconds)
        {
            lock (SyncLock)
            {
                long until = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (seconds * 1000L);
                if (!ModelCooldownUntilMs.TryGetValue(model, out long existing) || until > existing)
                {
                    ModelCooldownUntilMs[model] = until;
                }
            }
        }

        public static void ClearModelCooldown(string model)
        {
            lock (SyncLock)
            {
                ModelCooldownUntilMs.Remove(model);
            }
        }

        public static long GetCooldownRemainingMs(string model)
        {
            lock (SyncLock)
            {
                if (!ModelCooldownUntilMs.TryGetValue(model, out long until)) return 0;
                long rem = until - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (rem <= 0)
                {
                    ModelCooldownUntilMs.Remove(model);
                    return 0;
                }
                return rem;
            }
        }

        public static bool IsModelCoolingDown(string model) => GetCooldownRemainingMs(model) > 0;

        public static string SelectModelForPhase(AuraConfig cfg, string phase)
        {
            var q = GetQuotaState();
            bool UnderLimit(string m) => !ModelDailyLimits.TryGetValue(m, out int lim) || (q.Counts.TryGetValue(m, out int used) ? used : 0) < lim;
            bool IsHealthy(string m, int maxRpm = 12) => UnderLimit(m) && !IsModelCoolingDown(m) && GetRecentRpm(m) < maxRpm;

            if (cfg.AutoRouting)
            {
                if (phase == "vision_only" || phase == "escalate")
                {
                    foreach (string vm in VisionPool)
                    {
                        if (IsHealthy(vm, 12)) return vm;
                    }
                }

                // For standard UIA turns: strongly prefer ultra-fast 3.1-flash-lite (#1), then 3.5-flash-lite (#2)
                if (IsHealthy("gemini-3.1-flash-lite", 12)) return "gemini-3.1-flash-lite";
                if (IsHealthy("gemini-3.5-flash-lite", 12)) return "gemini-3.5-flash-lite";

                var candidates = FastPool.Where(m => IsHealthy(m, 14)).ToList();
                if (candidates.Count > 0)
                {
                    candidates.Sort((a, b) => GetRecentRpm(a).CompareTo(GetRecentRpm(b)));
                    if (candidates.Count > 1 && GetRecentRpm(candidates[0]) == GetRecentRpm(candidates[1]))
                    {
                        string picked = candidates[_fastPoolCursor % candidates.Count];
                        _fastPoolCursor++;
                        return picked;
                    }
                    return candidates[0];
                }
            }
            else
            {
                string manual = string.IsNullOrWhiteSpace(cfg.Model) ? "gemini-3.1-flash-lite" : cfg.Model;
                if (IsHealthy(manual, 14)) return manual;
            }

            // Next try any healthy model across the full fallback chain
            foreach (string fb in FallbackChain)
            {
                if (IsHealthy(fb, 14)) return fb;
            }

            // If all models are currently cooling down, pick the one whose cooldown expires soonest
            var soonest = FallbackChain
                .Where(UnderLimit)
                .OrderBy(GetCooldownRemainingMs)
                .FirstOrDefault();

            return soonest ?? "gemini-3.1-flash-lite";
        }

        public static (string? Model, bool IsHealthy) GetNextFallbackModel(string currentModel, HashSet<string>? triedThisCall = null)
        {
            var q = GetQuotaState();
            bool UnderLimit(string m) => !ModelDailyLimits.TryGetValue(m, out int lim) || (q.Counts.TryGetValue(m, out int used) ? used : 0) < lim;
            bool NotTried(string m) => !string.Equals(m, currentModel, StringComparison.OrdinalIgnoreCase) && (triedThisCall == null || !triedThisCall.Contains(m));

            int startIdx = Array.IndexOf(FallbackChain, currentModel);
            var ordered = new List<string>(FallbackChain.Length);
            for (int offset = 1; offset <= FallbackChain.Length; offset++)
            {
                int idx = startIdx >= 0 ? (startIdx + offset) % FallbackChain.Length : (offset - 1) % FallbackChain.Length;
                ordered.Add(FallbackChain[idx]);
            }

            // 1. First pick: untried + healthy (not cooling down, under limit) -> 0ms instant failover!
            foreach (string m in ordered)
            {
                if (NotTried(m) && UnderLimit(m) && !IsModelCoolingDown(m))
                    return (m, true);
            }

            // 2. Second pick: any healthy model even if tried earlier in this call
            foreach (string m in ordered)
            {
                if (!string.Equals(m, currentModel, StringComparison.OrdinalIgnoreCase) && UnderLimit(m) && !IsModelCoolingDown(m))
                    return (m, true);
            }

            // 3. Third pick: all models are cooling down -> choose the one with shortest remaining cooldown
            string? soonest = ordered
                .Where(m => NotTried(m) && UnderLimit(m))
                .OrderBy(GetCooldownRemainingMs)
                .FirstOrDefault()
                ?? ordered.Where(UnderLimit).OrderBy(GetCooldownRemainingMs).FirstOrDefault();

            return (soonest, false);
        }

        // --- Session Memory ---
        public static List<SessionMemoryEntry> GetSessionMemory()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var list = ReadJson(MemoryPath, () => new List<SessionMemoryEntry>());
            var valid = list.Where(m => now - m.TimestampMs < SessionTtlMs).ToList();
            if (valid.Count != list.Count) WriteJson(MemoryPath, valid);
            return valid;
        }

        public static void SaveSessionMemory(string goal, string summary, string appName, List<string> entities)
        {
            var list = GetSessionMemory();
            list.Add(new SessionMemoryEntry
            {
                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Goal = goal.Length > 180 ? goal[..180] : goal,
                Summary = summary.Length > 600 ? summary[..600] : summary,
                AppName = appName,
                Entities = entities.Take(8).ToList()
            });
            if (list.Count > 6) list = list.Skip(list.Count - 6).ToList();
            WriteJson(MemoryPath, list);
        }

        public static void ClearSessionMemory() => WriteJson(MemoryPath, new List<SessionMemoryEntry>());

        // --- Persistent Debug Logger (Unified Chat Thread for Follow-Ups) ---
        public static List<DebugReport> GetDebugReports()
        {
            var list = ReadJson(DebugPath, () => new List<DebugReport>());
            list.Reverse();
            return list;
        }

        public static string DebugStartRun(string goal, bool isFollowUp)
        {
            lock (SyncLock)
            {
                var list = ReadJson(DebugPath, () => new List<DebugReport>());
                string timeNow = DateTime.Now.ToString("HH:mm:ss");
                if (isFollowUp && !string.IsNullOrEmpty(_lastRunId))
                {
                    var existing = list.LastOrDefault(r => r.Id == _lastRunId);
                    if (existing != null)
                    {
                        _activeRunId = _lastRunId;
                        existing.Status = "Läuft…";
                        existing.Entries.Add($"─── [{timeNow}] [FOLGEANFRAGE] {goal.Trim()} ───");
                        WriteJson(DebugPath, list);
                        OnDebugReportsChanged?.Invoke();
                        return _activeRunId;
                    }
                }

                string id = $"run_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
                _activeRunId = id;
                _lastRunId = id;
                string title = string.IsNullOrWhiteSpace(goal) ? "Unbenannte Anfrage" : goal.Trim();
                if (title.Length > 120) title = title[..120];
                list.Add(new DebugReport
                {
                    Id = id,
                    Title = title,
                    StartedAt = DateTime.Now.ToString("dd.MM. HH:mm:ss"),
                    Status = "Läuft…",
                    Summary = "",
                    Entries = new List<string> { $"[{timeNow}] [START] Anfrage: {goal.Trim()}" }
                });
                if (list.Count > MaxReports) list = list.Skip(list.Count - MaxReports).ToList();
                WriteJson(DebugPath, list);
                OnDebugReportsChanged?.Invoke();
                return id;
            }
        }

        public static void DebugLog(string tag, string message)
        {
            lock (SyncLock)
            {
                if (string.IsNullOrEmpty(_activeRunId)) return;
                var list = ReadJson(DebugPath, () => new List<DebugReport>());
                var target = list.LastOrDefault(r => r.Id == _activeRunId);
                if (target == null || target.Entries.Count >= MaxEntriesPerReport) return;
                string trimmed = message.Length > 420 ? message[..420] : message;
                target.Entries.Add($"[{DateTime.Now:HH:mm:ss}] [{tag}] {trimmed}");
                WriteJson(DebugPath, list);
                OnDebugReportsChanged?.Invoke();
            }
        }

        public static void DebugFinishRun(string status, string summary)
        {
            lock (SyncLock)
            {
                if (string.IsNullOrEmpty(_activeRunId)) return;
                var list = ReadJson(DebugPath, () => new List<DebugReport>());
                var target = list.LastOrDefault(r => r.Id == _activeRunId);
                if (target != null)
                {
                    string sum = summary.Length > 600 ? summary[..600] : summary;
                    target.Status = status;
                    target.Summary = sum;
                    target.Entries.Add($"[{DateTime.Now:HH:mm:ss}] [ENDE] Status={status} | {sum}");
                    WriteJson(DebugPath, list);
                }
                _activeRunId = null;
                OnDebugReportsChanged?.Invoke();
            }
        }

        public static void ClearDebugReports()
        {
            lock (SyncLock)
            {
                _activeRunId = null;
                _lastRunId = null;
                WriteJson(DebugPath, new List<DebugReport>());
                OnDebugReportsChanged?.Invoke();
            }
        }

        public static string FormatReportAsText(DebugReport report)
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== AURA WINDOWS DEBUG-BERICHT ===");
            sb.AppendLine($"Anfrage: {report.Title}");
            sb.AppendLine($"Zeit: {report.StartedAt}");
            sb.AppendLine($"Status: {report.Status}");
            if (!string.IsNullOrWhiteSpace(report.Summary))
                sb.AppendLine($"Ergebnis: {report.Summary}");
            sb.AppendLine("--- Protokoll ---");
            foreach (var entry in report.Entries)
                sb.AppendLine(entry);
            return sb.ToString().Trim();
        }
    }
}
