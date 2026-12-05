#nullable enable
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FFMpegCore;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VideoGenerator.Services;
using VideoGenerator.Views.Dialogs;
using VideoGenerator.Views.Models;

namespace VideoGenerator.Views;

public partial class RenderVideoView : UserControl
{
    private static readonly HashSet<string> SupportedVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mov", ".mkv", ".avi"
    };

    private static readonly HashSet<string> AudioOnlyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ogg", ".wav", ".mp3", ".m4a", ".flac", ".aac", ".wma"
    };

    private readonly VideoService _videoService;
    private readonly VideoTimelineRenderService _renderer;
    private readonly LogService _logger;
    private readonly ProgressService _progress;
    private readonly TaskCancellationService _cancellation;
    private readonly RenderPresetManager _presetManager;
    private readonly TimelineWaveformService _waveformService;
    private readonly VideoPreviewPlayer _player;
    private readonly SemaphoreSlim _waveformGate = new(2, 2);

    private VideoTimelineProject _project = new() { Name = "Untitled montage" };
    private string? _projectPath;
    private bool _dirty;
    private bool _loopPlayback;
    private bool _syncingMixer;
    private int _activeClipIndex = -1;
    private long _previewRequestId;

    private readonly List<MediaEntry> _allLibraryEntries = new();
    public ObservableCollection<MediaEntry> Library { get; } = new();
    public ObservableCollection<TimelineEntry> TimelineItems { get; } = new();

    public static bool IsAudioOnlyPath(string path) =>
        !string.IsNullOrWhiteSpace(path) && AudioOnlyExtensions.Contains(Path.GetExtension(path));

    public static bool IsSupportedMediaPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = Path.GetExtension(path);
        return SupportedVideoExtensions.Contains(ext) || AudioOnlyExtensions.Contains(ext);
    }

    public sealed class MediaEntry
    {
        public string Path { get; init; } = string.Empty;
        public string Name => System.IO.Path.GetFileName(Path);
        public double DurationSeconds { get; init; }
        public string TimeDisplay => FormatTime(DurationSeconds);
        public bool HasVideo { get; init; }
        public bool HasAudio { get; init; }
        public bool IsAudioOnly => HasAudio && !HasVideo;
        public string FormatBadge => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
        public IBrush BadgeBackground => new SolidColorBrush(Color.Parse(IsAudioOnly ? "#3D1722" : "#16325C"));
        public IBrush BadgeForeground => new SolidColorBrush(Color.Parse(IsAudioOnly ? "#FCA5A5" : "#93C5FD"));
    }

    public sealed class TimelineEntry
    {
        public static double CurrentZoomFactor { get; set; } = 14d;

        public VideoTimelineClip Clip { get; init; } = null!;
        public int ClipIndex { get; init; }
        public string IndexDisplay => $"#{ClipIndex + 1}";
        public string Name => string.IsNullOrWhiteSpace(Clip.DisplayName)
            ? System.IO.Path.GetFileNameWithoutExtension(Clip.SourcePath) : Clip.DisplayName;
        public string TimeDisplay => FormatTime(Clip.DurationSeconds);
        public double PixelWidth => Math.Clamp(Clip.DurationSeconds * CurrentZoomFactor, 120d, 1800d);
        public ObservableCollection<double> WaveformPeaks { get; } = new();
        public bool HasVideo { get; init; } = true;
        public bool HasAudio { get; init; } = true;
        public bool IsAudioOnly => HasAudio && !HasVideo;
        public IBrush VideoLaneBackground => new SolidColorBrush(Color.Parse(IsAudioOnly ? "#0E131B" : "#112540"));
        public IBrush VideoLaneBorder => new SolidColorBrush(Color.Parse(IsAudioOnly ? "#1C2433" : "#1E4B7A"));
        public string VideoLaneCaption => IsAudioOnly ? "[Audio Clip · Track 2]" : $"{TimeDisplay} · Video";
        public string AudioFooterStatus => IsAudioOnly ? "Audio Clip" : "Synced";
    }

    public RenderVideoView(
        VideoService videoService,
        VideoTimelineRenderService renderer,
        LogService logger,
        ProgressService progress,
        TaskCancellationService cancellation,
        RenderPresetManager presetManager)
    {
        _videoService = videoService ?? throw new ArgumentNullException(nameof(videoService));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _progress = progress ?? throw new ArgumentNullException(nameof(progress));
        _cancellation = cancellation ?? throw new ArgumentNullException(nameof(cancellation));
        _presetManager = presetManager ?? throw new ArgumentNullException(nameof(presetManager));
        _waveformService = new TimelineWaveformService(_videoService);
        _player = new VideoPreviewPlayer(_videoService);

        InitializeComponent();
        DataContext = this;

        _player.FrameReady += bmp => ProgramMonitorImage.Source = bmp;
        _player.PositionChanged += OnPlayerPositionChanged;
        _player.PlaybackEnded += OnPlayerPlaybackEnded;

        MediaLibraryBorder.AddHandler(DragDrop.DropEvent, OnMediaDrop);
        TimelineDropBorder.AddHandler(DragDrop.DropEvent, OnTimelineDrop);
        KeyDown += RenderVideoView_KeyDown;

        SyncMixerFromProject();
        RefreshTimeline();
    }

    private void RenderVideoView_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.L && e.KeyModifiers == KeyModifiers.None)
        {
            ToggleLoop();
            e.Handled = true;
        }
        else if (e.Key == Key.Space && e.Source is not TextBox)
        {
            PlayPause_Click(null, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private async void OnMediaDrop(object? sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        if (files == null) return;
        var paths = ExpandDroppedPaths(files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p))!);
        await ImportPathsToLibraryAsync(paths, appendToTimeline: false);
    }

    private async void OnTimelineDrop(object? sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        if (files == null) return;
        var paths = ExpandDroppedPaths(files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p))!);
        await ImportPathsToLibraryAsync(paths, appendToTimeline: true);
    }

    private static List<string> ExpandDroppedPaths(IEnumerable<string> rawPaths)
    {
        var result = new List<string>();
        foreach (string p in rawPaths)
        {
            if (Directory.Exists(p))
            {
                result.AddRange(Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories)
                    .Where(IsSupportedMediaPath));
            }
            else if (File.Exists(p) && IsSupportedMediaPath(p))
            {
                result.Add(p);
            }
        }
        return result;
    }

    private async void ImportMedia_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Video or Audio Files",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Media Files")
                {
                    Patterns = new[] { "*.mp4", "*.webm", "*.mov", "*.mkv", "*.avi", "*.ogg", "*.wav", "*.mp3", "*.m4a", "*.flac", "*.aac", "*.wma" }
                }
            }
        });

        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p))!.ToList();
        await ImportPathsToLibraryAsync(paths, appendToTimeline: false);
    }

    private async Task ImportPathsToLibraryAsync(IEnumerable<string> paths, bool appendToTimeline)
    {
        await _videoService.EnsureBinariesReadyAsync();
        foreach (string path in paths)
        {
            if (!File.Exists(path) || !IsSupportedMediaPath(path)) continue;
            var existing = _allLibraryEntries.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                bool audioOnly = IsAudioOnlyPath(path);
                double duration = 5.0;
                bool hasVideo = !audioOnly;
                bool hasAudio = true;
                try
                {
                    var info = await FFProbe.AnalyseAsync(path);
                    duration = Math.Max(0.1, info.Duration.TotalSeconds);
                    hasVideo = info.VideoStreams.Count > 0 && !audioOnly;
                    hasAudio = info.AudioStreams.Count > 0 || audioOnly;
                }
                catch { }

                existing = new MediaEntry
                {
                    Path = path,
                    DurationSeconds = duration,
                    HasVideo = hasVideo,
                    HasAudio = hasAudio
                };
                _allLibraryEntries.Add(existing);
            }

            if (appendToTimeline)
                AppendEntryToTimeline(existing);
        }

        ApplyLibraryFilter();
    }

    private void LibrarySearchBox_TextChanged(object? sender, TextChangedEventArgs e) => ApplyLibraryFilter();

    private void ApplyLibraryFilter()
    {
        string q = LibrarySearchBox.Text?.Trim() ?? string.Empty;
        Library.Clear();
        foreach (var item in _allLibraryEntries.Where(x => string.IsNullOrWhiteSpace(q) || x.Name.Contains(q, StringComparison.OrdinalIgnoreCase)))
        {
            Library.Add(item);
        }
    }

    private void MediaLibraryList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (MediaLibraryList.SelectedItem is MediaEntry entry)
            AppendEntryToTimeline(entry);
    }

    private void AddLibraryItemToTimeline_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is MediaEntry entry)
            AppendEntryToTimeline(entry);
    }

    private void AppendEntryToTimeline(MediaEntry entry)
    {
        _project.Clips.Add(new VideoTimelineClip
        {
            SourcePath = entry.Path,
            DisplayName = Path.GetFileNameWithoutExtension(entry.Path),
            TrimStartSeconds = 0,
            DurationSeconds = entry.DurationSeconds
        });
        _dirty = true;
        RefreshTimeline();
        TimelineClipsList.SelectedIndex = TimelineItems.Count - 1;
    }

    private void RefreshTimeline()
    {
        TimelineItems.Clear();
        double totalDuration = 0;

        for (int i = 0; i < _project.Clips.Count; i++)
        {
            var clip = _project.Clips[i];
            totalDuration += clip.DurationSeconds;
            string resolved = _project.ResolveMediaPath(clip.SourcePath);
            bool audioOnly = IsAudioOnlyPath(resolved);

            var entry = new TimelineEntry
            {
                Clip = clip,
                ClipIndex = i,
                HasVideo = !audioOnly,
                HasAudio = true
            };
            TimelineItems.Add(entry);
            _ = LoadWaveformForEntryAsync(entry, resolved);
        }

        TotalDurationText.Text = FormatTime(totalDuration);
        MonitorEmptyText.IsVisible = TimelineItems.Count == 0;
        SeekSlider.Maximum = Math.Max(0.1, totalDuration);

        MusicNameText.Text = string.IsNullOrWhiteSpace(_project.MusicPath) ? "No music track" : Path.GetFileName(_project.MusicPath);
        MusicLaneBannerText.Text = string.IsNullOrWhiteSpace(_project.MusicPath)
            ? "No background music loaded"
            : $"♫ {Path.GetFileName(_project.MusicPath)} (Vol: {_project.MusicVolume * 100:0}%)";

        RedrawTimeRuler(totalDuration);
    }

    private async Task LoadWaveformForEntryAsync(TimelineEntry entry, string resolvedPath)
    {
        await _waveformGate.WaitAsync();
        try
        {
            int bars = Math.Clamp((int)(entry.PixelWidth / 5.0), 16, 120);
            var peaks = await _waveformService.GetPeaksAsync(resolvedPath, entry.Clip.TrimStartSeconds, entry.Clip.DurationSeconds, bars);
            Dispatcher.UIThread.Post(() =>
            {
                entry.WaveformPeaks.Clear();
                foreach (double p in peaks) entry.WaveformPeaks.Add(p);
            });
        }
        catch { }
        finally
        {
            _waveformGate.Release();
        }
    }

    private void RedrawTimeRuler(double totalDuration)
    {
        TimeRulerCanvas.Children.Clear();
        double pxPerSec = TimelineEntry.CurrentZoomFactor;
        double width = Math.Max(900, TimelineItems.Sum(t => t.PixelWidth + 2) + 80);
        TimelineSurfaceGrid.MinWidth = width;

        int stepSec = pxPerSec < 10 ? 10 : pxPerSec < 20 ? 5 : 2;
        int maxSec = (int)Math.Ceiling(Math.Max(totalDuration, width / Math.Max(1, pxPerSec)));

        for (int s = 0; s <= maxSec; s += stepSec)
        {
            double x = s * pxPerSec;
            var lbl = new TextBlock
            {
                Text = FormatTime(s),
                FontSize = 9.5,
                Foreground = new SolidColorBrush(Color.Parse("#64748B"))
            };
            Canvas.SetLeft(lbl, x + 3);
            Canvas.SetTop(lbl, 5);
            TimeRulerCanvas.Children.Add(lbl);
        }
    }

    private async void TimelineClipsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (TimelineClipsList.SelectedItem is not TimelineEntry entry)
        {
            SelectedClipTitleText.Text = "No clip selected";
            _activeClipIndex = -1;
            return;
        }

        _activeClipIndex = entry.ClipIndex;
        SelectedClipTitleText.Text = $"{entry.IndexDisplay} · {entry.Name}";
        TrimStartBox.Text = entry.Clip.TrimStartSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        TrimDurationBox.Text = entry.Clip.DurationSeconds.ToString("0.###", CultureInfo.InvariantCulture);

        await OpenClipAsync(entry, autoPlay: false);
    }

    private async Task OpenClipAsync(TimelineEntry entry, bool autoPlay)
    {
        long requestId = Interlocked.Increment(ref _previewRequestId);
        string resolved = _project.ResolveMediaPath(entry.Clip.SourcePath);
        AudioOnlyCard.IsVisible = entry.IsAudioOnly;
        AudioOnlyTitleText.Text = entry.Name;
        ProgramMonitorImage.IsVisible = !entry.IsAudioOnly;
        MonitorEmptyText.IsVisible = false;

        try
        {
            await _player.LoadAsync(resolved, entry.IsAudioOnly, entry.Clip.DurationSeconds, entry.Clip.TrimStartSeconds, autoPlay);
            if (requestId != _previewRequestId) return;
            UpdatePlayheadVisual(GetClipStartOffset(entry.ClipIndex));
        }
        catch (Exception ex)
        {
            _logger.LogWarn($"Preview load failed: {ex.Message}");
        }
    }

    private double GetClipStartOffset(int clipIndex)
    {
        double sum = 0;
        for (int i = 0; i < clipIndex && i < _project.Clips.Count; i++)
            sum += _project.Clips[i].DurationSeconds;
        return sum;
    }

    private void OnPlayerPositionChanged(double clipSeconds)
    {
        if (_activeClipIndex < 0 || _activeClipIndex >= _project.Clips.Count) return;
        double timelineSeconds = GetClipStartOffset(_activeClipIndex) + Math.Max(0, clipSeconds - _project.Clips[_activeClipIndex].TrimStartSeconds);
        double total = _project.Clips.Sum(c => c.DurationSeconds);

        Dispatcher.UIThread.Post(() =>
        {
            MonitorTimecodeText.Text = $"{FormatTime(timelineSeconds)} / {FormatTime(total)}";
            SeekSlider.Value = Math.Clamp(timelineSeconds, SeekSlider.Minimum, SeekSlider.Maximum);
            UpdatePlayheadVisual(timelineSeconds);
        });
    }

    private async void OnPlayerPlaybackEnded()
    {
        if (_activeClipIndex >= 0 && _activeClipIndex + 1 < TimelineItems.Count)
        {
            TimelineClipsList.SelectedIndex = _activeClipIndex + 1;
            await OpenClipAsync(TimelineItems[_activeClipIndex], autoPlay: true);
        }
        else if (_loopPlayback && TimelineItems.Count > 0)
        {
            TimelineClipsList.SelectedIndex = 0;
            await OpenClipAsync(TimelineItems[0], autoPlay: true);
        }
        else
        {
            PlayPauseButton.Content = "▶ Play";
        }
    }

    private void UpdatePlayheadVisual(double timelineSeconds)
    {
        double x = Math.Max(0, timelineSeconds * TimelineEntry.CurrentZoomFactor);
        Canvas.SetLeft(PlayheadNeedle, x);
    }

    private async void PlayPause_Click(object? sender, RoutedEventArgs e)
    {
        if (TimelineItems.Count == 0) return;

        if (_player.IsPlaying)
        {
            _player.Pause();
            PlayPauseButton.Content = "▶ Play";
            return;
        }

        if (_activeClipIndex < 0 || _activeClipIndex >= TimelineItems.Count)
        {
            TimelineClipsList.SelectedIndex = 0;
            await OpenClipAsync(TimelineItems[0], autoPlay: true);
        }
        else
        {
            _player.Play();
        }
        PlayPauseButton.Content = "❚❚ Pause";
    }

    private void Stop_Click(object? sender, RoutedEventArgs e)
    {
        _player.Stop();
        PlayPauseButton.Content = "▶ Play";
        UpdatePlayheadVisual(0);
    }

    private void ToggleLoop_Click(object? sender, RoutedEventArgs e) => ToggleLoop();

    private void ToggleLoop()
    {
        _loopPlayback = !_loopPlayback;
        LoopButton.Content = _loopPlayback ? "LOOP: ON" : "LOOP: OFF";
        if (_loopPlayback) LoopButton.Classes.Add("active");
        else LoopButton.Classes.Remove("active");
    }

    private async void SeekSlider_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        await SeekTimelineAsync(SeekSlider.Value);
    }

    private async void TimeRuler_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var pos = e.GetPosition(TimeRulerCanvas);
        double targetSec = Math.Max(0, pos.X / TimelineEntry.CurrentZoomFactor);
        await SeekTimelineAsync(targetSec);
    }

    private async Task SeekTimelineAsync(double timelineSeconds)
    {
        double accum = 0;
        for (int i = 0; i < TimelineItems.Count; i++)
        {
            double dur = TimelineItems[i].Clip.DurationSeconds;
            if (timelineSeconds <= accum + dur || i == TimelineItems.Count - 1)
            {
                double localOffset = Math.Clamp(timelineSeconds - accum, 0, dur);
                if (_activeClipIndex != i)
                {
                    TimelineClipsList.SelectedIndex = i;
                    await OpenClipAsync(TimelineItems[i], autoPlay: _player.IsPlaying);
                }
                await _player.SeekAsync(TimelineItems[i].Clip.TrimStartSeconds + localOffset);
                UpdatePlayheadVisual(timelineSeconds);
                return;
            }
            accum += dur;
        }
    }

    private void MonitorVolume_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_player != null) _player.Volume = e.NewValue;
    }

    private void ZoomSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        TimelineEntry.CurrentZoomFactor = e.NewValue;
        RefreshTimeline();
    }

    private void SyncMixerFromProject()
    {
        _syncingMixer = true;
        try
        {
            MuteVideoToggle.IsChecked = _project.MuteVideo;
            MuteClipAudioToggle.IsChecked = _project.MuteClipAudio;
            ClipAudioVolumeSlider.Value = _project.ClipAudioVolume;
            MuteMusicToggle.IsChecked = _project.MuteMusic;
            MusicVolumeSlider.Value = _project.MusicVolume;
        }
        finally { _syncingMixer = false; }
    }

    private void MixerChanged_Click(object? sender, RoutedEventArgs e)
    {
        if (_syncingMixer) return;
        _project.MuteVideo = MuteVideoToggle.IsChecked == true;
        _project.MuteClipAudio = MuteClipAudioToggle.IsChecked == true;
        _project.MuteMusic = MuteMusicToggle.IsChecked == true;
        _player.IsMuted = _project.MuteClipAudio;
        _dirty = true;
    }

    private void MixerSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingMixer) return;
        _project.ClipAudioVolume = ClipAudioVolumeSlider.Value;
        _project.MusicVolume = MusicVolumeSlider.Value;
        _dirty = true;
    }

    private async void ApplyTrim_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeClipIndex < 0 || _activeClipIndex >= _project.Clips.Count) return;
        if (!double.TryParse(TrimStartBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double start) ||
            !double.TryParse(TrimDurationBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double dur) ||
            start < 0 || dur <= 0)
        {
            await ModernMessageBox.ShowAsync("Enter a valid non-negative start and duration > 0.", "Invalid Clip Trim", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _project.Clips[_activeClipIndex].TrimStartSeconds = start;
        _project.Clips[_activeClipIndex].DurationSeconds = dur;
        _dirty = true;
        int idx = _activeClipIndex;
        RefreshTimeline();
        TimelineClipsList.SelectedIndex = idx;
    }

    private void MoveClipLeft_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeClipIndex <= 0) return;
        var clip = _project.Clips[_activeClipIndex];
        _project.Clips.RemoveAt(_activeClipIndex);
        _project.Clips.Insert(_activeClipIndex - 1, clip);
        _dirty = true;
        int target = _activeClipIndex - 1;
        RefreshTimeline();
        TimelineClipsList.SelectedIndex = target;
    }

    private void MoveClipRight_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeClipIndex < 0 || _activeClipIndex >= _project.Clips.Count - 1) return;
        var clip = _project.Clips[_activeClipIndex];
        _project.Clips.RemoveAt(_activeClipIndex);
        _project.Clips.Insert(_activeClipIndex + 1, clip);
        _dirty = true;
        int target = _activeClipIndex + 1;
        RefreshTimeline();
        TimelineClipsList.SelectedIndex = target;
    }

    private void SplitClip_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeClipIndex < 0 || _activeClipIndex >= _project.Clips.Count) return;
        var clip = _project.Clips[_activeClipIndex];
        double half = Math.Round(clip.DurationSeconds / 2.0, 3);
        if (half <= 0.1) return;

        var second = new VideoTimelineClip
        {
            SourcePath = clip.SourcePath,
            DisplayName = clip.DisplayName,
            TrimStartSeconds = clip.TrimStartSeconds + half,
            DurationSeconds = clip.DurationSeconds - half
        };
        clip.DurationSeconds = half;
        _project.Clips.Insert(_activeClipIndex + 1, second);
        _dirty = true;
        RefreshTimeline();
    }

    private void DuplicateClip_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeClipIndex < 0 || _activeClipIndex >= _project.Clips.Count) return;
        var src = _project.Clips[_activeClipIndex];
        _project.Clips.Insert(_activeClipIndex + 1, new VideoTimelineClip
        {
            SourcePath = src.SourcePath,
            DisplayName = src.DisplayName,
            TrimStartSeconds = src.TrimStartSeconds,
            DurationSeconds = src.DurationSeconds
        });
        _dirty = true;
        RefreshTimeline();
    }

    private void RemoveSelectedClip_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeClipIndex < 0 || _activeClipIndex >= _project.Clips.Count) return;
        _player.Stop();
        _project.Clips.RemoveAt(_activeClipIndex);
        _dirty = true;
        RefreshTimeline();
    }

    private async void SelectMusic_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Background Music",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Audio Files") { Patterns = new[] { "*.mp3", "*.wav", "*.ogg", "*.m4a", "*.flac" } } }
        });
        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            _project.MusicPath = path;
            _dirty = true;
            RefreshTimeline();
        }
    }

    private void ClearMusic_Click(object? sender, RoutedEventArgs e)
    {
        _project.MusicPath = null;
        _dirty = true;
        RefreshTimeline();
    }

    private void ProjectNameBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        _project.Name = ProjectNameBox.Text?.Trim() ?? "Untitled montage";
        _dirty = true;
    }

    private async void NewProject_Click(object? sender, RoutedEventArgs e)
    {
        if (_dirty)
        {
            var res = await ModernMessageBox.ShowAsync("Discard unsaved changes to this timeline project?", "Unsaved Montage", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes) return;
        }
        _player.Stop();
        _project = new VideoTimelineProject { Name = "Untitled montage" };
        _projectPath = null;
        _dirty = false;
        ProjectNameBox.Text = _project.Name;
        SyncMixerFromProject();
        RefreshTimeline();
    }

    private async void OpenProject_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Timeline Project",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("VideoGenerator Project") { Patterns = new[] { "*.vgproj", "*.json" } } }
        });
        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            _project = await VideoTimelineProject.LoadAsync(path);
            _projectPath = path;
            _dirty = false;
            ProjectNameBox.Text = _project.Name;
            SyncMixerFromProject();
            RefreshTimeline();
        }
        catch (Exception ex)
        {
            await ModernMessageBox.ShowAsync($"Could not open project: {ex.Message}", "Open Project", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void SaveProject_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_projectPath))
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null) return;
            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save Timeline Project",
                SuggestedFileName = $"{_project.Name}.vgproj",
                DefaultExtension = "vgproj",
                FileTypeChoices = new[] { new FilePickerFileType("VideoGenerator Project") { Patterns = new[] { "*.vgproj" } } }
            });
            _projectPath = file?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(_projectPath)) return;
        }

        await _project.SaveAsync(_projectPath);
        _dirty = false;
        _logger.LogInfo($"Timeline project saved: {_projectPath}");
    }

    private async void OpenRenderExport_Click(object? sender, RoutedEventArgs e)
    {
        _player.Stop();
        var dialog = new RenderExportWindow(_project, _renderer, _presetManager, _logger, _progress, _cancellation);
        if (TopLevel.GetTopLevel(this) is Window owner)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    private static string FormatTime(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1
            ? ts.ToString(@"hh\:mm\:ss\.f", CultureInfo.InvariantCulture)
            : ts.ToString(@"mm\:ss\.f", CultureInfo.InvariantCulture);
    }
}
