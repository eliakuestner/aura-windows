using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using AuraWindows.Core;
using AuraWindows.Models;

namespace AuraWindows.UI
{
    public partial class SettingsWindow : Window
    {
        private readonly Action _onConfigSaved;
        private readonly Action _onOpenPrompt;

        public SettingsWindow(Action onConfigSaved, Action onOpenPrompt)
        {
            InitializeComponent();
            _onConfigSaved = onConfigSaved;
            _onOpenPrompt = onOpenPrompt;
            AuraStorage.OnDebugReportsChanged += HandleDebugReportsChanged;
            AuraStorage.OnConfigChanged += HandleConfigChanged;
            CfgCliModel.TextChanged += (_, _) => CfgCliModelPlaceholder.Visibility = string.IsNullOrEmpty(CfgCliModel.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            NativeMethods.EnableDarkTitleBar(new WindowInteropHelper(this).Handle);
            LoadUiFromConfig();
            RefreshDebugReports();
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            AuraStorage.OnDebugReportsChanged -= HandleDebugReportsChanged;
            AuraStorage.OnConfigChanged -= HandleConfigChanged;
        }

        private void HandleDebugReportsChanged()
        {
            Dispatcher.BeginInvoke(RefreshDebugReports);
        }

        private void HandleConfigChanged()
        {
            Dispatcher.BeginInvoke(() =>
            {
                var cfg = AuraStorage.LoadConfig();
                if (!CfgKnowledge.IsFocused) CfgKnowledge.Text = cfg.UserKnowledge;
            });
        }

        private void LoadUiFromConfig()
        {
            var cfg = AuraStorage.LoadConfig();
            CfgBackendMode.SelectedIndex = (cfg.BackendMode ?? "agy").Trim().ToLowerInvariant() switch
            {
                "gemini" => 1,
                "api" => 2,
                _ => 0
            };
            CfgCliModel.Text = cfg.CliModel ?? "";
            CfgCliModelPlaceholder.Visibility = string.IsNullOrEmpty(CfgCliModel.Text) ? Visibility.Visible : Visibility.Collapsed;
            CfgCliAutoApprove.IsChecked = cfg.CliAutoApprove;
            CfgFallbackApi.IsChecked = cfg.FallbackToApi;
            CfgApiKey.Password = cfg.ApiKey;
            CfgMaxRounds.Text = cfg.MaxRounds.ToString();
            CfgKnowledge.Text = cfg.UserKnowledge;
            CfgAutoRoute.IsChecked = cfg.AutoRouting;
            CfgVision.IsChecked = cfg.VisionEnabled;
            CfgSafety.IsChecked = cfg.SafetyGuard;
            CfgScreenEffects.IsChecked = cfg.ScreenEffectsEnabled;
            CfgTts.IsChecked = cfg.TtsEnabled;
            CfgAlwaysShowOrb.IsChecked = cfg.AlwaysShowOrb;

            CfgModel.SelectedIndex = cfg.Model switch
            {
                "gemini-3.8-flash" => 1,
                "gemma-4-26b-a4b-it" => 2,
                "gemma-4-31b-it" => 3,
                "gemini-3.5-flash-lite" => 4,
                "gemini-4-hydrogen" => 5,
                _ => 0
            };

            Task.Run(() =>
            {
                string summary = CliBackend.GetCliAvailabilitySummary();
                Dispatcher.BeginInvoke(() => TxtCliStatus.Text = summary);
            });

            RefreshStats();
        }

        private void RefreshStats()
        {
            var q = AuraStorage.GetQuotaState();
            int f31 = q.Counts.TryGetValue("gemini-3.1-flash-lite", out int a) ? a : 0;
            int f38 = q.Counts.TryGetValue("gemini-3.8-flash", out int b) ? b : 0;
            int g4 = (q.Counts.TryGetValue("gemma-4-26b-a4b-it", out int g1) ? g1 : 0) + (q.Counts.TryGetValue("gemma-4-31b-it", out int g2) ? g2 : 0);
            int f35 = q.Counts.TryGetValue("gemini-3.5-flash-lite", out int d) ? d : 0;
            int h4 = q.Counts.TryGetValue("gemini-4-hydrogen", out int c) ? c : 0;
            int mem = AuraStorage.GetSessionMemory().Count;
            TxtQuotaInfo.Text = $"Heute: 3.1L {f31}/500 · 3.8F {f38}/250 · Gemma4 {g4} · 3.5L {f35}/500 · H4 {h4}/20 · Mem: {mem}";

            var dev = DeviceScanner.GetOrScanProfile();
            TxtDeviceSummary.Text = $"PC: {dev.MachineName} · {dev.Apps.Count} installierte Apps indexiert (Stand: {dev.ScannedAt})";
        }

        private AuraConfig ReadUiConfig()
        {
            var existing = AuraStorage.LoadConfig();
            string selectedBackend = (CfgBackendMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "agy";
            string selectedModel = (CfgModel.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "gemini-3.1-flash-lite";
            int maxRounds = int.TryParse(CfgMaxRounds.Text.Trim(), out int mr) ? Math.Clamp(mr, 4, 30) : 15;

            existing.BackendMode = selectedBackend;
            existing.CliModel = CfgCliModel.Text.Trim();
            existing.CliAutoApprove = CfgCliAutoApprove.IsChecked == true;
            existing.FallbackToApi = CfgFallbackApi.IsChecked == true;
            existing.ApiKey = CfgApiKey.Password.Trim();
            existing.Model = selectedModel;
            existing.MaxRounds = maxRounds;
            existing.UserKnowledge = CfgKnowledge.Text.Trim();
            existing.AutoRouting = CfgAutoRoute.IsChecked == true;
            existing.VisionEnabled = CfgVision.IsChecked == true;
            existing.SafetyGuard = CfgSafety.IsChecked == true;
            existing.ScreenEffectsEnabled = CfgScreenEffects.IsChecked == true;
            existing.TtsEnabled = CfgTts.IsChecked == true;
            existing.AlwaysShowOrb = CfgAlwaysShowOrb.IsChecked == true;
            return existing;
        }

        private void TabBtnSettings_Click(object sender, RoutedEventArgs e)
        {
            PaneSettings.Visibility = Visibility.Visible;
            PaneDebug.Visibility = Visibility.Collapsed;
            TabBtnSettings.Background = new SolidColorBrush(Color.FromRgb(39, 39, 48));
            TabBtnSettings.Foreground = Brushes.White;
            TabBtnDebug.Background = Brushes.Transparent;
            TabBtnDebug.Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170));
            RefreshStats();
        }

        private void TabBtnDebug_Click(object sender, RoutedEventArgs e)
        {
            PaneSettings.Visibility = Visibility.Collapsed;
            PaneDebug.Visibility = Visibility.Visible;
            TabBtnDebug.Background = new SolidColorBrush(Color.FromRgb(39, 39, 48));
            TabBtnDebug.Foreground = Brushes.White;
            TabBtnSettings.Background = Brushes.Transparent;
            TabBtnSettings.Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170));
            RefreshDebugReports();
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var cfg = ReadUiConfig();
            AuraStorage.SaveConfig(cfg);
            CliBackend.ShutdownPersistentSession();
            _onConfigSaved();
            TxtStatus.Text = "✓ Gespeichert.";
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183));
        }

        private async void BtnTest_Click(object sender, RoutedEventArgs e)
        {
            var cfg = ReadUiConfig();
            TxtStatus.Text = "Teste Verbindung…";
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170));
            var (ok, msg) = await GeminiClient.TestConnectionAsync(cfg);
            TxtStatus.Text = ok ? $"✓ {msg}" : $"✕ {msg}";
            TxtStatus.Foreground = ok
                ? new SolidColorBrush(Color.FromRgb(110, 231, 183))
                : new SolidColorBrush(Color.FromRgb(252, 165, 165));
        }

        private async void BtnRescan_Click(object sender, RoutedEventArgs e)
        {
            TxtDeviceSummary.Text = "Scanne installierte Windows-Apps…";
            var dev = await Task.Run(() => DeviceScanner.ScanDevice());
            TxtDeviceSummary.Text = $"✓ {dev.Apps.Count} installierte Apps neu indexiert ({dev.ScannedAt})";
        }

        private void BtnClearMem_Click(object sender, RoutedEventArgs e)
        {
            AuraStorage.ClearSessionMemory();
            RefreshStats();
            TxtStatus.Text = "✓ Session-Memory geleert.";
        }

        private void BtnOpenPrompt_Click(object sender, RoutedEventArgs e) => _onOpenPrompt();

        private void BtnDebugRefresh_Click(object sender, RoutedEventArgs e) => RefreshDebugReports();

        private void BtnDebugClear_Click(object sender, RoutedEventArgs e)
        {
            AuraStorage.ClearDebugReports();
            RefreshDebugReports();
        }

        private void RefreshDebugReports()
        {
            List<DebugReport> reports = AuraStorage.GetDebugReports();
            TabBtnDebug.Content = $"Debug-Konsole ({reports.Count})";
            DebugListPanel.Children.Clear();

            if (reports.Count == 0)
            {
                DebugListPanel.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(23, 23, 27)),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(18),
                    Child = new TextBlock
                    {
                        Text = "Noch keine Debug-Berichte gespeichert.\nDrücke Alt+A, um AURA vom oberen Bildschirmrand hervorzuholen.",
                        Foreground = new SolidColorBrush(Color.FromRgb(113, 113, 122)),
                        TextAlignment = TextAlignment.Center,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
                return;
            }

            for (int i = 0; i < reports.Count; i++)
            {
                var r = reports[i];
                var badgeColor = r.Status.Contains("Erledigt", StringComparison.OrdinalIgnoreCase)
                    ? Color.FromRgb(110, 231, 183)
                    : r.Status.Contains("Fehler", StringComparison.OrdinalIgnoreCase)
                        ? Color.FromRgb(252, 165, 165)
                        : Color.FromRgb(253, 224, 71);

                var logBox = new TextBox
                {
                    Text = string.Join("\n", r.Entries),
                    IsReadOnly = true,
                    Background = new SolidColorBrush(Color.FromRgb(14, 14, 17)),
                    Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170)),
                    BorderThickness = new Thickness(0),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Padding = new Thickness(8),
                    MaxHeight = 200,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                };

                var copyBtn = new Button
                {
                    Content = "Bericht kopieren",
                    Height = 30,
                    Background = new SolidColorBrush(Color.FromRgb(34, 34, 42)),
                    Foreground = new SolidColorBrush(Color.FromRgb(228, 228, 231)),
                    BorderThickness = new Thickness(0),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                copyBtn.Click += (_, _) =>
                {
                    try { Clipboard.SetText(AuraStorage.FormatReportAsText(r)); } catch { }
                    copyBtn.Content = "✓ Kopiert";
                };

                var exportBtn = new Button
                {
                    Content = "Exportieren (.txt)",
                    Height = 30,
                    Background = new SolidColorBrush(Color.FromRgb(34, 34, 42)),
                    Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                    BorderThickness = new Thickness(0),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                exportBtn.Click += (_, _) =>
                {
                    var dlg = new Microsoft.Win32.SaveFileDialog
                    {
                        Title = "AURA Debug-Bericht exportieren",
                        Filter = "Textdatei (*.txt)|*.txt",
                        FileName = $"aura-debug-{r.Id}.txt"
                    };
                    if (dlg.ShowDialog(this) == true)
                    {
                        try
                        {
                            File.WriteAllText(dlg.FileName, AuraStorage.FormatReportAsText(r), Encoding.UTF8);
                            exportBtn.Content = "✓ Gespeichert";
                        }
                        catch { }
                    }
                };

                var btnGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(copyBtn, 0);
                Grid.SetColumn(exportBtn, 2);
                btnGrid.Children.Add(copyBtn);
                btnGrid.Children.Add(exportBtn);

                var contentStack = new StackPanel();
                if (!string.IsNullOrWhiteSpace(r.Summary))
                {
                    contentStack.Children.Add(new TextBlock
                    {
                        Text = $"Ergebnis: {r.Summary}",
                        Foreground = new SolidColorBrush(Color.FromRgb(228, 228, 231)),
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 8)
                    });
                }
                contentStack.Children.Add(logBox);
                contentStack.Children.Add(btnGrid);

                var headerGrid = new Grid { Width = 430 };
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var titleStack = new StackPanel();
                titleStack.Children.Add(new TextBlock { Text = r.Title, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                titleStack.Children.Add(new TextBlock { Text = $"{r.StartedAt} · {r.Entries.Count} Einträge", Foreground = new SolidColorBrush(Color.FromRgb(113, 113, 122)), FontSize = 10.5 });
                Grid.SetColumn(titleStack, 0);

                var statusBadge = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(36, badgeColor.R, badgeColor.G, badgeColor.B)),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8, 2, 8, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                    Child = new TextBlock { Text = r.Status, Foreground = new SolidColorBrush(badgeColor), FontSize = 11, FontWeight = FontWeights.SemiBold }
                };
                Grid.SetColumn(statusBadge, 1);

                headerGrid.Children.Add(titleStack);
                headerGrid.Children.Add(statusBadge);

                var expander = new Expander
                {
                    Header = headerGrid,
                    Content = contentStack,
                    IsExpanded = (i == 0),
                    Foreground = Brushes.White
                };

                DebugListPanel.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(23, 23, 27)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(38, 38, 46)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = expander
                });
            }
        }
    }
}
