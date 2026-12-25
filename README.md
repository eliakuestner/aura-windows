# AURA — Native Windows 11 AI Agent (v1.1.1)

Systemweiter KI-Agent für Windows 11 (C# / .NET 8 WPF + Windows UI Automation + Smart Vision + Win32 `SendInput` + Natives `winmm.dll` Audio-Recording + Windows Core Audio Medien-Status).

## Highlights in v1.1.1 (Master-Parität mit Browser v1.1.1 & Android v2.1.0)
- **Human-in-the-Loop (`ask_user` & `handover`):** Aktive Rückfragen direkt im Overlay (Text + natives Mikrofon) sowie nicht-fokussierende Übergabe-Pille bei Login, 2FA, Captcha, Payment oder UAC.
- **Dauerhaftes Präferenz-Gedächtnis (`remember_preference`):** Speichert wiederkehrende Nutzer-Vorlieben dedupliziert ganz oben im Profil (mit Anti-Spam-Regel) und synchronisiert live mit dem Einstellungsfenster.
- **Smart-Done & Fehler-Schutz (`anyActionFailed`):** Blockiert `done: true` bei fehlgeschlagenen Teilaktionen oder reinem Scrollen/Warten, erkennt `ComboBox`-Auswahlen sauber, schützt Buchungen/Reservierungen im Safety-Guard und erlaubt 600-Zeichen-Summaries.
- **5%-Koordinaten-Raster & ID-Normalisierung:** Erkennt leicht versetzte Wiederholungs- und Ping-Pong-Klicks zuverlässig als Schleife.
- **Windows-Medien-Status (`MediaStatusHelper`):** Meldet live über Core Audio (`IAudioMeterInformation` + `IAudioSessionManager2`), ob Medien gerade laufen (`SPIELT GERADE`) oder pausiert sind (`PAUSIERT`).
- **Prompt-Regeln & Werte-Logging:** Datums-Jahr-Treue, Plattform-Treue, Vergleichs-Regel und vollständiges Logging eingetragener Textwerte gegen doppeltes Ausfüllen.
- **Debug-Konsole mit `.txt`-Export** zusätzlich zum Kopier-Button.
- **Organischer Top-Edge-Wellen-Orb (`Alt+A`), Pause + Live-Zwischenrufe, Smart-Cooldown & 6er-Modell-Pool** aus v1.0.3.
