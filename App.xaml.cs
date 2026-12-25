using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using AuraWindows.Core;
using AuraWindows.UI;
using Forms = System.Windows.Forms;

namespace AuraWindows
{
    public partial class App : Application
    {
        private Mutex? _singleInstanceMutex;
        private Forms.NotifyIcon? _trayIcon;
        private UiaScanner? _scanner;
        private AgentEngine? _engine;
        private EffectsWindow? _effectsWindow;
        private OverlayWindow? _overlay;
        private SettingsWindow? _settingsWindow;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            bool createdNew;
            _singleInstanceMutex = new Mutex(true, "AURA_Windows11_Agent_SingleInstance", out createdNew);
            if (!createdNew)
            {
                MessageBox.Show("AURA läuft bereits im Hintergrund (Alt+A zum Öffnen oder siehe System-Tray unten rechts).", "AURA", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            _scanner = new UiaScanner();
            _effectsWindow = new EffectsWindow();
            _effectsWindow.Show();
            _effectsWindow.Visibility = Visibility.Hidden;

            _overlay = new OverlayWindow(_scanner);
            _engine = new AgentEngine(_scanner, _overlay);
            _overlay.AttachEngine(_engine, OpenSettingsWindow, _effectsWindow);
            _overlay.Show();

            InitTrayIcon();

            Task.Run(() => DeviceScanner.GetOrScanProfile());

            var cfg = AuraStorage.LoadConfig();
            bool hasAnyCli = CliBackend.DetectCliPath("agy") != null || CliBackend.DetectCliPath("gemini") != null;
            if ((cfg.BackendMode == "api" && string.IsNullOrWhiteSpace(cfg.ApiKey))
                || (cfg.BackendMode != "api" && !hasAnyCli && string.IsNullOrWhiteSpace(cfg.ApiKey)))
            {
                OpenSettingsWindow();
            }
        }

        private void InitTrayIcon()
        {
            Icon? icon = null;
            try
            {
                string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "aura.ico");
                if (File.Exists(icoPath)) icon = new Icon(icoPath);
            }
            catch { }

            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("AURA öffnen (Alt+A)", null, (_, _) => Dispatcher.Invoke(() => _overlay?.TogglePromptPill(true)));
            menu.Items.Add("Pausieren / Zwischenruf", null, (_, _) => Dispatcher.Invoke(() =>
            {
                if (_engine?.IsRunning == true)
                {
                    if (_engine.IsPaused) _engine.Resume();
                    else _engine.Pause();
                }
            }));
            menu.Items.Add("Agent stoppen (Strg+Alt+S)", null, (_, _) => Dispatcher.Invoke(() => _engine?.Stop()));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Einstellungen & Debug-Konsole", null, (_, _) => Dispatcher.Invoke(OpenSettingsWindow));
            menu.Items.Add("Orb dauerhaft ein-/ausblenden", null, (_, _) => Dispatcher.Invoke(() => _overlay?.ToggleAlwaysShowOrb()));
            menu.Items.Add("Beenden", null, (_, _) => Dispatcher.Invoke(ExitApp));

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = icon ?? SystemIcons.Application,
                Text = "AURA Windows 11 Agent (Alt+A)",
                Visible = true,
                ContextMenuStrip = menu
            };
            _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(OpenSettingsWindow);
        }

        public void OpenSettingsWindow()
        {
            if (_settingsWindow == null || !_settingsWindow.IsLoaded)
            {
                _settingsWindow = new SettingsWindow(
                    onConfigSaved: () => _overlay?.ApplyConfig(),
                    onOpenPrompt: () => _overlay?.TogglePromptPill(true));
                _settingsWindow.Show();
            }
            else
            {
                if (_settingsWindow.WindowState == WindowState.Minimized)
                    _settingsWindow.WindowState = WindowState.Normal;
                _settingsWindow.Activate();
            }
        }

        private void ExitApp()
        {
            try { _engine?.Stop(silent: true); } catch { }
            try { CliBackend.ShutdownPersistentSession(); } catch { }
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
            }
            catch { }
            try { _settingsWindow?.Close(); } catch { }
            try { _overlay?.Close(); } catch { }
            try { _effectsWindow?.Close(); } catch { }
            try { _singleInstanceMutex?.ReleaseMutex(); _singleInstanceMutex?.Dispose(); } catch { }
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { CliBackend.ShutdownPersistentSession(); } catch { }
            try { _trayIcon?.Dispose(); } catch { }
            base.OnExit(e);
        }
    }
}
