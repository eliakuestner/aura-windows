# AURA — Native Windows 11 AI Agent (v1.0.0)

Systemweiter KI-Agent für Windows 11 (C# / .NET 8 WPF + Windows UI Automation + Smart Vision + Win32 `SendInput`).

## Architektur (3 Stufen)
1. **Native Windows Tools:** Apps direkt starten (inkl. Startmenü & Microsoft Store Apps), Fenster fokussieren, Ordner/Dateien lesen & anlegen, Zwischenablage, Mediensteuerung, `ms-settings:` (WLAN, Bluetooth, Ton, Display), Websuche & optional PowerShell (mit Safety-Guard).
2. **Windows UI Automation (UIA):** Liest Buttons, Eingabefelder, Menüs, Tabs und Schalterzustände (`[AN]`/`[AUS]`) direkt aus dem aktiven Fenster – inklusive Multi-Monitor- und PerMonitorV2-DPI-Unterstützung.
3. **Smart Vision + Win32 Input:** Gezielte Monitor-Screenshots (Runde 1, Canvas-Apps, Eskalation) und präzise Maus-/Tastatursteuerung (`SendInput` inkl. Unicode für Umlaute und `{{CLIPBOARD}}`).

## Steuerung
- **`Alt + A`**: AURA Prompt-Pille überall in Windows öffnen/schließen.
- **`Strg + Alt + S`** (oder **`Esc`** / Klick auf Orb): Sofortiger Not-Aus (Kill-Switch).
- **System-Tray (unten rechts):** Einstellungen, Debug-Konsole, Geräte-Scan & Beenden.

## Starten & Kompilieren
### Option A: Direkt lokal in VS Code / Terminal (.NET 8 SDK)
```powershell
dotnet run
```
### Option B: Fertige `AURA.exe` über GitHub Actions bauen
1. Projekt in ein GitHub-Repo pushen/hochladen.
2. Unter **Actions** das Artifact `AURA-Windows11-v1.0.0-win-x64` herunterladen (`AURA.exe` läuft ohne separate .NET-Installation).
