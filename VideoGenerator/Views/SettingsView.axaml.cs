using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VideoGenerator.Services;
using VideoGenerator.Views.Dialogs;

namespace VideoGenerator.Views
{
    public partial class SettingsView : UserControl
    {
        private readonly LeagueWadAssetSource _activeSource;
        private long _inspectionGeneration;

        public AppSettings Settings => AppSettings.Instance;
        public List<double> SilenceOptions { get; } = new() { 0.0, 0.5, 1.0, 1.5, 2.0, 2.5, 3.0, 4.0, 5.0 };
        public List<string> LanguageOptions { get; } = new();
        public List<string> WhisperModelOptions { get; } = new() { "tiny", "base", "small", "medium" };
        public int MaxCpuThreads => Environment.ProcessorCount;

        private readonly (string Label, string Code)[] _whisperLanguages =
        {
            ("Auto-Detect", "auto"),
            ("English", "en"),
            ("Spanish (Español)", "es"),
            ("Turkish (Türkçe)", "tr"),
            ("French (Français)", "fr"),
            ("German (Deutsch)", "de"),
            ("Portuguese (Português)", "pt"),
            ("Italian (Italiano)", "it"),
            ("Russian (Русский)", "ru"),
            ("Japanese (日本語)", "ja"),
            ("Korean (한국어)", "ko"),
            ("Chinese (中文)", "zh")
        };

        public SettingsView(TranslationService translationService, LeagueWadAssetSource gameAssets)
        {
            _activeSource = gameAssets;

            LanguageOptions.Add("EN");
            try
            {
                var raw = translationService.GetRawJson();
                var data = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(raw);
                if (data != null)
                {
                    foreach (var lang in data.Keys)
                    {
                        if (!lang.Equals("ALL", StringComparison.OrdinalIgnoreCase) &&
                            !LanguageOptions.Contains(lang, StringComparer.OrdinalIgnoreCase))
                        {
                            LanguageOptions.Add(lang);
                        }
                    }
                }
            }
            catch { }

            InitializeComponent();
            DataContext = this;

            foreach (var item in _whisperLanguages)
            {
                WhisperLangComboBox.Items.Add(new ComboBoxItem { Content = item.Label, Tag = item.Code });
            }
            SelectWhisperLanguage(Settings.WhisperLanguage);

            if (_activeSource != null && !_activeSource.IsAvailable &&
                !string.IsNullOrWhiteSpace(Settings.LeagueGameDirectory) &&
                Directory.Exists(Settings.LeagueGameDirectory))
            {
                _activeSource.UpdateGameDirectory(Settings.LeagueGameDirectory);
                var refresh = App.ServiceProvider?.GetService<LocalGameDataRefreshService>();
                if (refresh != null) _ = refresh.RefreshAsync(force: true);
            }

            ShowCurrentInstallation();
            _ = VerifyLoadedInstallationAsync();
        }

        private void SelectWhisperLanguage(string code)
        {
            for (int i = 0; i < WhisperLangComboBox.Items.Count; i++)
            {
                if (WhisperLangComboBox.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), code, StringComparison.OrdinalIgnoreCase))
                {
                    WhisperLangComboBox.SelectedIndex = i;
                    return;
                }
            }
            WhisperLangComboBox.SelectedIndex = 0;
        }

        private void WhisperLangComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (WhisperLangComboBox.SelectedItem is ComboBoxItem item && item.Tag is string code)
            {
                Settings.WhisperLanguage = code;
            }
        }

        private static bool IsSameInstallation(string current, string configured)
        {
            if (string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(configured)) return false;
            string a = LeagueGameInstallationLocator.FindInstallationRoot(current);
            string b = LeagueGameInstallationLocator.FindInstallationRoot(configured);
            return a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private void ShowCurrentInstallation()
        {
            string active = _activeSource?.GameDirectory;
            string configured = Settings.LeagueGameDirectory;
            bool hasActive = _activeSource?.IsAvailable == true;
            GameArchiveCountText.Text = hasActive ? "…" : "—";
            PluginArchiveCountText.Text = hasActive ? "…" : "—";

            if (hasActive)
            {
                ActiveGameDirectoryText.Text = $"Currently loaded: {active} · {_activeSource.WadFiles.Count} WAD archives";
                SetStatus("Local archives active", $"Loaded {_activeSource.WadFiles.Count} WAD archives.", "#34D399");
            }
            else
            {
                ActiveGameDirectoryText.Text = "Currently loaded: no WAD archives";
                SetStatus("Game installation not connected",
                    "Choose your League of Legends folder to enable local icon and splash extraction.", "#F59E0B");
            }
        }

        private async Task VerifyLoadedInstallationAsync()
        {
            string selected = _activeSource?.GameDirectory;
            if (string.IsNullOrWhiteSpace(selected)) return;

            long generation = Interlocked.Increment(ref _inspectionGeneration);
            try
            {
                var scan = await LeagueGameInstallationLocator.InspectAsync(selected);
                if (generation != Interlocked.Read(ref _inspectionGeneration)) return;

                GameArchiveCountText.Text = scan.GameWadCount.ToString();
                PluginArchiveCountText.Text = scan.PluginWadCount.ToString();

                if (!scan.IsValid || !IsSameInstallation(scan.Root, selected))
                    SetStatus("Installation needs attention", "Selected folder is incomplete. Browse to the League installation root.", "#F59E0B");
                else
                    SetStatus("Local archives active", $"Found {scan.GameWadCount} Game and {scan.PluginWadCount} Plugins archives.", "#34D399");
            }
            catch
            {
                if (generation == Interlocked.Read(ref _inspectionGeneration))
                    SetStatus("Unable to verify installation", "Check access to the selected game directory.", "#F59E0B");
            }
        }

        private async void SelectMediaDirectory_Click(object sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null) return;
            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select Voice-over Source Directory",
                AllowMultiple = false
            });
            string path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                Settings.MediaSourceDirectory = path;
                Settings.SaveSettings();
            }
        }

        private async void SelectLeagueGameDirectory_Click(object sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null) return;
            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select League of Legends Installation",
                AllowMultiple = false
            });
            string path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return;

            Interlocked.Increment(ref _inspectionGeneration);
            var btn = sender as Button;
            if (btn != null) btn.IsEnabled = false;
            SetStatus("Checking WAD archives", "Checking Game and Plugins for local Riot assets…", "#38BDF8");

            try
            {
                var result = await LeagueGameInstallationLocator.InspectAsync(path);
                if (!result.IsValid)
                {
                    ShowCurrentInstallation();
                    await ModernMessageBox.ShowAsync(
                        "Select the League of Legends installation folder containing Game and Plugins.",
                        "Incomplete Game Installation", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                Settings.LeagueGameDirectory = result.Root;
                Settings.SaveSettings();

                SetStatus("Activating WAD archives", $"Activating {result.GameWadCount} Game and {result.PluginWadCount} Plugins archives…", "#38BDF8");
                _activeSource?.UpdateGameDirectory(result.Root);

                var refresh = App.ServiceProvider?.GetService<LocalGameDataRefreshService>();
                if (refresh != null) await refresh.RefreshAsync(force: true);

                ShowCurrentInstallation();
                GameArchiveCountText.Text = result.GameWadCount.ToString();
                PluginArchiveCountText.Text = result.PluginWadCount.ToString();
                SetStatus("Local archives active",
                    $"Found {result.GameWadCount} Game and {result.PluginWadCount} Plugins archives. Ready for use.", "#34D399");
            }
            catch
            {
                ShowCurrentInstallation();
                await ModernMessageBox.ShowAsync("Cannot inspect the selected folder.", "Game Folder Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                if (btn != null) btn.IsEnabled = true;
            }
        }

        private void SetStatus(string title, string message, string hexColor)
        {
            GameStatusTitle.Text = title;
            GameStatusTitle.Foreground = new SolidColorBrush(Color.Parse(hexColor));
            GameStatusDescription.Text = message;
        }
    }
}
