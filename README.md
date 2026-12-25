# AURA — Native Windows 11 Hybrid CLI + Desktop AI Agent (v1.2.0)

Systemweiter KI-Agent für Windows 11 (C# / .NET 8 WPF) mit **Hybrid-Architektur**:
- **Lokale CLI als Haupt-Backend:** Läuft direkt über **Antigravity CLI (`agy`)** (persistente `stream-json`-Session + `--json-schema`) oder **Gemini CLI (`gemini`)** über deinen eingeloggten Google-Account – ganz ohne instabilen Free-Tier-API-Key (Direkte Gemini HTTP-API bleibt als optionaler Fallback erhalten).
- **Hybrid-Delegation (`delegate_cli`):** Komplexe Setups, Datei-/Code-Arbeiten, Paket-Installationen und Konfigurationen (z. B. Blender-MCP / Gemini-CLI-Setup) delegiert AURA direkt an den lokalen CLI-Agenten mit Live-Fortschritt in der Gedankenblase und Safety-Guard-Bestätigung.
- **Native Windows-GUI-Steuerung:** Windows UI Automation (inkl. `[TITELLEISTE]`-Erkennung), Smart Vision mit automatischem 10%-Koordinatenraster, Pixel-Diff-Sensor, Win32 `SendInput` (inkl. deutscher OEM-Shortcuts wie `Ctrl+,`), Core Audio Medien-Status, natives `winmm.dll`-Mikrofon und organischer Top-Edge-Wellen-Orb (`Alt+A`).

## Einrichtung
1. In PowerShell sicherstellen, dass `agy` (via `agy login`) oder `gemini` eingeloggt ist.
2. `AURA.exe` starten → im System-Tray unter **Einstellungen** das gewünschte KI-Backend (`Antigravity CLI (agy)`, `Gemini CLI (gemini)` oder `Direkte Gemini API`) wählen und **Backend testen** klicken.
3. Mit **`Alt + A`** AURA jederzeit vom oberen Bildschirmrand hervorholen.
