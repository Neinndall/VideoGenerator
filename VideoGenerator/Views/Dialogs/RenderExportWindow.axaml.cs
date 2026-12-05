#nullable enable
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VideoGenerator.Models;
using VideoGenerator.Services;
using VideoGenerator.Utils;
using VideoGenerator.Views.Models;

namespace VideoGenerator.Views.Dialogs;

public partial class RenderExportWindow : Window
{
    private readonly VideoTimelineProject _project = null!;
    private readonly VideoTimelineRenderService _renderer = null!;
    private readonly RenderPresetManager _presetManager = null!;
    private readonly LogService _logger = null!;
    private readonly ProgressService _progress = null!;
    private readonly TaskCancellationService _cancellation = null!;

    private List<TimelineExportPreset> _allPresets = new();
    private TimelineExportPreset? _selectedPreset;
    private string _activeFilter = "ALL";
    private bool _loadingPreset;
    private bool _isRendering;
    private CancellationTokenSource? _activeRenderCts;
    private string? _renderedFilePath;

    public RenderExportWindow()
    {
        InitializeComponent();
    }

    public RenderExportWindow(
        VideoTimelineProject project,
        VideoTimelineRenderService renderer,
        RenderPresetManager presetManager,
        LogService logger,
        ProgressService progress,
        TaskCancellationService cancellation)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _presetManager = presetManager ?? throw new ArgumentNullException(nameof(presetManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _progress = progress ?? throw new ArgumentNullException(nameof(progress));
        _cancellation = cancellation ?? throw new ArgumentNullException(nameof(cancellation));

        _loadingPreset = true;
        InitializeComponent();
        InitializeStandardResolutions();
        LoadProjectSummary();
        InitializeDefaultDestination();
        _loadingPreset = false;

        Opened += async (_, _) => await ReloadPresetsAsync();
    }

    private void LoadProjectSummary()
    {
        double totalSeconds = _project.Clips.Sum(c => c.DurationSeconds);
        var ts = TimeSpan.FromSeconds(Math.Max(0, totalSeconds));
        string dur = ts.TotalHours >= 1
            ? ts.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
            : ts.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
        ProjectSummaryText.Text = $"{_project.Name} · {_project.Clips.Count} clip(s) · {dur} total";
    }

    private void InitializeDefaultDestination()
    {
        string baseDir = Directory.Exists(AppConfig.OutputVideosDir)
            ? AppConfig.OutputVideosDir
            : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

        string safeName = string.Join("_", _project.Name.Split(Path.GetInvalidFileNameChars()));
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "Montage";

        string suggested = Path.Combine(baseDir, $"{safeName}.mp4");
        int suffix = 2;
        while (File.Exists(suggested))
            suggested = Path.Combine(baseDir, $"{safeName} ({suffix++}).mp4");
        DestinationPathBox.Text = suggested;
    }

    private void InitializeStandardResolutions()
    {
        StandardResComboBox.Items.Clear();
        StandardResComboBox.Items.Add(new ComboBoxItem { Content = "1080p Full HD (1920 × 1080 · 16:9)", Tag = (1920, 1080) });
        StandardResComboBox.Items.Add(new ComboBoxItem { Content = "720p HD (1280 × 720 · 16:9)", Tag = (1280, 720) });
        StandardResComboBox.Items.Add(new ComboBoxItem { Content = "TikTok / Shorts / Reels (1080 × 1920 · 9:16)", Tag = (1080, 1920) });
        StandardResComboBox.Items.Add(new ComboBoxItem { Content = "1440p 2K QHD (2560 × 1440 · 16:9)", Tag = (2560, 1440) });
        StandardResComboBox.Items.Add(new ComboBoxItem { Content = "4K Ultra HD (3840 × 2160 · 16:9)", Tag = (3840, 2160) });
        StandardResComboBox.Items.Add(new ComboBoxItem { Content = "Square (1080 × 1080 · 1:1)", Tag = (1080, 1080) });
        StandardResComboBox.Items.Add(new ComboBoxItem { Content = "Custom Resolution...", Tag = null });
    }

    private async Task ReloadPresetsAsync(string? selectPresetName = null)
    {
        await _presetManager.InitializeAsync();
        _allPresets = _presetManager.GetAllPresets().ToList();
        ApplyFilterAndSearch(selectPresetName);
    }

    private void FilterTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        _activeFilter = tag;
        foreach (var b in new[] { FilterAllBtn, FilterBuiltInBtn, FilterCustomBtn })
        {
            if (ReferenceEquals(b, btn)) b.Classes.Add("active");
            else b.Classes.Remove("active");
        }
        ApplyFilterAndSearch();
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_loadingPreset) ApplyFilterAndSearch();
    }

    private void ApplyFilterAndSearch(string? selectPresetName = null)
    {
        string query = SearchBox.Text?.Trim() ?? string.Empty;
        var filtered = _allPresets.Where(p =>
        {
            if (_activeFilter == "BUILTIN" && !p.IsBuiltIn) return false;
            if (_activeFilter == "CUSTOM" && p.IsBuiltIn) return false;
            if (!string.IsNullOrWhiteSpace(query))
            {
                return p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       p.Description.Contains(query, StringComparison.OrdinalIgnoreCase);
            }
            return true;
        }).ToList();

        PresetsListBox.ItemsSource = filtered;

        if (!string.IsNullOrEmpty(selectPresetName))
        {
            var match = filtered.FirstOrDefault(p => string.Equals(p.Name, selectPresetName, StringComparison.OrdinalIgnoreCase));
            if (match != null) { PresetsListBox.SelectedItem = match; return; }
        }
        if (filtered.Count > 0) PresetsListBox.SelectedIndex = 0;
    }

    private void PresetsListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingPreset || PresetsListBox.SelectedItem is not TimelineExportPreset preset) return;
        _selectedPreset = preset;
        PopulateCustomizer(preset);
    }

    private void PopulateCustomizer(TimelineExportPreset preset)
    {
        _loadingPreset = true;
        try
        {
            PresetNameBox.Text = preset.Name;
            PresetDescBox.Text = preset.Description;
            WidthBox.Text = preset.Width.ToString();
            HeightBox.Text = preset.Height.ToString();

            bool matched = false;
            for (int i = 0; i < StandardResComboBox.Items.Count - 1; i++)
            {
                if (StandardResComboBox.Items[i] is ComboBoxItem item && item.Tag is ValueTuple<int, int> dim &&
                    dim.Item1 == preset.Width && dim.Item2 == preset.Height)
                {
                    StandardResComboBox.SelectedIndex = i;
                    matched = true;
                    break;
                }
            }
            if (!matched) StandardResComboBox.SelectedIndex = StandardResComboBox.Items.Count - 1;

            FpsComboBox.SelectedIndex = preset.Fps switch { 24 => 0, 25 => 1, 60 => 3, _ => 2 };
            EncoderComboBox.SelectedIndex = string.Equals(preset.Encoder, "h264_nvenc", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

            CrfSlider.Value = Math.Clamp(preset.Crf, CrfSlider.Minimum, CrfSlider.Maximum);
            UpdateCrfDisplay((int)Math.Round(CrfSlider.Value));

            AudioBitrateComboBox.SelectedIndex = preset.AudioBitrate switch { "128k" => 0, "256k" => 2, "320k" => 3, _ => 1 };
            AudioSampleRateComboBox.SelectedIndex = preset.AudioSampleRate == 44100 ? 1 : 0;

            TemplateBadgeText.Text = preset.IsBuiltIn ? "BUILT-IN TEMPLATE" : "CUSTOM TEMPLATE";
            TemplateBadgeText.Foreground = new SolidColorBrush(Color.Parse(preset.IsBuiltIn ? "#64748B" : "#38BDF8"));
            DeletePresetButton.IsEnabled = !preset.IsBuiltIn;
            SaveTemplateButton.Content = preset.IsBuiltIn ? "Clone & Save as Custom" : "Save Template Changes";
            UpdateEstimatedSize();
        }
        finally
        {
            _loadingPreset = false;
        }
    }

    private void StandardResComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingPreset) return;
        if (StandardResComboBox.SelectedItem is ComboBoxItem item && item.Tag is ValueTuple<int, int> dim)
        {
            WidthBox.Text = dim.Item1.ToString();
            HeightBox.Text = dim.Item2.ToString();
            UpdateEstimatedSize();
        }
    }

    private void CrfSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loadingPreset) return;
        UpdateCrfDisplay((int)Math.Round(e.NewValue));
        UpdateEstimatedSize();
    }

    private void CustomText_Changed(object? sender, TextChangedEventArgs e)
    {
        if (!_loadingPreset) UpdateEstimatedSize();
    }

    private void CustomCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_loadingPreset) UpdateEstimatedSize();
    }

    private void UpdateCrfDisplay(int crf)
    {
        string desc = crf switch
        {
            <= 17 => "Ultra High Quality (Visually Lossless)",
            <= 20 => "High Quality (Recommended)",
            <= 23 => "Balanced (Standard)",
            <= 26 => "Medium (Smaller File)",
            _ => "Low Bitrate (Maximum Compression)"
        };
        CrfValueText.Text = $"CRF {crf} · {desc}";
    }

    private void UpdateEstimatedSize()
    {
        double totalSeconds = _project.Clips.Sum(c => c.DurationSeconds);
        if (totalSeconds <= 0)
        {
            EstimatedSizeText.Text = "Estimated size: ~0 MB";
            return;
        }

        int crf = (int)Math.Round(CrfSlider.Value);
        int width = int.TryParse(WidthBox.Text, out int w) ? w : 1920;
        int height = int.TryParse(HeightBox.Text, out int h) ? h : 1080;
        double baseMbps = crf switch { <= 17 => 16.0, <= 19 => 11.0, <= 21 => 8.0, <= 24 => 5.0, <= 27 => 3.2, _ => 2.0 };
        double resRatio = Math.Clamp((double)((long)width * height) / (1920.0 * 1080.0), 0.35, 4.0);
        double videoMbps = baseMbps * Math.Sqrt(resRatio);
        double estMb = ((videoMbps + 0.192) * 1_000_000.0 / 8.0) * totalSeconds / (1024.0 * 1024.0);
        EstimatedSizeText.Text = estMb >= 1024
            ? $"Estimated size: ~{estMb / 1024.0:F1} GB ({videoMbps:F1} Mbps)"
            : $"Estimated size: ~{estMb:F0} MB ({videoMbps:F1} Mbps)";
    }

    private TimelineExportPreset BuildCurrentPresetFromUi(bool forceCustom = false)
    {
        string name = PresetNameBox.Text?.Trim() ?? "Custom Template";
        string desc = PresetDescBox.Text?.Trim() ?? string.Empty;
        int width = int.TryParse(WidthBox.Text, out int w) ? w : 1920;
        int height = int.TryParse(HeightBox.Text, out int h) ? h : 1080;
        if (width % 2 != 0) width++;
        if (height % 2 != 0) height++;

        int fps = FpsComboBox.SelectedIndex switch { 0 => 24, 1 => 25, 3 => 60, _ => 30 };
        string encoder = (EncoderComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "libx264";
        int crf = (int)Math.Round(CrfSlider.Value);
        string audioBitrate = (AudioBitrateComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "192k";
        int sampleRate = int.TryParse((AudioSampleRateComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int sr) ? sr : 48000;
        bool isBuiltIn = !forceCustom && (_selectedPreset?.IsBuiltIn == true);

        return new TimelineExportPreset(name, width, height, fps, crf, audioBitrate, sampleRate, encoder, _selectedPreset?.FfmpegPreset ?? "medium", isBuiltIn, desc);
    }

    private async void SaveTemplate_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var saved = await _presetManager.SavePresetAsync(BuildCurrentPresetFromUi(forceCustom: true));
            await ReloadPresetsAsync(saved.Name);
            RenderStatusText.Text = $"Template '{saved.Name}' saved.";
        }
        catch (Exception ex)
        {
            await ModernMessageBox.ShowAsync($"Could not save template: {ex.Message}", "Save Template", MessageBoxButton.OK, MessageBoxImage.Warning, owner: this);
        }
    }

    private async void SaveAsNewTemplate_Click(object? sender, RoutedEventArgs e)
    {
        string current = PresetNameBox.Text?.Trim() ?? "New Template";
        string newName = current.StartsWith("Custom ", StringComparison.OrdinalIgnoreCase) ? $"{current} (Copy)" : $"Custom {current}";
        PresetNameBox.Text = newName;
        try
        {
            var saved = await _presetManager.SavePresetAsync(BuildCurrentPresetFromUi(forceCustom: true) with { Name = newName });
            await ReloadPresetsAsync(saved.Name);
            RenderStatusText.Text = $"Created custom template '{saved.Name}'.";
        }
        catch (Exception ex)
        {
            await ModernMessageBox.ShowAsync($"Could not create template: {ex.Message}", "Save As", MessageBoxButton.OK, MessageBoxImage.Warning, owner: this);
        }
    }

    private async void NewCustomPreset_Click(object? sender, RoutedEventArgs e)
    {
        string uniqueName = $"Custom Template {_presetManager.GetCustomPresets().Count + 1}";
        var fresh = new TimelineExportPreset(uniqueName, 1920, 1080, 60, 20, "192k", 48000, "libx264", "medium", false, "Custom user render preset");
        try
        {
            var saved = await _presetManager.SavePresetAsync(fresh);
            await ReloadPresetsAsync(saved.Name);
        }
        catch (Exception ex)
        {
            await ModernMessageBox.ShowAsync($"Could not create template: {ex.Message}", "New Template", MessageBoxButton.OK, MessageBoxImage.Warning, owner: this);
        }
    }

    private async void DeletePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedPreset == null || _selectedPreset.IsBuiltIn) return;
        var res = await ModernMessageBox.ShowAsync($"Delete custom template '{_selectedPreset.Name}'?", "Delete Template", MessageBoxButton.YesNo, MessageBoxImage.Question, owner: this);
        if (res != MessageBoxResult.Yes) return;

        string name = _selectedPreset.Name;
        if (await _presetManager.DeleteCustomPresetAsync(name))
        {
            await ReloadPresetsAsync();
            RenderStatusText.Text = $"Deleted template '{name}'.";
        }
    }

    private async void BrowseDestination_Click(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Rendered Video",
            SuggestedFileName = Path.GetFileName(DestinationPathBox.Text ?? "Montage.mp4"),
            DefaultExtension = "mp4",
            FileTypeChoices = new[] { new FilePickerFileType("MP4 Video") { Patterns = new[] { "*.mp4" } } }
        });

        string? path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
            DestinationPathBox.Text = path;
    }

    private async void StartRender_Click(object? sender, RoutedEventArgs e)
    {
        if (_isRendering) return;
        if (_project.Clips.Count == 0)
        {
            await ModernMessageBox.ShowAsync("There are no clips in the timeline to render.", "Render Video", MessageBoxButton.OK, MessageBoxImage.Warning, owner: this);
            return;
        }

        string outputPath = DestinationPathBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(outputPath) || !string.Equals(Path.GetExtension(outputPath), ".mp4", StringComparison.OrdinalIgnoreCase))
        {
            await ModernMessageBox.ShowAsync("Please choose a valid destination .mp4 file path.", "Render Video", MessageBoxButton.OK, MessageBoxImage.Warning, owner: this);
            return;
        }

        try { outputPath = Path.GetFullPath(outputPath); }
        catch (Exception ex)
        {
            await ModernMessageBox.ShowAsync($"Invalid output path: {ex.Message}", "Render Video", MessageBoxButton.OK, MessageBoxImage.Warning, owner: this);
            return;
        }

        if (File.Exists(outputPath))
        {
            var overwrite = await ModernMessageBox.ShowAsync(
                $"An MP4 already exists at:\n{outputPath}\n\nReplace it after a successful render?",
                "Confirm Overwrite", MessageBoxButton.YesNo, MessageBoxImage.Warning, owner: this);
            if (overwrite != MessageBoxResult.Yes) return;
        }

        var preset = BuildCurrentPresetFromUi();
        var errors = preset.Validate();
        if (errors.Count > 0)
        {
            await ModernMessageBox.ShowAsync(string.Join(Environment.NewLine, errors), "Invalid Preset", MessageBoxButton.OK, MessageBoxImage.Warning, owner: this);
            return;
        }

        var snapshot = new VideoTimelineProject
        {
            Name = _project.Name,
            MusicPath = string.IsNullOrWhiteSpace(_project.MusicPath) ? null : _project.ResolveMediaPath(_project.MusicPath),
            MusicVolume = _project.MusicVolume,
            MuteVideo = _project.MuteVideo,
            MuteClipAudio = _project.MuteClipAudio,
            ClipAudioVolume = _project.ClipAudioVolume,
            MuteMusic = _project.MuteMusic,
            Clips = _project.Clips.Select(c => new VideoTimelineClip
            {
                SourcePath = _project.ResolveMediaPath(c.SourcePath),
                DisplayName = c.DisplayName,
                TrimStartSeconds = c.TrimStartSeconds,
                DurationSeconds = c.DurationSeconds
            }).ToList()
        };

        _isRendering = true;
        _activeRenderCts = new CancellationTokenSource();
        StartRenderButton.IsEnabled = false;
        CancelButton.Content = "Cancel Render";
        RenderProgressBar.IsVisible = true;
        RenderProgressBar.Value = 0;
        RenderStatusText.Text = "Rendering with FFmpeg...";
        OpenFolderButton.IsVisible = false;

        try
        {
            _progress.Start($"Rendering montage: {Path.GetFileName(outputPath)}", false);
            await _renderer.ExportAsync(
                snapshot,
                outputPath,
                preset,
                new Progress<double>(ratio => Dispatcher.UIThread.Post(() =>
                {
                    double pct = Math.Clamp(ratio * 100.0, 0, 100);
                    RenderProgressBar.Value = pct;
                    RenderStatusText.Text = $"Rendering: {pct:0}%";
                    _progress.Report(pct, $"Rendering montage ({pct:0}%)");
                })),
                _activeRenderCts.Token);

            _renderedFilePath = outputPath;
            RenderProgressBar.Value = 100;
            RenderStatusText.Text = $"Render complete: {Path.GetFileName(outputPath)}";
            OpenFolderButton.IsVisible = true;
            _logger.LogInfo($"Montage rendered successfully: {outputPath}");
        }
        catch (OperationCanceledException)
        {
            RenderStatusText.Text = "Render canceled by user.";
            _logger.LogWarn("Montage render canceled.");
        }
        catch (Exception ex)
        {
            RenderStatusText.Text = $"Render failed: {ex.Message}";
            _logger.LogError("Montage render failed", ex);
            await ModernMessageBox.ShowAsync($"Render failed:\n{ex.Message}", "Render Error", MessageBoxButton.OK, MessageBoxImage.Error, owner: this);
        }
        finally
        {
            _isRendering = false;
            _activeRenderCts?.Dispose();
            _activeRenderCts = null;
            StartRenderButton.IsEnabled = true;
            CancelButton.Content = "Close";
            await _progress.CompleteAsync();
        }
    }

    private void OpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_renderedFilePath) && File.Exists(_renderedFilePath))
        {
            Process.Start("explorer.exe", $"/select,\"{_renderedFilePath}\"");
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        if (_isRendering)
        {
            _activeRenderCts?.Cancel();
            return;
        }
        Close();
    }
}
