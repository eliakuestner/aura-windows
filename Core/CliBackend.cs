using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AuraWindows.Models;

namespace AuraWindows.Core
{
    public static class CliBackend
    {
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        private static readonly string TmpDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AURA", "tmp"
        );
        private static readonly string SchemaPath = Path.Combine(TmpDir, "aura_step_schema.json");
        private static readonly string ScreenImagePath = Path.Combine(TmpDir, "screen.jpg");
        private static readonly string VoiceWavPath = Path.Combine(TmpDir, "voice.wav");
        private static readonly string TaskFilePath = Path.Combine(TmpDir, "delegated_task.md");

        private static readonly SemaphoreSlim AgySessionLock = new(1, 1);
        private static Process? _agySessionProc;
        private static readonly StringBuilder AgyStderrBuf = new();
        private static string _agySessionModel = "";
        private static bool _agySessionUsesSchema = true;
        private static int _agySessionTurns;
        private static bool _schemaWrittenThisRun;

        // Clean strict JSON Schema (no union type arrays, written strictly WITHOUT UTF-8 BOM for Go's json.Unmarshal!)
        private static readonly string StepJsonSchema = """
{
  "type": "object",
  "properties": {
    "plan": {
      "type": "array",
      "items": { "type": "string" }
    },
    "save_note": { "type": "string" },
    "entities": {
      "type": "array",
      "items": { "type": "string" }
    },
    "thought": { "type": "string" },
    "actions": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "action": { "type": "string" },
          "id": { "type": "integer" },
          "text": { "type": "string" },
          "query": { "type": "string" },
          "path": { "type": "string" },
          "target": { "type": "string" },
          "command": { "type": "string" },
          "direction": { "type": "string" },
          "submit": { "type": "boolean" },
          "x": { "type": "number" },
          "y": { "type": "number" },
          "x2": { "type": "number" },
          "y2": { "type": "number" }
        },
        "required": ["action"]
      }
    },
    "done": { "type": "boolean" },
    "fail": { "type": "boolean" },
    "summary": { "type": "string" }
  },
  "required": ["thought", "actions", "done", "fail", "summary"]
}
""";

        private static void EnsureTmpAndSchema()
        {
            Directory.CreateDirectory(TmpDir);
            if (!_schemaWrittenThisRun || !File.Exists(SchemaPath))
            {
                // Always overwrite once per run WITHOUT BOM so any legacy BOM-file from v1.2.0 is fixed immediately!
                File.WriteAllText(SchemaPath, StepJsonSchema.Trim(), Utf8NoBom);
                _schemaWrittenThisRun = true;
            }
        }

        public static string? DetectCliPath(string toolName)
        {
            string name = toolName.Trim().ToLowerInvariant();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "where.exe",
                    Arguments = name,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    string output = proc.StandardOutput.ReadToEnd();
                    if (proc.WaitForExit(3000) && proc.ExitCode == 0)
                    {
                        var lines = output
                            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(l => l.Trim())
                            .Where(File.Exists)
                            .ToList();

                        var exe = lines.FirstOrDefault(l => l.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                        if (exe != null) return exe;
                        var cmd = lines.FirstOrDefault(l => l.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || l.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
                        if (cmd != null) return cmd;
                        if (lines.Count > 0) return lines[0];
                    }
                }
            }
            catch { }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            string[] candidates = name == "agy"
                ? new[]
                {
                    Path.Combine(localApp, "Programs", "Antigravity", "agy.exe"),
                    Path.Combine(localApp, "Programs", "Antigravity", "bin", "agy.exe"),
                    Path.Combine(localApp, "antigravity", "agy.exe"),
                    Path.Combine(userProfile, ".local", "bin", "agy.exe"),
                    Path.Combine(userProfile, ".antigravity", "bin", "agy.exe"),
                    Path.Combine(appData, "npm", "agy.cmd")
                }
                : new[]
                {
                    Path.Combine(appData, "npm", "gemini.cmd"),
                    Path.Combine(localApp, "Programs", "gemini-cli", "gemini.exe"),
                    Path.Combine(userProfile, ".local", "bin", "gemini.exe")
                };

            return candidates.FirstOrDefault(File.Exists);
        }

        public static string GetCliAvailabilitySummary()
        {
            bool hasAgy = DetectCliPath("agy") != null;
            bool hasGemini = DetectCliPath("gemini") != null;
            string agyTxt = hasAgy ? "✓ agy bereit" : "✕ agy nicht gefunden";
            string gemTxt = hasGemini ? "✓ gemini bereit" : "✕ gemini nicht gefunden";
            return $"Lokale CLIs: {agyTxt} · {gemTxt}";
        }

        private static ProcessStartInfo CreateCliStartInfo(string exePath, IEnumerable<string> args, string workingDir)
        {
            var psi = new ProcessStartInfo
            {
                WorkingDirectory = Directory.Exists(workingDir) ? workingDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = Utf8NoBom,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            // Suppress noisy terminal/color warnings in headless CLI invocations
            psi.Environment["NO_COLOR"] = "1";
            psi.Environment["TERM"] = "xterm-256color";

            bool isBatchWrapper = exePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                || exePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

            if (isBatchWrapper)
            {
                psi.FileName = "cmd.exe";
                psi.ArgumentList.Add("/d");
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add(exePath);
                foreach (string a in args) psi.ArgumentList.Add(a);
            }
            else
            {
                psi.FileName = exePath;
                foreach (string a in args) psi.ArgumentList.Add(a);
            }

            return psi;
        }

        private static bool PrepareScreenAttachment(string? screenshotBase64)
        {
            EnsureTmpAndSchema();
            if (string.IsNullOrWhiteSpace(screenshotBase64))
            {
                try { if (File.Exists(ScreenImagePath)) File.Delete(ScreenImagePath); } catch { }
                return false;
            }
            try
            {
                byte[] bytes = Convert.FromBase64String(screenshotBase64);
                File.WriteAllBytes(ScreenImagePath, bytes);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void ShutdownPersistentSession()
        {
            try
            {
                if (_agySessionProc != null)
                {
                    if (!_agySessionProc.HasExited)
                    {
                        try { _agySessionProc.StandardInput.Close(); } catch { }
                        if (!_agySessionProc.WaitForExit(800))
                        {
                            try { _agySessionProc.Kill(entireProcessTree: true); } catch { }
                        }
                    }
                    _agySessionProc.Dispose();
                    _agySessionProc = null;
                }
            }
            catch { }
            lock (AgyStderrBuf) AgyStderrBuf.Clear();
            _agySessionTurns = 0;
        }

        private static Process StartPersistentAgyProcess(string exePath, string cliModel, bool useJsonSchema)
        {
            EnsureTmpAndSchema();
            var args = new List<string>
            {
                "--input-format", "stream-json",
                "--output-format", "stream-json",
                "--add-dir", TmpDir
            };
            if (useJsonSchema)
            {
                args.Add("--json-schema");
                args.Add(SchemaPath);
            }
            if (!string.IsNullOrWhiteSpace(cliModel))
            {
                args.Add("--model");
                args.Add(cliModel.Trim());
            }

            var psi = CreateCliStartInfo(exePath, args, TmpDir);
            var proc = Process.Start(psi) ?? throw new InvalidOperationException("agy Prozess konnte nicht gestartet werden.");

            lock (AgyStderrBuf) AgyStderrBuf.Clear();
            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                lock (AgyStderrBuf)
                {
                    if (AgyStderrBuf.Length > 4000) AgyStderrBuf.Remove(0, 2000);
                    AgyStderrBuf.AppendLine(e.Data);
                }
            };
            proc.BeginErrorReadLine();

            _agySessionModel = cliModel.Trim();
            _agySessionUsesSchema = useJsonSchema;
            _agySessionTurns = 0;
            return proc;
        }

        private static string GetRecentAgyStderr()
        {
            lock (AgyStderrBuf) return AgyStderrBuf.ToString().Trim();
        }

        // =========================================================================
        // 1. GUI PLANNING STEP VIA ANTIGRAVITY CLI (Persistent stream-json + Schema-Free Fallback)
        // =========================================================================
        public static async Task<GeminiStepResponse> RequestNextStepAgyAsync(
            AuraConfig cfg,
            string systemInstruction,
            string userPrompt,
            string? screenshotBase64,
            Action<string> onStatus,
            CancellationToken ct)
        {
            string exePath = DetectCliPath("agy")
                ?? throw new FileNotFoundException("Antigravity CLI ('agy') nicht im PATH gefunden. Bitte zuerst installieren & mit 'agy login' anmelden.");

            bool hasScreen = PrepareScreenAttachment(screenshotBase64);
            string visionHint = hasScreen
                ? "\n\n[AKTUELLER SCREENSHOT]: @screen.jpg (liegt im Arbeitsverzeichnis als screen.jpg — analysiere ihn visuell falls nötig)."
                : "";

            string fullPrompt = $"{systemInstruction}\n\n{userPrompt}{visionHint}\n\nWICHTIG: Führe in diesem Planungs-Schritt KEINE eigenen Shell-Befehle oder Datei-Tools aus, sondern antworte AUSSCHLIESSLICH mit dem geforderten AURA-JSON-Objekt!";

            // Attempt 1: Persistent stream-json with BOM-free --json-schema
            try
            {
                return await RunAgyPersistentTurnAsync(exePath, cfg.CliModel ?? "", fullPrompt, useJsonSchema: true, onStatus, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex1)
            {
                AuraStorage.DebugLog("CLI", $"agy stream-json (Schema) Fallback: {TrimErr(ex1.Message)}");
                ShutdownPersistentSession();

                // Attempt 2: Persistent stream-json WITHOUT --json-schema (ParseStepResponse still extracts strict JSON!)
                return await RunAgyPersistentTurnAsync(exePath, cfg.CliModel ?? "", fullPrompt, useJsonSchema: false, onStatus, ct);
            }
        }

        private static async Task<GeminiStepResponse> RunAgyPersistentTurnAsync(
            string exePath,
            string cliModel,
            string fullPrompt,
            bool useJsonSchema,
            Action<string> onStatus,
            CancellationToken ct)
        {
            await AgySessionLock.WaitAsync(ct);
            try
            {
                if (_agySessionProc == null || _agySessionProc.HasExited
                    || !string.Equals(_agySessionModel, cliModel.Trim(), StringComparison.OrdinalIgnoreCase)
                    || _agySessionUsesSchema != useJsonSchema
                    || _agySessionTurns >= 14)
                {
                    ShutdownPersistentSession();
                    _agySessionProc = StartPersistentAgyProcess(exePath, cliModel, useJsonSchema);
                }

                var proc = _agySessionProc;
                using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                turnCts.CancelAfter(65000);
                using var killReg = turnCts.Token.Register(() =>
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                });

                // Clear stderr buffer before this turn
                lock (AgyStderrBuf) AgyStderrBuf.Clear();

                var msgObj = new JsonObject
                {
                    ["event"] = "user",
                    ["message"] = new JsonObject
                    {
                        ["content"] = fullPrompt
                    }
                };
                await proc.StandardInput.WriteLineAsync(msgObj.ToJsonString());
                await proc.StandardInput.FlushAsync();

                var textDeltaSb = new StringBuilder();
                string? finalJsonPayload = null;
                string? streamError = null;

                while (!turnCts.IsCancellationRequested)
                {
                    string? line = await proc.StandardOutput.ReadLineAsync(turnCts.Token);
                    if (line == null) break;

                    string trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed) || !trimmed.StartsWith('{')) continue;

                    try
                    {
                        using var doc = JsonDocument.Parse(trimmed);
                        var root = doc.RootElement;
                        string ev = GetJsonStr(root, "event");
                        if (string.IsNullOrEmpty(ev)) ev = GetJsonStr(root, "type");

                        if (ev == "text_delta" || ev == "delta")
                        {
                            string delta = GetJsonStr(root, "text");
                            if (string.IsNullOrEmpty(delta)) delta = GetJsonStr(root, "delta");
                            textDeltaSb.Append(delta);
                        }
                        else if (ev == "step_update")
                        {
                            string stepInfo = ExtractStepHint(root);
                            if (!string.IsNullOrWhiteSpace(stepInfo))
                                onStatus($"agy: {stepInfo}");
                        }
                        else if (ev == "result" || root.TryGetProperty("structured_output", out _) || root.TryGetProperty("response", out _))
                        {
                            // In stream-json mode, result fields live inside root["result"]!
                            JsonElement payloadRoot = (root.TryGetProperty("result", out var nested) && nested.ValueKind == JsonValueKind.Object)
                                ? nested
                                : root;

                            string status = GetJsonStr(payloadRoot, "status");
                            if (status.Equals("ERROR", StringComparison.OrdinalIgnoreCase) || status.Equals("FAILED", StringComparison.OrdinalIgnoreCase))
                            {
                                streamError = ExtractEnvelopeError(payloadRoot);
                                break;
                            }

                            finalJsonPayload = ExtractAgyResultPayload(payloadRoot);
                            if (string.IsNullOrWhiteSpace(finalJsonPayload) && textDeltaSb.Length > 0)
                                finalJsonPayload = textDeltaSb.ToString();
                            break;
                        }
                        else if (ev == "error")
                        {
                            streamError = ExtractEnvelopeError(root);
                            break;
                        }
                    }
                    catch { }
                }

                if (!string.IsNullOrWhiteSpace(streamError))
                    throw new Exception($"agy Fehler: {streamError}");

                if (string.IsNullOrWhiteSpace(finalJsonPayload))
                {
                    await Task.Delay(60, CancellationToken.None);
                    string stderr = GetRecentAgyStderr();
                    throw new Exception(string.IsNullOrWhiteSpace(stderr)
                        ? "Keine Antwort aus agy stream-json erhalten."
                        : $"agy beendet: {TrimErr(stderr)}");
                }

                _agySessionTurns++;
                var parsed = GeminiClient.ParseStepResponse(finalJsonPayload);
                parsed.UsedModel = string.IsNullOrWhiteSpace(cliModel) ? "agy-cli" : $"agy:{cliModel.Trim()}";
                return parsed;
            }
            finally
            {
                AgySessionLock.Release();
            }
        }

        // =========================================================================
        // 2. GUI PLANNING STEP VIA GEMINI CLI (stdin + @screen.jpg + --output-format json)
        // =========================================================================
        public static async Task<GeminiStepResponse> RequestNextStepGeminiAsync(
            AuraConfig cfg,
            string systemInstruction,
            string userPrompt,
            string? screenshotBase64,
            CancellationToken ct)
        {
            string exePath = DetectCliPath("gemini")
                ?? throw new FileNotFoundException("Gemini CLI ('gemini') nicht im PATH gefunden. Bitte installieren & einloggen.");

            bool hasScreen = PrepareScreenAttachment(screenshotBase64);
            string shortDirective = hasScreen
                ? "Befolge die Anweisungen aus stdin, analysiere @screen.jpg und antworte AUSSCHLIESSLICH mit dem geforderten AURA-JSON-Objekt."
                : "Befolge die Anweisungen aus stdin und antworte AUSSCHLIESSLICH mit dem geforderten AURA-JSON-Objekt.";

            string stdinContent = $"{systemInstruction}\n\n{userPrompt}";

            var args = new List<string>
            {
                "-p", shortDirective,
                "--output-format", "json",
                "--approval-mode", "plan"
            };
            if (!string.IsNullOrWhiteSpace(cfg.CliModel))
            {
                args.Add("-m");
                args.Add(cfg.CliModel.Trim());
            }

            var (exitCode, stdout, stderr) = await RunCliProcessWithStdinAsync(exePath, args, TmpDir, stdinContent, 65000, ct);

            if (exitCode != 0 && stderr.Contains("approval-mode", StringComparison.OrdinalIgnoreCase))
            {
                var fallbackArgs = new List<string> { "-p", shortDirective, "--output-format", "json" };
                if (!string.IsNullOrWhiteSpace(cfg.CliModel))
                {
                    fallbackArgs.Add("-m");
                    fallbackArgs.Add(cfg.CliModel.Trim());
                }
                (exitCode, stdout, stderr) = await RunCliProcessWithStdinAsync(exePath, fallbackArgs, TmpDir, stdinContent, 65000, ct);
            }

            if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
                throw new Exception($"gemini CLI Exit {exitCode}: {TrimErr(stderr)}");

            string payload = ExtractJsonEnvelopeResponse(stdout, stderr, exitCode, "gemini");
            var parsed = GeminiClient.ParseStepResponse(payload);
            parsed.UsedModel = string.IsNullOrWhiteSpace(cfg.CliModel) ? "gemini-cli" : $"gemini-cli:{cfg.CliModel.Trim()}";
            return parsed;
        }

        // =========================================================================
        // 3. HYBRID DELEGATION TOOL: delegate_cli (Runs full autonomous setup/code/shell tasks!)
        // =========================================================================
        public static async Task<ToolExecutionResult> RunDelegatedTaskAsync(
            AuraConfig cfg,
            string taskDescription,
            string? requestedWorkDir,
            List<string> savedNotes,
            Action<string> onLiveUpdate,
            CancellationToken ct)
        {
            string? agyPath = DetectCliPath("agy");
            string? geminiPath = DetectCliPath("gemini");

            bool useAgy = cfg.BackendMode switch
            {
                "gemini" => geminiPath == null && agyPath != null,
                _ => agyPath != null
            };

            string? exePath = useAgy ? agyPath : (geminiPath ?? agyPath);
            string toolLabel = useAgy ? "agy" : (geminiPath != null ? "gemini" : "agy");

            if (string.IsNullOrEmpty(exePath))
            {
                return new ToolExecutionResult
                {
                    Success = false,
                    Log = "delegate_cli fehlgeschlagen: Weder 'agy' noch 'gemini' CLI im PATH gefunden.",
                    DelayAfterMs = 250
                };
            }

            string workDir = string.IsNullOrWhiteSpace(requestedWorkDir)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : WindowsTools.ExpandUserPath(requestedWorkDir);
            if (!Directory.Exists(workDir))
                workDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var promptSb = new StringBuilder();
            promptSb.AppendLine("Du arbeitest als autonomer System- & Setup-Subagent für AURA auf Windows 11.");
            promptSb.AppendLine($"Arbeitsverzeichnis: {workDir}");
            if (savedNotes.Count > 0)
            {
                promptSb.AppendLine("\nBEREITS GESAMMELTE NOTIZEN / ANLEITUNG:");
                foreach (var n in savedNotes) promptSb.AppendLine($"- {n}");
            }
            promptSb.AppendLine("\nAUFTRAG:");
            promptSb.AppendLine(taskDescription.Trim());
            promptSb.AppendLine("\nFühre alle nötigen Dateierstellungen, Konfigurationen und PowerShell-Befehle sauber und vollständig aus. Antworte am Ende mit einer klaren, knappen Zusammenfassung auf Deutsch, was erledigt wurde (und ob ggf. noch ein manueller GUI-Schritt nötig ist).");

            string fullTaskPrompt = promptSb.ToString();
            EnsureTmpAndSchema();

            var args = new List<string>();
            string stdinPayload = "";

            if (toolLabel == "agy")
            {
                // Use stream-json stdin so long prompts work cleanly on Windows & --add-dir writes to real workDir!
                args.Add("--input-format");
                args.Add("stream-json");
                args.Add("--output-format");
                args.Add("stream-json");
                args.Add("--add-dir");
                args.Add(workDir);
                if (cfg.CliAutoApprove)
                {
                    args.Add("--dangerously-skip-permissions");
                }
                else
                {
                    args.Add("--mode");
                    args.Add("auto");
                }
                if (!string.IsNullOrWhiteSpace(cfg.CliModel))
                {
                    args.Add("--model");
                    args.Add(cfg.CliModel.Trim());
                }

                var msgObj = new JsonObject
                {
                    ["event"] = "user",
                    ["message"] = new JsonObject { ["content"] = fullTaskPrompt }
                };
                stdinPayload = msgObj.ToJsonString() + "\n";
            }
            else
            {
                args.Add("-p");
                args.Add("Führe den Auftrag aus stdin vollständig aus und gib eine kurze deutsche Zusammenfassung zurück.");
                args.Add("--output-format");
                args.Add("stream-json");
                args.Add("--approval-mode");
                args.Add(cfg.CliAutoApprove ? "yolo" : "auto_edit");
                if (!string.IsNullOrWhiteSpace(cfg.CliModel))
                {
                    args.Add("-m");
                    args.Add(cfg.CliModel.Trim());
                }
                stdinPayload = fullTaskPrompt;
            }

            onLiveUpdate($"Starte {toolLabel} CLI-Agent…");
            AuraStorage.DebugLog("CLI", $"delegate_cli ({toolLabel}, AutoApprove={cfg.CliAutoApprove}, Dir={workDir}): {taskDescription.Substring(0, Math.Min(160, taskDescription.Length))}");

            var psi = CreateCliStartInfo(exePath, args, workDir);
            using var proc = Process.Start(psi);
            if (proc == null)
                return new ToolExecutionResult { Success = false, Log = $"delegate_cli: {toolLabel} konnte nicht gestartet werden." };

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(4));
            using var killReg = timeoutCts.Token.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });

            var stderrTask = proc.StandardError.ReadToEndAsync();
            try
            {
                await proc.StandardInput.WriteAsync(stdinPayload);
                await proc.StandardInput.FlushAsync();
                proc.StandardInput.Close();
            }
            catch { }

            var textDeltas = new StringBuilder();
            string? finalResponse = null;
            string? errFromStream = null;
            int stepCount = 0;

            try
            {
                while (!timeoutCts.IsCancellationRequested)
                {
                    string? line = await proc.StandardOutput.ReadLineAsync(timeoutCts.Token);
                    if (line == null) break;
                    string trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed)) continue;

                    if (trimmed.StartsWith('{'))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(trimmed);
                            var root = doc.RootElement;
                            string ev = GetJsonStr(root, "event");
                            if (string.IsNullOrEmpty(ev)) ev = GetJsonStr(root, "type");

                            if (ev == "text_delta" || ev == "delta" || ev == "message")
                            {
                                string piece = GetJsonStr(root, "text");
                                if (string.IsNullOrEmpty(piece)) piece = GetJsonStr(root, "delta");
                                if (string.IsNullOrEmpty(piece)) piece = GetJsonStr(root, "content");
                                textDeltas.Append(piece);
                            }
                            else if (ev == "step_update" || ev == "tool_use" || ev == "tool_call")
                            {
                                stepCount++;
                                string hint = ExtractStepHint(root);
                                if (!string.IsNullOrWhiteSpace(hint))
                                {
                                    onLiveUpdate($"{toolLabel} ({stepCount}): {hint}");
                                    AuraStorage.DebugLog("CLI", $"[{toolLabel} #{stepCount}] {hint}");
                                }
                            }
                            else if (ev == "result" || root.TryGetProperty("response", out _))
                            {
                                JsonElement payloadRoot = (root.TryGetProperty("result", out var nested) && nested.ValueKind == JsonValueKind.Object)
                                    ? nested
                                    : root;

                                string status = GetJsonStr(payloadRoot, "status");
                                if (status.Equals("ERROR", StringComparison.OrdinalIgnoreCase) || status.Equals("FAILED", StringComparison.OrdinalIgnoreCase))
                                {
                                    errFromStream = ExtractEnvelopeError(payloadRoot);
                                }
                                else
                                {
                                    string r = ExtractAgyResultPayload(payloadRoot);
                                    if (!string.IsNullOrWhiteSpace(r)) finalResponse = r;
                                }
                            }
                            else if (ev == "error")
                            {
                                errFromStream = ExtractEnvelopeError(root);
                            }
                        }
                        catch
                        {
                            textDeltas.AppendLine(trimmed);
                        }
                    }
                    else
                    {
                        textDeltas.AppendLine(trimmed);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return new ToolExecutionResult
                {
                    Success = false,
                    Log = $"delegate_cli ({toolLabel}): Zeitüberschreitung nach 4 Minuten.",
                    DelayAfterMs = 300
                };
            }

            try { await proc.WaitForExitAsync(CancellationToken.None); } catch { }
            string stderr = (await stderrTask).Trim();

            string summary = !string.IsNullOrWhiteSpace(finalResponse)
                ? finalResponse.Trim()
                : textDeltas.ToString().Trim();

            if (!string.IsNullOrWhiteSpace(errFromStream) || (proc.ExitCode != 0 && string.IsNullOrWhiteSpace(summary)))
            {
                string errText = !string.IsNullOrWhiteSpace(errFromStream) ? errFromStream : TrimErr(stderr);
                return new ToolExecutionResult
                {
                    Success = false,
                    Log = $"delegate_cli ({toolLabel}, Exit={proc.ExitCode}) Fehler: {errText}",
                    DelayAfterMs = 350
                };
            }

            if (summary.Length > 1400) summary = summary[..1400] + "…";
            return new ToolExecutionResult
            {
                Success = true,
                Log = $"delegate_cli ({toolLabel}, {stepCount} Schritte) ERFOLGREICH:\n{(string.IsNullOrWhiteSpace(summary) ? "(Aufgabe abgeschlossen)" : summary)}",
                DelayAfterMs = 450,
                ForceVisionNext = true
            };
        }

        // =========================================================================
        // 4. AUDIO TRANSCRIPTION VIA LOCAL CLI (Zero API Key Fallback!)
        // =========================================================================
        public static async Task<(bool Ok, string TextOrError)> TranscribeAudioViaCliAsync(AuraConfig cfg, byte[] wavBytes, CancellationToken ct = default)
        {
            EnsureTmpAndSchema();
            File.WriteAllBytes(VoiceWavPath, wavBytes);

            string? geminiPath = DetectCliPath("gemini");
            string? agyPath = DetectCliPath("agy");
            string? exe = cfg.BackendMode == "agy" ? (agyPath ?? geminiPath) : (geminiPath ?? agyPath);
            bool isAgy = exe != null && exe == agyPath;

            if (string.IsNullOrEmpty(exe))
                return (false, "Weder API-Key noch lokale CLI ('agy'/'gemini') verfügbar.");

            string prompt = "Transkribiere die Audiodatei @voice.wav exakt als reinen deutschen Text ohne Anführungszeichen, Kommentare oder Erklärungen. Schreibe App- und Produktnamen korrekt (z.B. PowerPoint, Blender, Google Drive, Firefox, VS Code). Falls nur Stille zu hören ist, antworte komplett leer.";

            var args = isAgy
                ? new List<string> { "--output-format", "json", "--add-dir", TmpDir, "-p", prompt }
                : new List<string> { "-p", prompt, "--output-format", "json", "--approval-mode", "plan" };

            var (exitCode, stdout, stderr) = await RunCliProcessWithStdinAsync(exe, args, TmpDir, "", 25000, ct);
            if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
                return (false, $"CLI-Transkription Fehler: {TrimErr(stderr)}");

            try
            {
                string txt = ExtractJsonEnvelopeResponse(stdout, stderr, exitCode, isAgy ? "agy" : "gemini").Trim().Trim('"');
                return (true, txt);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        // =========================================================================
        // 5. CONNECTION TEST FOR SETTINGS UI (Verifies real --json-schema path for agy!)
        // =========================================================================
        public static async Task<(bool Ok, string Message)> TestCliAsync(AuraConfig cfg)
        {
            string mode = (cfg.BackendMode ?? "agy").Trim().ToLowerInvariant();
            string tool = mode == "gemini" ? "gemini" : "agy";
            string? exe = DetectCliPath(tool);
            if (string.IsNullOrEmpty(exe))
                return (false, $"'{tool}' wurde nicht gefunden. Bitte installieren & in PowerShell einloggen.");

            EnsureTmpAndSchema();
            var args = tool == "agy"
                ? new List<string> { "--output-format", "json", "--json-schema", SchemaPath }
                : new List<string> { "-p", "Antworte nur mit OK.", "--output-format", "json", "--approval-mode", "plan" };

            if (!string.IsNullOrWhiteSpace(cfg.CliModel))
            {
                args.Add(tool == "agy" ? "--model" : "-m");
                args.Add(cfg.CliModel.Trim());
            }
            if (tool == "agy")
            {
                args.Add("-p");
                args.Add("Antworte exakt im JSON-Schema mit thought='OK', actions=[], done=true, fail=false, summary='OK'.");
            }

            using var cts = new CancellationTokenSource(30000);
            try
            {
                var (exitCode, stdout, stderr) = await RunCliProcessWithStdinAsync(exe, args, TmpDir, "", 30000, cts.Token);
                if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
                    return (false, $"{tool} Exit {exitCode}: {TrimErr(stderr)}");

                _ = ExtractJsonEnvelopeResponse(stdout, stderr, exitCode, tool);
                string modelLabel = string.IsNullOrWhiteSpace(cfg.CliModel) ? "CLI-Standard" : cfg.CliModel.Trim();
                return (true, $"Verbunden via {tool} CLI ({modelLabel}, Schema OK)");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        // =========================================================================
        // Helpers
        // =========================================================================
        private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCliProcessWithStdinAsync(
            string exePath,
            IEnumerable<string> args,
            string workingDir,
            string stdinText,
            int timeoutMs,
            CancellationToken ct)
        {
            var psi = CreateCliStartInfo(exePath, args, workingDir);
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Prozess '{exePath}' konnte nicht gestartet werden.");

            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(timeoutMs);
            using var killReg = reqCts.Token.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            try
            {
                if (!string.IsNullOrEmpty(stdinText))
                {
                    await proc.StandardInput.WriteAsync(stdinText);
                    await proc.StandardInput.FlushAsync();
                }
                proc.StandardInput.Close();
            }
            catch { }

            try
            {
                await proc.WaitForExitAsync(reqCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"CLI-Zeitüberschreitung nach {timeoutMs / 1000}s.");
            }

            return (proc.ExitCode, await stdoutTask, await stderrTask);
        }

        private static string ExtractJsonEnvelopeResponse(string stdout, string stderr, int exitCode, string toolName)
        {
            string raw = (stdout ?? "").Trim();
            if (string.IsNullOrWhiteSpace(raw))
                throw new Exception($"{toolName} lieferte keine Ausgabe (Exit {exitCode}): {TrimErr(stderr)}");

            int firstBrace = raw.IndexOf('{');
            int lastBrace = raw.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                string jsonCandidate = raw[firstBrace..(lastBrace + 1)];
                try
                {
                    using var doc = JsonDocument.Parse(jsonCandidate);
                    var root = doc.RootElement;
                    JsonElement payloadRoot = (root.TryGetProperty("result", out var nested) && nested.ValueKind == JsonValueKind.Object)
                        ? nested
                        : root;

                    string status = GetJsonStr(payloadRoot, "status");
                    if (status.Equals("ERROR", StringComparison.OrdinalIgnoreCase) || status.Equals("FAILED", StringComparison.OrdinalIgnoreCase))
                        throw new Exception($"{toolName} Fehler: {ExtractEnvelopeError(payloadRoot)}");

                    if (payloadRoot.TryGetProperty("error", out var errProp) && errProp.ValueKind != JsonValueKind.Null && errProp.ValueKind != JsonValueKind.Undefined)
                    {
                        string em = errProp.ValueKind == JsonValueKind.String ? (errProp.GetString() ?? "") : errProp.ToString();
                        if (!string.IsNullOrWhiteSpace(em))
                            throw new Exception($"{toolName} Fehler: {TrimErr(em)}");
                    }

                    string extracted = ExtractAgyResultPayload(payloadRoot);
                    if (!string.IsNullOrWhiteSpace(extracted)) return extracted;

                    if (payloadRoot.TryGetProperty("actions", out _) && payloadRoot.TryGetProperty("thought", out _))
                        return payloadRoot.GetRawText();
                }
                catch (JsonException) { }
            }

            if (exitCode != 0)
                throw new Exception($"{toolName} Exit {exitCode}: {TrimErr(string.IsNullOrWhiteSpace(stderr) ? raw : stderr)}");

            return raw;
        }

        private static string ExtractAgyResultPayload(JsonElement root)
        {
            if (root.TryGetProperty("structured_output", out var so) && so.ValueKind == JsonValueKind.Object)
                return so.GetRawText();

            if (root.TryGetProperty("response", out var resp))
            {
                if (resp.ValueKind == JsonValueKind.String) return resp.GetString() ?? "";
                if (resp.ValueKind == JsonValueKind.Object) return resp.GetRawText();
            }

            if (root.TryGetProperty("result", out var res))
            {
                if (res.ValueKind == JsonValueKind.String) return res.GetString() ?? "";
                if (res.ValueKind == JsonValueKind.Object) return ExtractAgyResultPayload(res);
            }

            if (root.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String)
                return txt.GetString() ?? "";

            return "";
        }

        private static string ExtractEnvelopeError(JsonElement root)
        {
            if (root.TryGetProperty("error", out var e))
            {
                if (e.ValueKind == JsonValueKind.String) return TrimErr(e.GetString() ?? "");
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m))
                    return TrimErr(m.GetString() ?? "");
                return TrimErr(e.ToString());
            }
            string msg = GetJsonStr(root, "message");
            return string.IsNullOrWhiteSpace(msg) ? "Unbekannter CLI-Fehler" : TrimErr(msg);
        }

        private static string ExtractStepHint(JsonElement root)
        {
            string[] keys = { "summary", "title", "tool_name", "tool", "name", "status", "message", "text" };
            foreach (string k in keys)
            {
                string val = GetJsonStr(root, k);
                if (!string.IsNullOrWhiteSpace(val))
                    return val.Length > 72 ? val[..72] + "…" : val;
            }
            if (root.TryGetProperty("step_update", out var su) && su.ValueKind == JsonValueKind.Object)
                return ExtractStepHint(su);
            if (root.TryGetProperty("step", out var st) && st.ValueKind == JsonValueKind.Object)
                return ExtractStepHint(st);
            return "";
        }

        private static string GetJsonStr(JsonElement el, string prop)
        {
            if (!el.TryGetProperty(prop, out var p)) return "";
            return p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : "";
        }

        private static string TrimErr(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            // Strip noisy CLI startup warnings (e.g. 256-color / Ripgrep) so the real error line stays visible!
            var meaningful = s
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l)
                    && !l.StartsWith("Warning: 256-color", StringComparison.OrdinalIgnoreCase)
                    && !l.StartsWith("Ripgrep is not available", StringComparison.OrdinalIgnoreCase)
                    && !l.Contains("DeprecationWarning", StringComparison.OrdinalIgnoreCase))
                .ToList();

            string chosen = meaningful.Count > 0
                ? string.Join(" | ", meaningful.TakeLast(3))
                : s.Replace("\r", " ").Replace("\n", " ").Trim();

            return chosen.Length > 200 ? chosen[..200] + "…" : chosen;
        }
    }
}
