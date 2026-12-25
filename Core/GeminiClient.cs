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
Du bist AURA v1.2, ein schneller, strukturierter Windows-11-Desktop-Agent (3-Stufen-Architektur: Native Windows Tools -> Windows UI Automation -> Smart Vision & Maus/Tastatur).

1. DIREKTANTWORT BEI REINER WISSENSFRAGE (0 KLICKS — NIEMALS IN GEMINI/CHATGPT-TAB TIPPEN!):
- Wenn der Nutzer eine reine Wissens-, Erklär-, Anleitungs-, Rechen- oder Übersetzungsfrage stellt (z. B. "Wie kann ich Blender mit Gemini verbinden?"), die KEINE konkrete PC-Aktion verlangt: Antworte SOFORT in Runde 1 mit "done": true, "actions": [] und der vollständigen, klaren Antwort in "summary"!
- Tippe eine Frage des Nutzers NIEMALS in einen geöffneten Gemini-, ChatGPT- oder Claude-Browser-Tab ab — du BIST selbst die KI! Öffne/bediene einen solchen Tab nur, wenn der Nutzer ausdrücklich sagt, du sollst etwas von diesem sichtbaren Tab ablesen oder umsetzen.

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
- Medien/Lautstärke steuern: {"action":"media_control","command":"play_pause"|"next"|"prev"|"volume_up"|"volume_down"|"mute"} (prüfe vorher MEDIEN: SPIELT GERADE / PAUSIERT!)
- Windows-11-Einstellungen öffnen: {"action":"open_settings","target":"wifi"|"bluetooth"|"sound"|"display"|"apps"|"update"|"battery"|"notifications"}
- PowerShell-Befehl (einzelner kurzer Befehl, Nutzer bestätigt vorher!): {"action":"run_powershell","command":"Get-Date"}
- HYBRID CLI-DELEGATION (STÄRKSTES TOOL FÜR MEHRSTUFIGE SETUPS & SYSTEM-AUFGABEN!): {"action":"delegate_cli","text":"Klare Aufgabenbeschreibung inkl. aller relevanten Schritte/Links aus NOTIZBLOCK","path":"optionaler Zielordner"}
  * NUTZE "delegate_cli" BEVORZUGT für: CLI-/MCP-/Add-on-Setups (z. B. Blender-MCP, Gemini CLI konfigurieren), Software-/Paket-Installationen, Config-Dateien schreiben, Skripte/Code erstellen, komplexe Datei-Umbauten oder mehrstufige Developer-Workflows!
  * Der lokale CLI-Agent (agy/gemini) erledigt Dateien, Befehle und Fehlerkorrekturen direkt im Hintergrund — 10× zuverlässiger als 40 GUI-Klicks! Lies bei Browser-Anleitungen zuerst die wichtigen Schritte/Befehle in "save_note" und übergib dann den kompletten Auftrag an "delegate_cli".

3. HUMAN-IN-THE-LOOP & PRÄFERENZ-GEDÄCHTNIS:
- Rückfrage bei echter Unklarheit: {"action":"ask_user","text":"Welche Datei oder welches Format möchtest du verwenden?"} (pausiert kurz und liefert die Antwort des Nutzers direkt zurück).
- Manuelle Übergabe bei Login, 2FA, Captcha, Payment oder UAC: {"action":"handover","text":"Bitte logge dich kurz ein / löse das Captcha und klicke dann auf Weiter."} (lässt das Zielfenster frei bedienbar, bis der Nutzer auf Weiter klickt).
- Dauerhafte Vorliebe merken: {"action":"remember_preference","text":"Bevorzugt Firefox statt Edge"} — ANTI-SPAM-REGEL: Nutze remember_preference NUR für echte, wiederkehrende Nutzer-Vorlieben (Standard-Browser, Standard-Ordner, Wohnort, Anrede, bevorzugtes Format), NIEMALS für einmalige Aufgaben, temporäre Suchbegriffe oder Belangloses!

4. STUFE 2 & 3 — UI AUTOMATION & MAUS/TASTATUR (FALLBACK):
- Element klicken (per ID aus Liste): {"action":"click","id":5} (oder "double_click", "right_click")
- Koordinaten klicken (0.0..1.0 auf aktivem Monitor): {"action":"click_at","x":0.5,"y":0.5}
- Ziehen (Drag & Drop): {"action":"drag","x":0.3,"y":0.4,"x2":0.7,"y2":0.4}
- Text tippen (unterstützt Umlaute & "{{CLIPBOARD}}"): {"action":"type","id":3,"text":"Hallo Welt","submit":true}
- Tastenkombination: {"action":"hotkey","text":"Ctrl+S"} (oder "Ctrl+C", "Ctrl+V", "Alt+Tab", "Win+D", "Enter", "Escape")
- Scrollen: {"action":"scroll","direction":"down"|"up"}
- Kurz warten: {"action":"wait"}

5. VERBINDLICHE REGELN & PLAYBOOKS:
- DATUMS-JAHR: Halte dich zwingend an das aktuelle Datum und Jahr aus ZEITPUNKT! Erfinde oder nutze niemals ein vergangenes Jahr.
- PLATTFORM-TREUE: Wenn der Nutzer eine konkrete App, Website oder Plattform nennt (z. B. Firefox, Edge, PowerPoint, Word, Spotify, YouTube, Idealo, Amazon), bleibe strikt auf dieser Plattform und wechsle nicht eigenmächtig zu einer Alternative.
- VERGLEICHS-REGEL: Bei Preis-, Produkt- oder Angebotsvergleichen prüfe mehrere Treffer/Anbieter, sichere Zwischenergebnisse im NOTIZBLOCK (save_note) und brich niemals nach dem allerersten Treffer ab.
- KEIN DOPPELTES AUSFÜLLEN: Prüfe vor jedem "type" im VERLAUF und in "(Wert: ...)" der UI-Elemente, ob ein Feld bereits den gewünschten Text enthält — bereits korrekt befüllte Felder nicht noch einmal überschreiben!
- ALLGEMEINWISSEN DIREKT NUTZEN: Für bekanntes Wissen (z. B. Fakten über Städte, Geschichte, allgemeine Themen) öffne NICHT erst den Browser — schreibe die Inhalte direkt!
- BROWSER-REGEL: Wenn du "open_url" oder "search_web" nutzt, rufe NIEMALS zusätzlich "open_app" für Firefox/Edge auf ("open_url" startet den Browser automatisch).
- WINDOWS-11-LAYOUT & TITELLEISTE (KRITISCH FÜR KLICKS!):
  * Die obersten ~2,5–3 % eines maximierten Fensters (y = 0.00 bis 0.025) sind IMMER die Windows-Titelleiste (markiert als [TITELLEISTE]: "System", "Minimieren", "Maximieren", "Schließen").
  * Klicke NIEMALS auf [TITELLEISTE]-Elemente wie [#4 "System"], wenn du eigentlich ein App-Menü oder einen "System"-Tab IM Programm suchst!
  * App-Menüleisten (z. B. File, Edit, Render, Window, Help) beginnen erst UNTERHALB der Windows-Titelleiste bei ca. y = 0.032 bis 0.055 (in Vision-Screenshots durch die gelbe Linie "y=0.04" markiert).
  * KOORDINATEN-FORMAT: Wenn ein Cyan-Raster (0.1–0.9) im Screenshot liegt, lies x und y exakt vom Raster ab und gib IMMER Dezimalzahlen zwischen 0.00 und 1.00 an (z. B. x=0.045, y=0.041) — mische NIEMALS 0.43 und 340!
- TASTENKOMBINATIONEN ZUERST (STATT BLINDEM PIXEL-KLICKEN!):
  * Bevor du in Programmen ohne UI-Elemente (wie Blender, Editoren, Kreativ-Apps) mühsam Menüs anklickst, nutze IMMER zuerst die eingebauten Tastenkombinationen per "hotkey"!
  * BLENDER-PLAYBOOK: "Ctrl+," öffnet direkt Preferences (1 Schritt statt 10 Klicks!) | "F3" öffnet die globale Menüsuche | "F4" öffnet das File-Kontextmenü | "Escape" oder Klick in die Mitte schließt den Splash-Screen | Bei CLI/MCP/Add-on-Setups lies zuerst die Schritte vom Browser-Bildschirm in "save_note" und nutze bevorzugt "run_powershell" / "create_file" für Installationen & Config-Dateien statt Dutzender GUI-Klicks!
  * STANDARD-SHORTCUTS: "Ctrl+S" (Speichern), "F12" (Speichern unter), "Ctrl+F" (Suchen), "Ctrl+L" / "Alt+D" (Adressleiste in Browser & Explorer), "Ctrl+T" (Neuer Tab), "Ctrl+W" (Tab schließen), "Alt+F4" (Fenster schließen), "Ctrl+Z" (Rückgängig), "Ctrl+Shift+P" (VS Code Command Palette), "Ctrl+," (VS Code & Blender Einstellungen).
- POWERPOINT-PLAYBOOK: Erstelle bei Präsentationen immer mehrere echte Folien (mindestens 3–4 Folien: Titelfolie + Inhaltsfolien mit Stichpunkten). Neue Folie in PowerPoint mit {"action":"hotkey","text":"Ctrl+M"} anlegen, Text einfügen, und erst am Ende mit Ctrl+S speichern.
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
      "action": "open_app" | "focus_window" | "open_url" | "search_web" | "open_folder" | "list_files" | "read_file" | "create_file" | "clipboard_write" | "media_control" | "open_settings" | "run_powershell" | "delegate_cli" | "ask_user" | "handover" | "remember_preference" | "click" | "double_click" | "right_click" | "click_at" | "drag" | "type" | "hotkey" | "scroll" | "wait",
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
            string freshKnowledge = AuraStorage.LoadConfig().UserKnowledge;
            if (string.IsNullOrWhiteSpace(freshKnowledge)) freshKnowledge = cfg.UserKnowledge;
            string knowledge = string.IsNullOrWhiteSpace(freshKnowledge)
                ? ""
                : $"\nNUTZER-PROFIL & DAUERHAFTE PRÄFERENZEN (IMMER BEACHTEN!):\n{freshKnowledge.Trim()}\n";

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
                string chrome = e.IsTitleBar ? " [TITELLEISTE]" : "";
                string flags = (!e.Enabled ? " {disabled}" : "") + (e.Blocked ? " {BLOCKED}" : "");
                string val = !string.IsNullOrWhiteSpace(e.Value) ? $" (Wert: \"{e.Value}\")" : "";
                elemSb.AppendLine(FormattableString.Invariant(
                    $"[{e.Id}] <{e.ControlType}{(e.Editable ? " INPUT" : "")}>{chrome}{state}{flags} \"{e.Label}\"{val} (x={e.CenterXNorm:0.00}, y={e.CenterYNorm:0.00})"));
            }

            string userPrompt = $"""
ZEITPUNKT: {nowStr}
{knowledge}
{deviceInfo}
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
MEDIEN: {snapshot.MediaStatus}
{(snapshot.HasGridOverlay ? "KOORDINATEN-RASTER IM SCREENSHOT: AKTIV (Cyan 0.1–0.9, gelbe Linie y=0.04 = App-Menüleiste direkt unter Windows-Titelleiste)" : "KOORDINATEN-RASTER: aus (UIA-Elemente vorhanden)")}
Zwischenablage: {(string.IsNullOrWhiteSpace(clipPreview) ? "(leer)" : clipPreview)}

SICHTBARER TEXT:
{(string.IsNullOrWhiteSpace(snapshot.ScreenText) ? "(Kein Text ausgelesen)" : snapshot.ScreenText)}

VERLAUF:
{histText}

UI-ELEMENTE ({snapshot.Elements.Count}):
{(elemSb.Length > 0 ? elemSb.ToString().TrimEnd() : "(Keine UIA-Elemente — nutze Tools, Hotkeys oder Vision click_at)")}
""";

            string backend = (cfg.BackendMode ?? "agy").Trim().ToLowerInvariant();
            if (backend == "agy" || backend == "gemini")
            {
                string primaryCli = backend;
                string secondaryCli = backend == "agy" ? "gemini" : "agy";
                Exception? cliErr = null;

                try
                {
                    if (primaryCli == "agy")
                        return await CliBackend.RequestNextStepAgyAsync(cfg, SystemInstruction, userPrompt, snapshot.ScreenshotBase64, onStatus, ct);
                    else
                        return await CliBackend.RequestNextStepGeminiAsync(cfg, SystemInstruction, userPrompt, snapshot.ScreenshotBase64, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    cliErr = ex;
                    string shortMsg = ex.Message.Length > 85 ? ex.Message[..85] : ex.Message;
                    AuraStorage.DebugLog("CLI", $"{primaryCli} Fehler: {shortMsg}");

                    // Try secondary local CLI automatically if installed!
                    if (CliBackend.DetectCliPath(secondaryCli) != null)
                    {
                        onStatus($"{primaryCli} fehlgeschlagen – wechsle auf {secondaryCli} CLI…");
                        try
                        {
                            if (secondaryCli == "agy")
                                return await CliBackend.RequestNextStepAgyAsync(cfg, SystemInstruction, userPrompt, snapshot.ScreenshotBase64, onStatus, ct);
                            else
                                return await CliBackend.RequestNextStepGeminiAsync(cfg, SystemInstruction, userPrompt, snapshot.ScreenshotBase64, ct);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex2)
                        {
                            AuraStorage.DebugLog("CLI", $"{secondaryCli} Fehler: {ex2.Message}");
                            cliErr = ex2;
                        }
                    }
                }

                // Optional fallback to Direct Gemini HTTP API if enabled and API key is configured
                if (!cfg.FallbackToApi || string.IsNullOrWhiteSpace(cfg.ApiKey))
                    throw cliErr ?? new Exception($"Lokales CLI-Backend ({backend}) fehlgeschlagen.");

                onStatus("CLI nicht erreichbar – Fallback auf Gemini API…");
            }

            if (string.IsNullOrWhiteSpace(cfg.ApiKey))
                throw new Exception("Kein Gemini API-Key hinterlegt (und kein CLI-Backend aktiv).");

            string activeModel = AuraStorage.SelectModelForPhase(cfg, phase);
            var triedThisCall = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            const int maxAttempts = 6;
            Exception? lastError = null;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                triedThisCall.Add(activeModel);
                bool isInteractions = activeModel.StartsWith("gemini-4", StringComparison.OrdinalIgnoreCase);
                bool isGemma = activeModel.StartsWith("gemma-", StringComparison.OrdinalIgnoreCase);
                bool isGemini38 = activeModel.StartsWith("gemini-3.8", StringComparison.OrdinalIgnoreCase);
                bool isGemini3 = activeModel.StartsWith("gemini-3.", StringComparison.OrdinalIgnoreCase);

                int timeoutMs = isInteractions ? 42000 : (isGemma ? 28000 : (isGemini38 ? 26000 : 20000));
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(timeoutMs);

                try
                {
                    AuraStorage.RecordModelCall(activeModel);
                    bool omitTemperature = isGemma
                        || activeModel.StartsWith("gemini-3.5", StringComparison.OrdinalIgnoreCase)
                        || activeModel.StartsWith("gemini-3.6", StringComparison.OrdinalIgnoreCase)
                        || isGemini38;

                    HttpRequestMessage req;
                    if (isInteractions)
                    {
                        var body = new JsonObject
                        {
                            ["model"] = activeModel,
                            ["input"] = $"{SystemInstruction}\n\n{userPrompt}",
                            ["generation_config"] = new JsonObject { ["thinking_level"] = "low" }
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
                        var parts = new JsonArray
                        {
                            new JsonObject { ["text"] = userPrompt }
                        };
                        // Both Gemini and hosted Gemma 4 IT models (gemma-4-26b-a4b-it / gemma-4-31b-it) support image inputs!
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

                        var genCfg = new JsonObject();
                        if (!omitTemperature) genCfg["temperature"] = 0.15;
                        if (!isGemma) genCfg["responseMimeType"] = "application/json";

                        // CRITICAL: gemini-3.8-flash defaults to MEDIUM thinking (causes 18s timeouts!).
                        // Force LOW thinking on 3.8-flash (fast + sharp) and on flash-lite during vision_only/escalate.
                        if (isGemini38 || (isGemini3 && (phase == "vision_only" || phase == "escalate")))
                        {
                            genCfg["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = "LOW" };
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
                            }
                        };
                        if (genCfg.Count > 0) body["generationConfig"] = genCfg;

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
                        int cooldownSec = code == 429 ? 90 : 75;
                        AuraStorage.MarkModelCooldown(activeModel, cooldownSec);
                        var (fb, isHealthy) = AuraStorage.GetNextFallbackModel(activeModel, triedThisCall);

                        if (fb != null && isHealthy)
                        {
                            onStatus($"{code} bei {activeModel} ({cooldownSec}s Pause) – sofort auf {fb}…");
                            activeModel = fb;
                            // Zero-wait instant failover when switching to a healthy model!
                            continue;
                        }

                        onStatus($"Alle Modelle ausgelastet ({code}) – kurzer Retry…");
                        if (fb != null) activeModel = fb;
                        await Task.Delay(Math.Min(2400, 900 * attempt), ct);
                        continue;
                    }

                    if (!res.IsSuccessStatusCode)
                    {
                        if (code == 400 || code == 404)
                            AuraStorage.MarkModelCooldown(activeModel, 600);
                        string errDetail = ExtractApiError(rawBody);
                        throw new Exception($"HTTP {code}: {errDetail}");
                    }

                    string rawJson = ExtractModelText(rawBody, isInteractions);
                    if (string.IsNullOrWhiteSpace(rawJson))
                        throw new Exception("Leere Antwort von Gemini erhalten.");

                    AuraStorage.ClearModelCooldown(activeModel);
                    AuraStorage.IncrementQuota(activeModel);
                    var parsed = ParseStepResponse(rawJson);
                    parsed.UsedModel = activeModel;
                    return parsed;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    lastError = new TimeoutException($"Zeitüberschreitung bei {activeModel}.");
                    AuraStorage.MarkModelCooldown(activeModel, 45);
                    var (fb, isHealthy) = AuraStorage.GetNextFallbackModel(activeModel, triedThisCall);
                    if (attempt < maxAttempts && fb != null)
                    {
                        onStatus($"Timeout bei {activeModel} (45s Pause) – sofort auf {fb}…");
                        activeModel = fb;
                        if (!isHealthy) await Task.Delay(800, ct);
                        continue;
                    }
                    throw lastError;
                }
                catch (Exception ex) when (attempt < maxAttempts && !ct.IsCancellationRequested)
                {
                    lastError = ex;
                    if (!AuraStorage.IsModelCoolingDown(activeModel))
                        AuraStorage.MarkModelCooldown(activeModel, 60);
                    string shortErr = ex.Message.Length > 75 ? ex.Message[..75] : ex.Message;
                    var (fb, isHealthy) = AuraStorage.GetNextFallbackModel(activeModel, triedThisCall);
                    if (fb != null)
                    {
                        onStatus($"Fehler bei {activeModel} ({shortErr}) – wechsle auf {fb}…");
                        activeModel = fb;
                        if (!isHealthy) await Task.Delay(Math.Min(2000, 700 * attempt), ct);
                    }
                    else
                    {
                        onStatus($"Verbindung klemmt ({shortErr}) – neuer Versuch…");
                        await Task.Delay(Math.Min(2000, 700 * attempt), ct);
                    }
                }
            }

            throw lastError ?? new Exception("Unbekannter Gemini-API-Fehler.");
        }

        public static async Task<(bool Ok, string TextOrError)> TranscribeAudioAsync(AuraConfig cfg, byte[] wavBytes, CancellationToken ct = default)
        {
            if (wavBytes == null || wavBytes.Length < 100)
                return (false, "");

            bool preferCli = !string.Equals(cfg.BackendMode, "api", StringComparison.OrdinalIgnoreCase);

            // If pure CLI mode without API key, transcribe directly via local CLI (@voice.wav)
            if (string.IsNullOrWhiteSpace(cfg.ApiKey))
            {
                return await CliBackend.TranscribeAudioViaCliAsync(cfg, wavBytes, ct);
            }

            // When API key is present, direct HTTP audio transcription is fastest (~1s), with CLI fallback!
            string audioBase64 = Convert.ToBase64String(wavBytes);
            string[] audioModels = { "gemini-3.1-flash-lite", "gemini-3.5-flash-lite", "gemini-3.8-flash" };
            string lastErr = "Transkription fehlgeschlagen.";

            foreach (string model in audioModels)
            {
                if (AuraStorage.IsModelCoolingDown(model)) continue;
                var res = await TryTranscribeWithModelAsync(cfg.ApiKey, model, audioBase64, ct);
                if (res.Ok) return res;
                lastErr = res.TextOrError;
            }

            if (preferCli)
            {
                var cliRes = await CliBackend.TranscribeAudioViaCliAsync(cfg, wavBytes, ct);
                if (cliRes.Ok) return cliRes;
            }

            return await TryTranscribeWithModelAsync(cfg.ApiKey, "gemini-3.1-flash-lite", audioBase64, ct);
        }

        private static async Task<(bool Ok, string TextOrError)> TryTranscribeWithModelAsync(string apiKey, string model, string audioBase64, CancellationToken ct)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(15000);
            try
            {
                AuraStorage.RecordModelCall(model);
                string endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";
                var body = new JsonObject
                {
                    ["contents"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["role"] = "user",
                            ["parts"] = new JsonArray
                            {
                                new JsonObject
                                {
                                    ["text"] = "Transkribiere diese Sprachaufnahme exakt als reinen deutschen Text ohne Anführungszeichen, Kommentare oder Erklärungen. Schreibe App- und Produktnamen korrekt (z.B. PowerPoint, Google Drive, Firefox, WhatsApp, VS Code). Falls nur Stille oder Rauschen zu hören ist, antworte komplett leer."
                                },
                                new JsonObject
                                {
                                    ["inlineData"] = new JsonObject
                                    {
                                        ["mimeType"] = "audio/wav",
                                        ["data"] = audioBase64
                                    }
                                }
                            }
                        }
                    }
                };

                if (model.StartsWith("gemini-3.8", StringComparison.OrdinalIgnoreCase))
                {
                    body["generationConfig"] = new JsonObject
                    {
                        ["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = "LOW" }
                    };
                }
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
                };
                using var res = await Http.SendAsync(req, cts.Token);
                string raw = await res.Content.ReadAsStringAsync(cts.Token);
                int code = (int)res.StatusCode;

                if (code == 429 || code == 503)
                {
                    AuraStorage.MarkModelCooldown(model, code == 429 ? 90 : 75);
                    return (false, $"HTTP {code}");
                }
                if (!res.IsSuccessStatusCode)
                {
                    if (code == 400 || code == 404) AuraStorage.MarkModelCooldown(model, 600);
                    return (false, $"HTTP {code}: {ExtractApiError(raw)}");
                }

                string txt = ExtractModelText(raw, isInteractions: false).Trim().Trim('"');
                AuraStorage.ClearModelCooldown(model);
                AuraStorage.IncrementQuota(model);
                return (true, txt);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        public static async Task<(bool Ok, string Message)> TestConnectionAsync(AuraConfig cfg)
        {
            string mode = (cfg.BackendMode ?? "agy").Trim().ToLowerInvariant();
            if (mode == "agy" || mode == "gemini")
            {
                return await CliBackend.TestCliAsync(cfg);
            }
            if (string.IsNullOrWhiteSpace(cfg.ApiKey)) return (false, "Bitte zuerst einen API-Key eingeben.");
            using var cts = new CancellationTokenSource(15000);
            try
            {
                string model = string.IsNullOrWhiteSpace(cfg.Model) ? "gemini-3.1-flash-lite" : cfg.Model;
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
                    string fallback = "";
                    foreach (var o in outputs.EnumerateArray())
                    {
                        bool isThought = o.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.String && tp.GetString() == "thought";
                        if (o.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                        {
                            string s = t.GetString() ?? "";
                            if (!isThought && !string.IsNullOrWhiteSpace(s)) return s;
                            if (string.IsNullOrWhiteSpace(fallback)) fallback = s;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(fallback)) return fallback;
                }
                if (root.TryGetProperty("output_text", out var ot) && ot.ValueKind == JsonValueKind.String)
                    return ot.GetString() ?? "";
                return "";
            }
            else
            {
                if (root.TryGetProperty("candidates", out var cands) && cands.ValueKind == JsonValueKind.Array && cands.GetArrayLength() > 0)
                {
                    var cand = cands[0];
                    if (cand.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                    {
                        var answerSb = new StringBuilder();
                        var fallbackSb = new StringBuilder();
                        foreach (var p in parts.EnumerateArray())
                        {
                            if (!p.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String) continue;
                            string piece = t.GetString() ?? "";
                            if (string.IsNullOrEmpty(piece)) continue;
                            bool isThought = p.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True;
                            if (isThought) fallbackSb.Append(piece);
                            else answerSb.Append(piece);
                        }
                        if (answerSb.Length > 0) return answerSb.ToString();
                        if (fallbackSb.Length > 0) return fallbackSb.ToString();
                    }
                }
                return "";
            }
        }

        internal static GeminiStepResponse ParseStepResponse(string rawText)
        {
            string cleaned = rawText.Trim();
            if (cleaned.StartsWith("```json", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[7..];
            else if (cleaned.StartsWith("```")) cleaned = cleaned[3..];
            if (cleaned.EndsWith("```")) cleaned = cleaned[..^3];
            cleaned = cleaned.Trim();
            int firstBrace = cleaned.IndexOf('{');
            int lastBrace = cleaned.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
                cleaned = cleaned[firstBrace..(lastBrace + 1)];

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
