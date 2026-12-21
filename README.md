# AURA — Native Windows 11 AI Agent (v1.0.3)

Systemweiter KI-Agent für Windows 11 (C# / .NET 8 WPF + Windows UI Automation + Smart Vision + Win32 `SendInput` + Natives `winmm.dll` Audio-Recording).

## Highlights in v1.0.3
- **Unsichtbar im Ruhezustand + Organische Wellen-Animation:** Der Orb ist standardmäßig ausgeblendet und fließt beim Drücken von **`Alt + A`** wie eine flüssige Welle organisch vom oberen Bildschirmrand nach unten heraus (und beim Schließen wieder nach oben weg).
- **Natives Mikrofon-Recording (ohne `Win+H`-Popup):** Nimmt direkt über Win32 `winmm.dll` im Hintergrund auf, lässt den Orb live zur Stimme pulsieren, erkennt automatisch Sprechpausen und transkribiert sauber über Gemini Audio.
- **Pausieren & Live-Zwischenrufe:** Über **`⏸`** in der Gedankenblase (oder Klick auf den Orb / `Alt + A` während eines Laufs) pausiert AURA sofort – du kannst per Text oder Sprache einen Zwischenruf geben und AURA passt seinen Plan direkt an.
- **Stabiler Modell-Pool + Smart-Cooldown:** `gemini-3.1-flash-lite` (#1) → `gemini-3.8-flash` (#2) → `gemma-4-26b-a4b-it` → `gemma-4-31b-it` → `gemini-3.5-flash-lite` → `gemini-4-hydrogen`.

## Steuerung
- **`Alt + A`**: AURA vom oberen Bildschirmrand hervorholen / während eines Laufs pausieren für Zwischenruf.
- **`Strg + Alt + S`**: Sofortiger Not-Aus (Kill-Switch).
- **System-Tray (unten rechts):** Einstellungen, Debug-Konsole, App-Scanner & Beenden.
