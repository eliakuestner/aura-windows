using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;

namespace AuraWindows.Models
{
    public sealed class AuraConfig
    {
        public string BackendMode { get; set; } = "agy"; // agy | gemini | api
        public string CliModel { get; set; } = "";
        public bool CliAutoApprove { get; set; } = false;
        public bool FallbackToApi { get; set; } = true;
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "gemini-3.1-flash-lite";
        public bool AutoRouting { get; set; } = true;
        public bool VisionEnabled { get; set; } = true;
        public bool TtsEnabled { get; set; } = false;
        public bool SafetyGuard { get; set; } = true;
        public bool AlwaysShowOrb { get; set; } = false;
        public bool ScreenEffectsEnabled { get; set; } = true;
        public int MaxRounds { get; set; } = 15;
        public double BubbleXRatio { get; set; } = 0.5;
        public string UserKnowledge { get; set; } = "";
    }

    public sealed class QuotaState
    {
        public string Date { get; set; } = DateTime.Now.ToString("yyyy-MM-dd");
        public Dictionary<string, int> Counts { get; set; } = new();
    }

    public sealed class SessionMemoryEntry
    {
        public long TimestampMs { get; set; }
        public string Goal { get; set; } = "";
        public string Summary { get; set; } = "";
        public string UsedModel { get; set; } = "";
        public string AppName { get; set; } = "";
        public List<string> Entities { get; set; } = new();
    }

    public sealed class DebugReport
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string StartedAt { get; set; } = "";
        public string Status { get; set; } = "Läuft…";
        public string Summary { get; set; } = "";
        public string UsedModel { get; set; } = "";
        public List<string> Entries { get; set; } = new();
    }

    public sealed class InstalledApp
    {
        public string Name { get; set; } = "";
        public string LaunchTarget { get; set; } = "";
        public string Kind { get; set; } = "shortcut"; // shortcut | uwp | builtin
    }

    public sealed class DeviceProfileData
    {
        public string MachineName { get; set; } = Environment.MachineName;
        public string OsVersion { get; set; } = Environment.OSVersion.VersionString;
        public string ScannedAt { get; set; } = "";
        public List<InstalledApp> Apps { get; set; } = new();
    }

    public sealed class OpenWindowInfo
    {
        public IntPtr Hwnd { get; set; }
        public string Title { get; set; } = "";
        public string ProcessName { get; set; } = "";
    }

    public sealed class UiElementInfo
    {
        public int Id { get; set; }
        public string ControlType { get; set; } = "";
        public string Label { get; set; } = "";
        public string Value { get; set; } = "";
        public bool Clickable { get; set; }
        public bool Editable { get; set; }
        public bool Checkable { get; set; }
        public bool Checked { get; set; }
        public bool Enabled { get; set; } = true;
        public bool Blocked { get; set; }
        public bool IsTitleBar { get; set; }
        public Rect Bounds { get; set; }
        public double CenterXNorm { get; set; }
        public double CenterYNorm { get; set; }
        public AutomationElement? Element { get; set; }
    }

    public sealed class ScreenSnapshot
    {
        public IntPtr ForegroundHwnd { get; set; }
        public string ProcessName { get; set; } = "unknown";
        public string WindowTitle { get; set; } = "";
        public System.Drawing.Rectangle MonitorBounds { get; set; }
        public string ScreenText { get; set; } = "";
        public string MediaStatus { get; set; } = "PAUSIERT";
        public List<UiElementInfo> Elements { get; set; } = new();
        public List<OpenWindowInfo> OpenWindows { get; set; } = new();
        public string? ScreenshotBase64 { get; set; }
        public bool HasGridOverlay { get; set; }
    }

    public sealed class AgentAction
    {
        public string Action { get; set; } = "";
        public int? Id { get; set; }
        public string Text { get; set; } = "";
        public string Query { get; set; } = "";
        public string Path { get; set; } = "";
        public string Target { get; set; } = "";
        public string Command { get; set; } = "";
        public string Direction { get; set; } = "down";
        public bool Submit { get; set; }
        public double? X { get; set; }
        public double? Y { get; set; }
        public double? X2 { get; set; }
        public double? Y2 { get; set; }
    }

    public sealed class GeminiStepResponse
    {
        public List<string> Plan { get; set; } = new();
        public string SaveNote { get; set; } = "";
        public List<string> Entities { get; set; } = new();
        public string Thought { get; set; } = "";
        public List<AgentAction> Actions { get; set; } = new();
        public bool Done { get; set; }
        public bool Fail { get; set; }
        public string Summary { get; set; } = "";
        public string UsedModel { get; set; } = "";
    }

    public sealed class ToolExecutionResult
    {
        public bool Success { get; set; }
        public string Log { get; set; } = "";
        public int DelayAfterMs { get; set; } = 900;
        public bool NeedsFollowUpClick { get; set; }
        public bool ForceVisionNext { get; set; }
    }
}
