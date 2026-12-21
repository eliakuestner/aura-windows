using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AuraWindows.Models;

namespace AuraWindows.Core
{
    public static class GeminiClient
    {
        private static readonly HttpClient Http = new()
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        private static readonly string SystemInstruction = """
Du bist AURA v1.0, ein schneller, strukturierter Windows-11-Desktop-Agent (3-Stufen-Architektur: Native Windows Tools -> Windows UI Automation -> Smart Vision & Maus/Tastatur).

1. DIREKTANTWORT BEI REINER WISSENSFRAGE (0 KLICKS!):
- Wenn der Nutzer eine reine Wissens-, Rechen-, Erklär- oder Übersetzungsfrage stellt, die KEINE PC-Bedienung braucht UND die du sicher selbst beantworten kannst: Antworte SOFORT in Runde 1 mit "done": true, "actions": [] und der klaren Antwort in "summary"!

2. STUFE 1 — NATIVE WINDOWS-TOOLS IMMER ZUERST NUTZEN (SCHNELL & ZUVERLÄSSIG):
- Programm öffnen: {"action":"open_app","text":"Firefox"} (oder "VS Code", "Spotify", "Rechner", "Editor", "Word", "WhatsApp", "Explorer")
- Bereits offenes Fenster fokussieren: {"action":"focus_window","text":"Visual Studio Code"}
- Website öffnen: {"action":"open_url","text":"https://..."}
- Websuche im Browser: {"action":"search_web","query":"Suchbegriff"}
- Ordner im Explorer öffnen: {"action":"open_folder","path":"Downloads"} (oder "Desktop", "Documents", "C:\\...")
- Ordnerinhalt direkt lesen (0 Klicks!): {"action":"list_files","path":"Downloads"}
- Textdatei lesen: {"action":"read_file","path":"Desktop\\notiz.txt"}
- Textdatei anlegen/speichern: {"action":"create_file","path":"Desktop\\notiz.txt","text":"Inhalt..."}
- Zwischenablage schreiben: {"action":"clipboard_write","text":"Text..."}
- Medien/Lautstärke steuern: {"action":"media_control","command":"play_pause"|"next"|"prev"|"volume_up"|"volume_down"|"mute"}
- Windows-11-Einstellungen öffnen: {"action":"open_settings","target":"wifi"|"bluetooth"|"sound"|"display"|"apps"|"update"|"battery"|"notifications"}
- PowerShell-Befehl (nur wenn nötig, Nutzer bestätigt vorher!): {"action":"run_powershell","command":"Get-Date"}

3. STUFE 2 & 3 — UI AUTOMATION & MAUS/TASTATUR (FALLBACK):
- Element klicken (per ID aus Liste): {"action":"click","id":5} (oder "double_click", "right_click")
- Koordinaten klicken (0.0..1.0 auf aktivem Monitor): {"action":"click_at","x":0.5,"y":0.5}
- Ziehen (Drag & Drop): {"action":"drag","x":0.3,"y":0.4,"x2":0.7,"y2":0.4}
- Text tippen (unterstützt Umlaute & "{{CLIPBOARD}}"): {"action":"type","id":3,"text":"Hallo Welt","submit":true}
- Tastenkombination: {"action":"hotkey","text":"Ctrl+S"} (oder "Ctrl+C", "Ctrl+V", "Alt+Tab", "Win+D", "Enter", "Escape")
- Scrollen: {"action":"scroll","direction":"down"|"up"}
- Kurz warten: {"action":"wait"}

4. WICHTIGE REGELN:
- "thought": Immer genau EINEN kurzen, klaren Satz auf Deutsch über den aktuellen Schritt.
- "plan": In Runde 1 eine kurze Schrittliste (2–4 Schritte), wenn noch kein Plan existiert.
- "save_note": Wichtige gelesene Infos (Dateinamen, Fakten, Preise, Werte) sofort merken.
- Klicke NIEMALS auf Elemente mit {disabled} oder {BLOCKED}.
- Prüfe bei Schaltern den Status [AN] / [AUS] bevor du klickst!
- Wenn noch ein finaler "Speichern"-, "Senden"- oder "Bestätigen"-Button offen ist, klicke ihn zwingend an.

Antworte AUSSCHLIESSLICH mit gültigem JSON in diesem Schema:
{
  "plan": ["Schritt 1", "Schritt 2"],
  "save_note": "",
  "entities": [],
  "thought": "Genau 1 klarer Satz auf Deutsch.",
  "actions": [
    {
      "action": "open_app" | "focus_window" | "open_url" | "search_web" | "open_folder" | "list_files" | "read_file" | "create_file" | "clipboard_write" | "media_control" | "open_settings" | "run_powershell" | "click" | "double_click" | "right_click" | "click_at" | "drag" | "type" | "hotkey" | "scroll" | "wait",
      "id": null,
      "text": "",
      "query": "",
      "path": "",
      "target": "",
      "command": "",
      "direction": "down",
      "submit": false,
      "x": null,
      "y": null,
      "x2": null,
      "y2": null
    }
  ],
  "done": false,
  "fail": false,
  "summary": ""
}
""";

        public static async Task<GeminiStepResponse> RequestNextStepAsync(
            AuraConfig cfg,
            string goal,
            int round,
            ScreenSnapshot snapshot,
            List<string> plan,
            List<string> notes,
            List<string> history,
            string phase,
            Action<string> onStatus,
            CancellationToken ct)
        {
            string nowStr = DateTime.Now.ToString("dddd, dd.MM.yyyy HH:mm", new CultureInfo("de-DE"));
            string deviceInfo = DeviceScanner.BuildCompactSummary();
            string knowledge = string.IsNullOrWhiteSpace(cfg.UserKnowledge) ? "" : $"\nNUTZER-PROFIL:\n{cfg.UserKnowledge.Trim()}\n";

            var mem = AuraStorage.GetSessionMemory();
            string memText = mem.Count > 0
                ? string.Join("\n", mem.Select((m, i) => $"{i + 1}. \"{m.Goal}\" -> \"{m.Summary}\""))
                : "(Keine vorherigen Aufträge)";

            string planText = plan.Count > 0 ? string.Join("\n", plan.Select((s, i) => $"{i + 1}. {s}")) : "(Noch kein Plan)";
            string notesText = notes.Count > 0 ? string.Join("\n", notes.Select(n => $"- {n}")) : "(Leer)";
            string histText = history.Count > 0 ? string.Join("\n", history.TakeLast(10).Select((h, i) => $"{i + 1}. {h}")) : "Noch keine Schritte.";
            string openWinsText = snapshot.OpenWindows.Count > 0
                ? string.Join(" | ", snapshot.OpenWindows.Take(8).Select(w => $"{w.ProcessName}: \"{w.Title}\""))
                : "(Keine)";

            string clipPreview = WindowsTools.ReadClipboardSafe();
            if (clipPreview.Length > 100) clipPreview = clipPreview[..100] + "…";

            var elemSb = new StringBuilder();
            foreach (var e in snapshot.Elements)
            {
                string state = e.Checkable ? (e.Checked ? " [AN]" : " [AUS]") : "";
                string flags = (!e.Enabled ? " {disabled}" : "") + (e.Blocked ? " {BLOCKED}" : "");
                string val = !string.IsNullOrWhiteSpace(e.Value) ? $" (Wert: \"{e.Value}\")" : "";
                elemSb.AppendLine(FormattableString.Invariant(
                    $"[{e.Id}] <{e.ControlType}{(e.Editable ? " INPUT" : "")}>{state}{flags} \"{e.Label}\"{val} (x={e.CenterXNorm:0.00}, y={e.CenterYNorm:0.00})"));
            }

            string userPrompt = $"""
ZEITPUNKT: {nowStr}
{deviceInfo}
{knowledge}
ZIEL: {goal}
RUNDE: {round}

SESSION-GEDÄCHTNIS:
{memText}

PLAN:
{planText}

NOTIZBLOCK:
{notesText}

OFFENE FENSTER:
{openWinsText}

AKTIVES FENSTER:
Prozess: {snapshot.ProcessName}
Titel: {snapshot.WindowTitle}
Monitor: {snapshot.MonitorBounds.Width}x{snapshot.MonitorBounds.Height}
Zwischenablage: {(string.IsNullOrWhiteSpace(clipPreview) ? "(leer)" : clipPreview)}

SICHTBARER TEXT:
{(string.IsNullOrWhiteSpace(snapshot.ScreenText) ? "(Kein Text ausgelesen)" : snapshot.ScreenText)}

VERLAUF:
{histText}

UI-ELEMENTE ({snapshot.Elements.Count}):
{(elemSb.Length > 0 ? elemSb.ToString().TrimEnd() : "(Keine UIA-Elemente — nutze Tools, Hotkeys oder Vision click_at)")}
""";

            string activeModel = AuraStorage.SelectModelForPhase(cfg, phase);
            const int maxAttempts = 4;
            Exception? lastError = null;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                int timeoutMs = activeModel.StartsWith("gemini-4", StringComparison.OrdinalIgnoreCase) ? 32000 : 20000;
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(timeoutMs);

                try
                {
                    AuraStorage.RecordModelCall(activeModel);
                    bool isInteractions = activeModel.StartsWith("gemini-4", StringComparison.OrdinalIgnoreCase);

                    HttpRequestMessage req;
                    if (isInteractions)
                    {
                        var body = new JsonObject
                        {
                            ["model"] = activeModel,
                            ["input"] = $"{SystemInstruction}\n\n{userPrompt}"
                        };
                        req = new HttpRequestMessage(HttpMethod.Post, "https://generativelanguage.googleapis.com/v1beta/interactions")
                        {
                            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
                        };
                        req.Headers.Add("x-goog-api-key", cfg.ApiKey);
                    }
                    else
                    {
                        string endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(activeModel)}:generateContent?key={Uri.EscapeDataString(cfg.ApiKey)}";
                        var parts = new JsonArray { new JsonObject { ["text"] = userPrompt } };
                        if (!string.IsNullOrEmpty(snapshot.ScreenshotBase64))
                        {
                            parts.Add(new JsonObject
                            {
                                ["inlineData"] = new JsonObject
                                {
                                    ["mimeType"] = "image/jpeg",
                                    ["data"] = snapshot.ScreenshotBase64
                                }
                            });
                        }

                        var body = new JsonObject
                        {
                            ["systemInstruction"] = new JsonObject
                            {
                                ["parts"] = new JsonArray { new JsonObject { ["text"] = SystemInstruction } }
                            },
                            ["contents"] = new JsonArray
                            {
                                new JsonObject { ["role"] = "user", ["parts"] = parts }
                            },
                            ["generationConfig"] = new JsonObject
                            {
                                ["temperature"] = 0.15,
                                ["responseMimeType"] = "application/json"
                            }
                        };
                        req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                        {
                            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
                        };
                    }

                    using var res = await Http.SendAsync(req, reqCts.Token);
                    string rawBody = await res.Content.ReadAsStringAsync(reqCts.Token);
                    int code = (int)res.StatusCode;

                    if ((code == 429 || code == 503) && attempt < maxAttempts)
                    {
                        string? fb = AuraStorage.GetNextFallbackModel(activeModel);
                        string msg = fb != null
                            ? $"{code} bei {activeModel} – wechsle auf {fb}…"
                            : $"API ausgelastet ({code}) – neuer Versuch…";
                        onStatus(msg);
                        if (fb != null) activeModel = fb;
                        await Task.Delay(850 * attempt, ct);
                        continue;
                    }

                    if (!res.IsSuccessStatusCode)
                    {
                        string errDetail = ExtractApiError(rawBody);
                        throw new Exception($"HTTP {code}: {errDetail}");
                    }

                    string rawJson = ExtractModelText(rawBody, isInteractions);
                    if (string.IsNullOrWhiteSpace(rawJson))
                        throw new Exception("Leere Antwort von Gemini erhalten.");

                    AuraStorage.IncrementQuota(activeModel);
                    return ParseStepResponse(rawJson);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    lastError = new TimeoutException($"Zeitüberschreitung bei {activeModel}.");
                    string? fb = AuraStorage.GetNextFallbackModel(activeModel);
                    if (attempt < maxAttempts && fb != null)
                    {
                        onStatus($"Timeout bei {activeModel} – wechsle auf {fb}…");
                        activeModel = fb;
                        await Task.Delay(600, ct);
                        continue;
                    }
                    throw lastError;
                }
                catch (Exception ex) when (attempt < maxAttempts && !ct.IsCancellationRequested)
                {
                    lastError = ex;
                    string? fb = AuraStorage.GetNextFallbackModel(activeModel);
                    if (fb != null)
                    {
                        onStatus($"Fehler bei {activeModel} – wechsle auf {fb}…");
                        activeModel = fb;
                    }
                    else
                    {
                        onStatus("Verbindung klemmt – neuer Versuch…");
                    }
                    await Task.Delay(800, ct);
                }
            }

            throw lastError ?? new Exception("Unbekannter Gemini-API-Fehler.");
        }

        public static async Task<(bool Ok, string Message)> TestConnectionAsync(AuraConfig cfg)
        {
            if (string.IsNullOrWhiteSpace(cfg.ApiKey)) return (false, "Bitte zuerst einen API-Key eingeben.");
            using var cts = new CancellationTokenSource(15000);
            try
            {
                string model = string.IsNullOrWhiteSpace(cfg.Model) ? "gemini-3.5-flash-lite" : cfg.Model;
                bool isInteractions = model.StartsWith("gemini-4", StringComparison.OrdinalIgnoreCase);
                HttpRequestMessage req;

                if (isInteractions)
                {
                    var body = new JsonObject { ["model"] = model, ["input"] = "Antworte nur mit OK." };
                    req = new HttpRequestMessage(HttpMethod.Post, "https://generativelanguage.googleapis.com/v1beta/interactions")
                    {
                        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
                    };
                    req.Headers.Add("x-goog-api-key", cfg.ApiKey);
                }
                else
                {
                    string url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(cfg.ApiKey)}";
                    var body = new JsonObject
                    {
                        ["contents"] = new JsonArray
                        {
                            new JsonObject { ["role"] = "user", ["parts"] = new JsonArray { new JsonObject { ["text"] = "Antworte nur mit OK." } } }
                        }
                    };
                    req = new HttpRequestMessage(HttpMethod.Post, url)
                    {
                        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
                    };
                }

                using var res = await Http.SendAsync(req, cts.Token);
                string raw = await res.Content.ReadAsStringAsync(cts.Token);
                if (!res.IsSuccessStatusCode)
                    return (false, $"HTTP {(int)res.StatusCode}: {ExtractApiError(raw)}");
                return (true, $"Verbunden ({model})");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        private static string ExtractApiError(string rawBody)
        {
            try
            {
                using var doc = JsonDocument.Parse(rawBody);
                if (doc.RootElement.TryGetProperty("error", out var err) && err.TryGetProperty("message", out var msg))
                    return msg.GetString() ?? "API-Fehler";
            }
            catch { }
            return rawBody.Length > 140 ? rawBody[..140] : rawBody;
        }

        private static string ExtractModelText(string rawBody, bool isInteractions)
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;
            if (isInteractions)
            {
                if (root.TryGetProperty("outputs", out var outputs) && outputs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var o in outputs.EnumerateArray())
                    {
                        if (o.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                            return t.GetString() ?? "";
                    }
                }
                if (root.TryGetProperty("output_text", out var ot) && ot.ValueKind == JsonValueKind.String)
                    return ot.GetString() ?? "";
                return "";
            }
            else
            {
                if (root.TryGetProperty("candidates", out var cands) && cands.GetArrayLength() > 0)
                {
                    var parts = cands[0].GetProperty("content").GetProperty("parts");
                    if (parts.GetArrayLength() > 0 && parts[0].TryGetProperty("text", out var t))
                        return t.GetString() ?? "";
                }
                return "";
            }
        }

        private static GeminiStepResponse ParseStepResponse(string rawText)
        {
            string cleaned = rawText.Trim();
            if (cleaned.StartsWith("```json", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[7..];
            else if (cleaned.StartsWith("```")) cleaned = cleaned[3..];
            if (cleaned.EndsWith("```")) cleaned = cleaned[..^3];
            cleaned = cleaned.Trim();

            using var doc = JsonDocument.Parse(cleaned);
            var root = doc.RootElement;
            var res = new GeminiStepResponse
            {
                Thought = GetStr(root, "thought"),
                SaveNote = GetStr(root, "save_note"),
                Summary = GetStr(root, "summary"),
                Done = GetBool(root, "done"),
                Fail = GetBool(root, "fail")
            };

            if (root.TryGetProperty("plan", out var pl) && pl.ValueKind == JsonValueKind.Array)
                foreach (var item in pl.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        res.Plan.Add(item.GetString()!);

            if (root.TryGetProperty("entities", out var ent) && ent.ValueKind == JsonValueKind.Array)
                foreach (var item in ent.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        res.Entities.Add(item.GetString()!);

            if (root.TryGetProperty("actions", out var acts) && acts.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in acts.EnumerateArray())
                {
                    if (a.ValueKind != JsonValueKind.Object) continue;
                    res.Actions.Add(new AgentAction
                    {
                        Action = GetStr(a, "action").Trim().ToLowerInvariant(),
                        Id = GetNullableInt(a, "id"),
                        Text = GetStr(a, "text"),
                        Query = GetStr(a, "query"),
                        Path = GetStr(a, "path"),
                        Target = GetStr(a, "target"),
                        Command = GetStr(a, "command"),
                        Direction = string.IsNullOrWhiteSpace(GetStr(a, "direction")) ? "down" : GetStr(a, "direction"),
                        Submit = GetBool(a, "submit"),
                        X = GetNullableDouble(a, "x"),
                        Y = GetNullableDouble(a, "y"),
                        X2 = GetNullableDouble(a, "x2"),
                        Y2 = GetNullableDouble(a, "y2")
                    });
                }
            }

            return res;
        }

        private static string GetStr(JsonElement el, string prop)
        {
            if (!el.TryGetProperty(prop, out var p)) return "";
            return p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : (p.ValueKind == JsonValueKind.Null ? "" : p.ToString());
        }

        private static bool GetBool(JsonElement el, string prop)
        {
            if (!el.TryGetProperty(prop, out var p)) return false;
            return p.ValueKind == JsonValueKind.True;
        }

        private static int? GetNullableInt(JsonElement el, string prop)
        {
            if (!el.TryGetProperty(prop, out var p) || p.ValueKind == JsonValueKind.Null) return null;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v)) return v;
            if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out int sv)) return sv;
            return null;
        }

        private static double? GetNullableDouble(JsonElement el, string prop)
        {
            if (!el.TryGetProperty(prop, out var p) || p.ValueKind == JsonValueKind.Null) return null;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out double v)) return v;
            if (p.ValueKind == JsonValueKind.String && double.TryParse(p.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sv)) return sv;
            return null;
        }
    }
}
