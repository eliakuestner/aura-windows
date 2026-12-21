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
            ["gemini-4-hydrogen"] = 20,
            ["gemini-3.5-flash-lite"] = 500,
            ["gemini-3.1-flash-lite"] = 500,
            ["gemma-4-26b"] = 14400
        };

        private static readonly string[] FastPool = { "gemini-3.5-flash-lite", "gemini-3.1-flash-lite" };
        private static readonly string[] FallbackChain = { "gemini-3.5-flash-lite", "gemini-3.1-flash-lite", "gemma-4-26b", "gemini-4-hydrogen" };

        private static readonly Dictionary<string, List<long>> ModelCallTimestamps = new();
        private static int _fastPoolCursor;

        private const long SessionTtlMs = 45L * 60L * 1000L;
        private const int MaxReports = 25;
        private const int MaxEntriesPerReport = 200;

        private static string? _activeRunId;
        private static string? _lastRunId;

        public static event Action? OnDebugReportsChanged;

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
        public static AuraConfig LoadConfig() => ReadJson(ConfigPath, () => new AuraConfig());
        public static void SaveConfig(AuraConfig cfg) => WriteJson(ConfigPath, cfg);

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

        public static string SelectModelForPhase(AuraConfig cfg, string phase)
        {
            var q = GetQuotaState();
            bool UnderLimit(string m) => !ModelDailyLimits.TryGetValue(m, out int lim) || (q.Counts.TryGetValue(m, out int used) ? used : 0) < lim;

            if (cfg.AutoRouting)
            {
                if (phase == "escalate" && UnderLimit("gemini-4-hydrogen") && GetRecentRpm("gemini-4-hydrogen") < 4)
                    return "gemini-4-hydrogen";

                var candidates = FastPool.Where(m => UnderLimit(m) && GetRecentRpm(m) < 12).ToList();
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
                string manual = string.IsNullOrWhiteSpace(cfg.Model) ? "gemini-3.5-flash-lite" : cfg.Model;
                if (UnderLimit(manual)) return manual;
            }

            foreach (string fb in FallbackChain)
            {
                if (UnderLimit(fb)) return fb;
            }
            return "gemini-3.5-flash-lite";
        }

        public static string? GetNextFallbackModel(string currentModel)
        {
            int idx = Array.IndexOf(FallbackChain, currentModel);
            if (idx >= 0 && idx < FallbackChain.Length - 1)
                return FallbackChain[idx + 1];
            return currentModel == "gemini-3.5-flash-lite" ? "gemini-3.1-flash-lite" : null;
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
                Summary = summary.Length > 420 ? summary[..420] : summary,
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
                    string sum = summary.Length > 320 ? summary[..320] : summary;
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
