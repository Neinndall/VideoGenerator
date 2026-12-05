using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VideoGenerator.Models;
using VideoGenerator.Services;
using VideoGenerator.Utils;
using VideoGenerator.Views.Dialogs;
using VideoGenerator.Views.Models;

namespace VideoGenerator.Views
{
    public partial class DashboardView : UserControl
    {
        private readonly DashboardModel _model = new();
        private readonly DatabaseBuilder _databaseBuilder;
        private readonly TaskCancellationService _cancellationService;
        private readonly TranslationService _translationService;
        private readonly ImageGenerator _imageGenerator;
        private readonly VideoService _videoService;
        private readonly LogService _logger;
        private readonly TranscriptionService _transcriptionService;
        private readonly DialogueService _dialogueService;
        private readonly EventFilterService _eventFilterService;
        private readonly ProgressService _progressService;
        private readonly EventRulesView _eventRulesView;
        private readonly EventAnalysisService _eventAnalysisService;
        private readonly EventIconResolutionService _eventIconResolutionService;
        private readonly PreviewImageService _previewImageService;
        private readonly AudioFamilyMergeService _audioFamilyMergeService;
        private readonly HudImagePreparationService _hudImagePreparationService;
        private readonly ProductionWorkPlanningService _productionWorkPlanningService;
        private readonly LocalGameDataRefreshService _gameDataRefresh;
        private readonly ManualEventIconStore _manualIcons = new();

        private CancellationTokenSource _previewCancellationSource;
        private bool _isDashboardMaximized;
        private bool _isConsoleCollapsed;
        private GridLength _savedPipelineWidth = new(390);

        public DashboardModel DashboardModel => _model;
        public DashboardModel Model => _model;
        public LogService LogService => _logger;

        public DashboardView(
            DatabaseBuilder databaseBuilder,
            TranslationService translationService,
            ImageGenerator imageGenerator,
            VideoService videoService,
            LogService logger,
            TranscriptionService transcriptionService,
            DialogueService dialogueService,
            TaskCancellationService cancellationService,
            EventFilterService eventFilterService,
            ProgressService progressService,
            EventRulesView eventRulesView,
            EventAnalysisService eventAnalysisService,
            EventIconResolutionService eventIconResolutionService,
            PreviewImageService previewImageService,
            AudioFamilyMergeService audioFamilyMergeService,
            HudImagePreparationService hudImagePreparationService,
            ProductionWorkPlanningService productionWorkPlanningService,
            LocalGameDataRefreshService gameDataRefresh)
        {
            InitializeComponent();

            _databaseBuilder = databaseBuilder;
            _translationService = translationService;
            _imageGenerator = imageGenerator;
            _videoService = videoService;
            _logger = logger;
            _transcriptionService = transcriptionService;
            _dialogueService = dialogueService;
            _cancellationService = cancellationService;
            _eventFilterService = eventFilterService;
            _progressService = progressService;
            _eventRulesView = eventRulesView;
            _eventAnalysisService = eventAnalysisService;
            _eventIconResolutionService = eventIconResolutionService;
            _previewImageService = previewImageService;
            _audioFamilyMergeService = audioFamilyMergeService;
            _hudImagePreparationService = hudImagePreparationService;
            _productionWorkPlanningService = productionWorkPlanningService;
            _gameDataRefresh = gameDataRefresh;

            DataContext = this;
            InitializeData();
            SyncTranscriptionControls();
            UpdateManualIconSlot();

            _logger.Entries.CollectionChanged += (_, args) =>
            {
                if (args.Action == NotifyCollectionChangedAction.Add && _logger.Entries.Count > 0)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_logger.Entries.Count > 0)
                            ConsoleListBox.ScrollIntoView(_logger.Entries[^1]);
                    });
                }
            };
        }

        private void InitializeData()
        {
            _model.AudioPath = AppSettings.Instance.MediaSourceDirectory;
            _model.CharactersList.Clear();
            _model.CharactersList.Add("ALL");
            _model.SelectedCharacter = "ALL";

            AppSettings.Instance.PropertyChanged += async (_, e) =>
            {
                if (e.PropertyName == nameof(AppSettings.MediaSourceDirectory))
                {
                    _model.AudioPath = AppSettings.Instance.MediaSourceDirectory;
                }
                else if (e.PropertyName == nameof(AppSettings.EnableTranscriptions))
                {
                    Dispatcher.UIThread.Post(SyncTranscriptionControls);
                    await UpdatePreviewAsync();
                }
                else if (e.PropertyName is
                         nameof(AppSettings.CustomBackgroundPath) or
                         nameof(AppSettings.SelectedFontName) or
                         nameof(AppSettings.TextVerticalOffset) or
                         nameof(AppSettings.IconAlignment) or
                         nameof(AppSettings.IconVerticalOffset) or
                         nameof(AppSettings.BubbleTextSize) or
                         nameof(AppSettings.BubbleHeight) or
                         nameof(AppSettings.BubbleOpacity) or
                         nameof(AppSettings.BubbleVerticalOffset) or
                         nameof(AppSettings.BubbleWidth) or
                         nameof(AppSettings.BubbleHorizontalOffset) or
                         nameof(AppSettings.BubbleBorderColor) or
                         nameof(AppSettings.IconBorderColor) or
                         nameof(AppSettings.IconBorderThickness) or
                         nameof(AppSettings.BubbleBorderThickness) or
                         nameof(AppSettings.BackgroundBrightness) or
                         nameof(AppSettings.BackgroundContrast) or
                         nameof(AppSettings.BackgroundSaturate))
                {
                    Dispatcher.UIThread.Post(UpdateManualIconSlot);
                    await UpdatePreviewAsync();
                }
            };

            _model.PropertyChanged += async (_, e) =>
            {
                if (e.PropertyName == nameof(_model.SelectedEvent))
                {
                    SyncQuickEditFields();
                    UpdateManualIconSlot();
                    if (_model.SelectedEvent != null)
                        await UpdatePreviewAsync();
                    else
                        _model.PreviewImageSource = null;
                }
                else if (e.PropertyName is nameof(_model.SelectedFilter) or nameof(_model.SelectedCharacter) or nameof(_model.SearchQuery))
                {
                    ApplyFilter();
                }
                else if (e.PropertyName == nameof(_model.IsProcessing))
                {
                    SyncTranscriptionControls();
                    UpdateManualIconSlot();
                }
            };

            _model.ProcessedEvents.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null)
                {
                    foreach (PreviewEventModel ev in e.NewItems)
                    {
                        if (!string.IsNullOrEmpty(ev.CharacterName) && !_model.CharactersList.Contains(ev.CharacterName))
                        {
                            int insertIdx = 1;
                            while (insertIdx < _model.CharactersList.Count &&
                                   string.Compare(_model.CharactersList[insertIdx], ev.CharacterName, StringComparison.OrdinalIgnoreCase) < 0)
                                insertIdx++;
                            _model.CharactersList.Insert(insertIdx, ev.CharacterName);
                        }

                        if (_eventFilterService.MatchesEvent(ev, _model.SelectedCharacter, _model.SelectedFilter, _model.SearchQuery))
                        {
                            _model.FilteredProcessedEvents.Add(ev);
                        }
                    }

                    if (_model.SelectedEvent == null && _model.FilteredProcessedEvents.Count > 0)
                        _model.SelectedEvent = _model.FilteredProcessedEvents[0];
                }
                else if (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems != null)
                {
                    foreach (PreviewEventModel ev in e.OldItems)
                    {
                        _model.FilteredProcessedEvents.Remove(ev);
                        if (_model.SelectedEvent == ev)
                            _model.SelectedEvent = _model.FilteredProcessedEvents.FirstOrDefault();
                    }
                }
            };
        }

        private void SyncQuickEditFields()
        {
            var ev = _model.SelectedEvent;
            QuickEditDisplayText.Text = ev?.ParsedData?.DisplayText ?? string.Empty;
            QuickEditIconLookup.Text = ev?.ParsedData?.IconLookupName ?? string.Empty;
            QuickEditDialogue.Text = ev?.Dialogue ?? string.Empty;

            string iconType = ev?.ParsedData?.IconType ?? "generic";
            for (int i = 0; i < QuickEditIconType.Items.Count; i++)
            {
                if (QuickEditIconType.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Content?.ToString(), iconType, StringComparison.OrdinalIgnoreCase))
                {
                    QuickEditIconType.SelectedIndex = i;
                    return;
                }
            }
            QuickEditIconType.SelectedIndex = 5; // generic
        }

        private void SyncTranscriptionControls()
        {
            bool enabled = AppSettings.Instance.EnableTranscriptions && !_model.IsProcessing;
            QuickEditDialogue.IsEnabled = AppSettings.Instance.EnableTranscriptions;
            AutoTranscribeButton.IsEnabled = enabled && _model.SelectedEvent != null;
        }

        private void ApplyFilter()
        {
            var items = _eventFilterService.FilterEvents(
                _model.ProcessedEvents,
                _model.SelectedCharacter ?? "ALL",
                _model.SelectedFilter,
                _model.SearchQuery);

            var previouslySelected = _model.SelectedEvent;
            _model.FilteredProcessedEvents.Clear();
            foreach (var item in items) _model.FilteredProcessedEvents.Add(item);

            if (previouslySelected != null && _model.FilteredProcessedEvents.Contains(previouslySelected))
                _model.SelectedEvent = previouslySelected;
            else if (_model.FilteredProcessedEvents.Count > 0)
                _model.SelectedEvent = _model.FilteredProcessedEvents[0];
            else
                _model.SelectedEvent = null;

            if (_model.SelectedEvent != null)
                EventsListBox.ScrollIntoView(_model.SelectedEvent);
        }

        private void EventsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (EventsListBox.SelectedItem != null)
                EventsListBox.ScrollIntoView(EventsListBox.SelectedItem);
        }

        private void FilterButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string filter) return;
            _model.SelectedFilter = filter;

            foreach (var b in new[] { FilterAllBtn, FilterReadyBtn, FilterErrorsBtn, FilterMappingBtn })
            {
                if (ReferenceEquals(b, btn)) b.Classes.Add("active");
                else b.Classes.Remove("active");
            }
        }

        public bool FocusEventSearch()
        {
            if (!_model.IsAnalyzed || !SearchTextBox.IsVisible)
                return false;

            SearchTextBox.Focus();
            SearchTextBox.SelectAll();
            return true;
        }

        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            _model.SearchQuery = string.Empty;
        }

        private void ClearConsole_Click(object sender, RoutedEventArgs e)
        {
            _logger.Clear();
        }

        private void ToggleConsole_Click(object sender, RoutedEventArgs e)
        {
            _isConsoleCollapsed = !_isConsoleCollapsed;
            ApplyConsoleState();
        }

        private void ApplyConsoleState()
        {
            ConsoleContentWell.IsVisible = !_isConsoleCollapsed;
            ConsoleChevronDown.IsVisible = !_isConsoleCollapsed;
            ConsoleChevronUp.IsVisible = _isConsoleCollapsed;
            ToolTip.SetTip(ToggleConsoleButton, _isConsoleCollapsed ? "Show Console" : "Hide Console");
            if (!_isDashboardMaximized)
            {
                RightWorkspaceGrid.RowDefinitions[2].Height = _isConsoleCollapsed
                    ? GridLength.Auto
                    : new GridLength(145);
            }
        }

        private void SelectAllVisible_Click(object sender, RoutedEventArgs e)
        {
            if (!_model.HasVisibleEvents) return;
            _model.SetVisibleEventsSelection(!_model.AreAllVisibleEventsSelected);
        }

        private void DeleteEvent_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is PreviewEventModel ev)
            {
                _logger.LogInfo($"Removing event: {ev.FolderName}");
                _model.ProcessedEvents.Remove(ev);
            }
        }

        private void CreateRule_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not PreviewEventModel ev) return;
            _model.SelectedEvent = ev;
            _eventRulesView.PreFillFromDashboard(ev.FolderName);

            if (TopLevel.GetTopLevel(this) is MainWindow mainWindow)
                mainWindow.NavigateTo("EventRules");
        }

        private void PreviewImage_PointerPressed(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
                _model.SelectedEvent == null ||
                _model.PreviewImageSource == null)
            {
                return;
            }

            _isDashboardMaximized = !_isDashboardMaximized;
            if (_isDashboardMaximized)
            {
                _savedPipelineWidth = MainSplitGrid.ColumnDefinitions[0].Width;
                MainSplitGrid.ColumnDefinitions[0].Width = new GridLength(0);
                MainSplitGrid.ColumnDefinitions[1].Width = new GridLength(0);
                PipelinePanel.IsVisible = false;
                TopToolbarBorder.IsVisible = false;
                QuickEditPanel.IsVisible = false;
                ConsolePanel.IsVisible = false;
                RightWorkspaceGrid.RowDefinitions[2].Height = new GridLength(0);
            }
            else
            {
                MainSplitGrid.ColumnDefinitions[0].Width = _savedPipelineWidth.Value > 0 ? _savedPipelineWidth : new GridLength(390);
                MainSplitGrid.ColumnDefinitions[1].Width = new GridLength(6);
                PipelinePanel.IsVisible = true;
                TopToolbarBorder.IsVisible = true;
                QuickEditPanel.IsVisible = true;
                ConsolePanel.IsVisible = true;
                RightWorkspaceGrid.RowDefinitions[2].Height = _isConsoleCollapsed
                    ? GridLength.Auto
                    : new GridLength(145);
            }
        }

        private async void SelectFolder_Click(object sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null) return;

            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select Audio Directory",
                AllowMultiple = false
            });

            if (folders.Count > 0)
            {
                string path = folders[0].TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(path))
                {
                    _model.AudioPath = path;
                    _model.IsAnalyzed = false;
                    _model.ProcessedEvents.Clear();
                    _model.FilteredProcessedEvents.Clear();
                    _model.CharactersList.Clear();
                    _model.CharactersList.Add("ALL");
                    ResetEventFilters();
                }
            }
        }

        private void ResetEventFilters()
        {
            _model.SelectedFilter = "ALL";
            _model.SearchQuery = string.Empty;
            _model.SelectedCharacter = "ALL";
            foreach (var b in new[] { FilterAllBtn, FilterReadyBtn, FilterErrorsBtn, FilterMappingBtn })
            {
                if (ReferenceEquals(b, FilterAllBtn)) b.Classes.Add("active");
                else b.Classes.Remove("active");
            }
        }

        private async void ExportManifest_Click(object sender, RoutedEventArgs e)
        {
            if (!_model.IsAnalyzed || _model.IsProcessing) return;
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null) return;

            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Event Manifest",
                SuggestedFileName = "VideoGenerator-event-manifest.json",
                DefaultExtension = "json",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("JSON Manifest") { Patterns = new[] { "*.json" } }
                }
            });

            if (file == null) return;
            string path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return;

            try
            {
                string manifest = EventManifestExportService.CreateJson(
                    _model.AudioPath,
                    AppSettings.Instance.DefaultDictionaryLanguage ?? "EN",
                    _model.ProcessedEvents);
                await File.WriteAllTextAsync(path, manifest);
                _logger.LogInfo($">>> EVENT MANIFEST EXPORTED. {_model.ProcessedEvents.Count} events.");
            }
            catch (Exception ex)
            {
                _logger.LogError("Event manifest export failed", ex);
                await ModernMessageBox.ShowAsync("Unable to export the event manifest.", "Export Failed",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string GetManualIconPath(PreviewEventModel ev)
        {
            if (ev == null || string.IsNullOrWhiteSpace(ev.FolderPath)) return null;
            try { return _manualIcons.GetIconPath(ev.FolderPath); }
            catch (Exception ex)
            {
                _logger.LogWarn($"Could not read manual icon settings: {ex.Message}");
                return null;
            }
        }

        private void RestoreSavedIcon(PreviewEventModel ev)
        {
            string path = GetManualIconPath(ev);
            if (path == null || ev?.ParsedData == null) return;
            ev.ParsedData.IconPath = path;
            ev.UpdateStatusAfterIconResolution(path);
        }

        private void UpdateManualIconSlot()
        {
            var ev = _model.SelectedEvent;
            bool hasIcon = !string.IsNullOrWhiteSpace(ev?.ParsedData?.IconPath) && File.Exists(ev.ParsedData.IconPath);
            bool isManual = GetManualIconPath(ev) != null;

            ManualIconToolbarButton.Content = hasIcon ? "Change Icon" : "Add Icon";
            ManualIconToolbarButton.IsEnabled = ev?.ParsedData != null && !_model.IsProcessing;
            RestoreIconToolbarButton.IsEnabled = isManual && !_model.IsProcessing;
            RestoreRiotIconMenuItem.IsEnabled = isManual && !_model.IsProcessing;
            SyncTranscriptionControls();
        }

        private async void PreviewIconAction_Click(object sender, RoutedEventArgs e)
        {
            var ev = _model.SelectedEvent;
            if (ev?.ParsedData == null || _model.IsProcessing) return;

            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null) return;

            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Add or Change Event Icon",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" } }
                }
            });

            if (files.Count == 0) return;
            string sourcePath = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(sourcePath)) return;

            ManualIconToolbarButton.IsEnabled = false;
            try
            {
                string path = await _manualIcons.ImportAsync(ev.FolderPath, sourcePath);
                ev.ParsedData.IconPath = path;
                ev.UpdateStatusAfterIconResolution(path);
                ev.MarkImagesDirty();
                _logger.LogInfo($"Manual icon applied to event '{ev.FolderName}'.");
                if (ReferenceEquals(_model.SelectedEvent, ev))
                    await UpdatePreviewAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to import manual icon for '{ev.FolderName}'", ex);
                await ModernMessageBox.ShowAsync($"Unable to import this image: {ex.Message}",
                    "Add Event Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                UpdateManualIconSlot();
            }
        }

        private async void RestoreRiotIcon_Click(object sender, RoutedEventArgs e)
        {
            var ev = _model.SelectedEvent;
            if (ev?.ParsedData == null || _model.IsProcessing) return;

            try
            {
                _manualIcons.RemoveOverride(ev.FolderPath);
                ev.ParsedData.IconPath = null;
                string icon = await _eventIconResolutionService.ResolveAsync(ev.ParsedData);
                ev.ParsedData.IconPath = icon;
                ev.UpdateStatusAfterIconResolution(icon);
                ev.MarkImagesDirty();
                _logger.LogInfo($"Restored automatic WAD icon selection for '{ev.FolderName}'.");
                if (ReferenceEquals(_model.SelectedEvent, ev))
                    await UpdatePreviewAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to restore automatic icon", ex);
                await ModernMessageBox.ShowAsync($"Unable to restore the Riot icon: {ex.Message}",
                    "Restore Event Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                UpdateManualIconSlot();
            }
        }

        private async void ApplyQuickEdit_Click(object sender, RoutedEventArgs e)
        {
            if (_model.SelectedEvent == null || _model.SelectedEvent.ParsedData == null) return;
            var ev = _model.SelectedEvent;
            string text = QuickEditDisplayText.Text ?? string.Empty;
            string iconName = QuickEditIconLookup.Text ?? string.Empty;
            string iconType = (QuickEditIconType.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "generic";
            string selectedLang = AppSettings.Instance.DefaultDictionaryLanguage ?? "EN";

            if (iconType == "item" && !string.IsNullOrEmpty(iconName))
            {
                string resolvedId = await _eventIconResolutionService.ResolveItemNameToIdAsync(iconName);
                if (resolvedId != null) iconName = resolvedId;
            }

            string dialogue = QuickEditDialogue.Text ?? string.Empty;
            bool dialogueChanged = !string.Equals(ev.Dialogue, dialogue, StringComparison.Ordinal);
            bool visualDataChanged = !string.Equals(ev.ParsedData.DisplayText, text, StringComparison.Ordinal) ||
                                     !string.Equals(ev.ParsedData.IconLookupName, iconName, StringComparison.Ordinal) ||
                                     !string.Equals(ev.ParsedData.IconType, iconType, StringComparison.Ordinal);

            ev.ParsedData.DisplayText = text;
            ev.ParsedData.IconLookupName = iconName;
            ev.ParsedData.IconType = iconType;

            string iconPath = GetManualIconPath(ev) ?? await _eventIconResolutionService.ResolveAsync(ev.ParsedData);
            ev.ParsedData.IconPath = iconPath;
            ev.UpdateStatusAfterIconResolution(iconPath);

            ev.Dialogue = dialogue;
            ev.ParsedData.Dialogue = dialogue;
            if (dialogueChanged || visualDataChanged) ev.MarkImagesDirty();

            _dialogueService.SetDialogue(selectedLang, ev.FolderName, dialogue);
            UpdateManualIconSlot();
            await UpdatePreviewAsync();
        }

        private async Task UpdatePreviewAsync()
        {
            if (_model.SelectedEvent == null) return;

            _previewCancellationSource?.Cancel();
            _previewCancellationSource = new CancellationTokenSource();
            CancellationToken token = _previewCancellationSource.Token;

            try
            {
                await Task.Delay(40, token);
                await GeneratePreviewAsync(_model.SelectedEvent, token);
                if (token.IsCancellationRequested) return;

                PreviewEventModel ev = _model.SelectedEvent;
                if (EventIconResolutionService.RequiresIcon(ev.ParsedData) &&
                    ev.Status != EventStatuses.MissingIcon &&
                    string.IsNullOrEmpty(ev.ParsedData.IconPath))
                {
                    await ResolveEventIconAsync(ev);
                    if (!token.IsCancellationRequested)
                        await GeneratePreviewAsync(ev, token);
                }
            }
            catch (TaskCanceledException) { }
        }

        private async Task GeneratePreviewAsync(PreviewEventModel pipelineEvent, CancellationToken token)
        {
            try
            {
                var previewImage = await _previewImageService.CreateAsync(pipelineEvent.ParsedData, token);
                if (!token.IsCancellationRequested && previewImage != null)
                {
                    Dispatcher.UIThread.Post(() => _model.PreviewImageSource = previewImage);
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    _logger.LogError("Preview generation failed", ex);
            }
        }

        private async Task ResolveEventIconAsync(PreviewEventModel pipelineEvent)
        {
            if (pipelineEvent == null || !EventIconResolutionService.RequiresIcon(pipelineEvent.ParsedData) ||
                pipelineEvent.Status == EventStatuses.MissingIcon ||
                !string.IsNullOrEmpty(pipelineEvent.ParsedData.IconPath))
            {
                return;
            }

            string iconPath = await _eventIconResolutionService.ResolveAsync(pipelineEvent.ParsedData);
            pipelineEvent.ParsedData.IconPath = iconPath;
            pipelineEvent.UpdateStatusAfterIconResolution(iconPath);
            if (ReferenceEquals(_model.SelectedEvent, pipelineEvent))
                Dispatcher.UIThread.Post(UpdateManualIconSlot);
        }

        private async Task ResolvePendingIconsAsync(CancellationToken cancellationToken, bool retryOnlyFailed = false)
        {
            var pendingEvents = _model.ProcessedEvents
                .Where(ev => EventIconResolutionService.RequiresIcon(ev.ParsedData) &&
                             !ev.NeedsMapping &&
                             (!retryOnlyFailed || ev.Status == EventStatuses.MissingIcon) &&
                             string.IsNullOrEmpty(ev.ParsedData.IconPath))
                .ToList();
            if (pendingEvents.Count == 0) return;

            int total = pendingEvents.Count;
            int resolved = 0;
            _progressService.Start($"Resolving icons: 0/{total} (0%)", indeterminate: false);

            var batches = pendingEvents.GroupBy(ev =>
                ev.ParsedData.IconType.Trim() + ":" + ev.ParsedData.IconLookupName.Trim(),
                StringComparer.OrdinalIgnoreCase).ToList();

            using var semaphore = new SemaphoreSlim(3, 3);
            Task[] tasks = batches.Select(async batch =>
            {
                await semaphore.WaitAsync(cancellationToken);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    PreviewEventModel representative = batch.First();
                    string iconPath = await _eventIconResolutionService.ResolveAsync(representative.ParsedData);
                    if (string.IsNullOrEmpty(iconPath))
                    {
                        string affected = batch.Count() == 1
                            ? $"event '{representative.FolderName}'"
                            : $"{batch.Count()} events (e.g. '{representative.FolderName}')";
                        _logger.LogWarn($"Failed to resolve local WAD icon for {affected} ({representative.ParsedData.IconType}:{representative.ParsedData.IconLookupName}).");
                    }

                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        foreach (PreviewEventModel ev in batch)
                        {
                            ev.ParsedData.IconPath = iconPath;
                            ev.UpdateStatusAfterIconResolution(iconPath);
                        }
                        if (batch.Any(ev => ReferenceEquals(ev, _model.SelectedEvent)))
                            UpdateManualIconSlot();
                    });
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    _logger.LogError($"Background icon resolution failed for {batch.First().ParsedData.IconType}:{batch.First().ParsedData.IconLookupName}", ex);
                }
                finally
                {
                    int currentResolved = Interlocked.Add(ref resolved, batch.Count());
                    double pct = (double)currentResolved / total * 100.0;
                    _progressService.Report(pct, $"Resolving icons: {currentResolved}/{total} ({pct:0}%)");
                    semaphore.Release();
                }
            }).ToArray();

            try { await Task.WhenAll(tasks); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            cancellationToken.ThrowIfCancellationRequested();
        }

        private void HandleCancellation()
        {
            _progressService.Cancel();
            _logger.LogWarn("TASK CANCELED - OPERATION ABORTED BY USER.");
        }

        private async void RetryMissingIcons_Click(object sender, RoutedEventArgs e)
        {
            if (!_model.IsAnalyzed || _model.IsProcessing) return;

            var candidates = _model.ProcessedEvents
                .Where(ev => !ev.NeedsMapping && ev.Status != EventStatuses.NoAudio &&
                             EventIconResolutionService.RequiresIcon(ev.ParsedData))
                .ToList();

            foreach (var ev in candidates)
            {
                if (!string.IsNullOrEmpty(ev.ParsedData.IconPath) && !File.Exists(ev.ParsedData.IconPath))
                {
                    ev.ParsedData.IconPath = null;
                    ev.UpdateStatusAfterIconResolution(null);
                }
            }

            int failedCount = candidates.Count(ev => ev.Status == EventStatuses.MissingIcon && string.IsNullOrEmpty(ev.ParsedData.IconPath));
            if (failedCount == 0)
            {
                _logger.LogInfo("No unresolved local game icons to retry.");
                return;
            }

            CancellationToken token = _cancellationService.CreateNewToken();
            _model.IsProcessing = true;
            try
            {
                _logger.LogInfo($">>> RETRYING {failedCount} MISSING EVENT ICONS...");
                await ResolvePendingIconsAsync(token, retryOnlyFailed: true);
                token.ThrowIfCancellationRequested();
                int remaining = candidates.Count(ev => ev.Status == EventStatuses.MissingIcon && string.IsNullOrEmpty(ev.ParsedData.IconPath));
                _logger.LogInfo($"Icon retry complete: {failedCount - remaining}/{failedCount} recovered.");
                await UpdatePreviewAsync();
            }
            catch (OperationCanceledException) { HandleCancellation(); }
            catch (Exception ex) { _logger.LogError("Unable to retry missing event icons", ex); }
            finally
            {
                _model.IsProcessing = false;
                UpdateManualIconSlot();
                await _progressService.CompleteAsync();
            }
        }

        private async void ProcessFolders_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_model.AudioPath) || !Directory.Exists(_model.AudioPath))
            {
                _logger.LogError("Invalid audio path selected.");
                return;
            }

            var token = _cancellationService.CreateNewToken();
            _model.IsProcessing = true;
            _progressService.Start("Checking installed League game data", true);
            _model.ProcessedEvents.Clear();
            _model.FilteredProcessedEvents.Clear();
            _model.CharactersList.Clear();
            _model.CharactersList.Add("ALL");
            ResetEventFilters();
            _logger.Clear();
            _logger.LogInfo($">>> ANALYZING: {_model.AudioPath}");

            string selectedLang = AppSettings.Instance.DefaultDictionaryLanguage ?? "EN";
            try
            {
                await _databaseBuilder.ReadyTask.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                await _gameDataRefresh.RefreshAsync(token);
                token.ThrowIfCancellationRequested();
                _progressService.Start("Analyzing audio folders", false);

                var analyzedEvents = await _eventAnalysisService.AnalyzeAsync(
                    _model.AudioPath,
                    selectedLang,
                    status => _progressService.SetStatus(status),
                    value => _progressService.Report(value),
                    token);

                foreach (var ev in analyzedEvents)
                {
                    RestoreSavedIcon(ev);
                    _model.ProcessedEvents.Add(ev);
                }

                _model.IsAnalyzed = _model.ProcessedEvents.Count > 0;
                if (_model.ProcessedEvents.Count > 0) _model.SelectedEvent = _model.ProcessedEvents[0];
                UpdateManualIconSlot();
                _logger.LogInfo($">>> ANALYSIS COMPLETE. Found {_model.ProcessedEvents.Count} events. Resolving icons...");
                await Task.Delay(300, token);
                await ResolvePendingIconsAsync(token);
                token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) { HandleCancellation(); }
            catch (Exception ex) { _logger.LogError("Critical analysis failure", ex); }
            finally
            {
                _model.IsProcessing = false;
                UpdateManualIconSlot();
                await _progressService.CompleteAsync();
            }
        }

        private async Task EnsureAudioFamiliesMergedAsync(
            PreviewEventModel ev,
            CancellationToken token,
            Action<AudioFamilyModel> onFamilyMerged = null)
        {
            if (onFamilyMerged == null) _progressService.Report(0);
            int completed = 0;
            int total = ev.AudioFamilies.Count;
            await _audioFamilyMergeService.MergeAsync(ev, token, family =>
            {
                if (onFamilyMerged != null) { onFamilyMerged(family); return; }
                completed++;
                double pct = (double)completed / total * 100.0;
                _progressService.Report(pct, $"Merged audio family: {family.Name} ({pct:0}%)");
            }, status => _progressService.SetStatus(status));
        }

        private async Task EnsureAudioFamiliesMergedAsync(
            IReadOnlyList<PreviewEventModel> events,
            CancellationToken token,
            Action<AudioFamilyModel> onFamilyMerged = null)
        {
            var pending = events.Where(_audioFamilyMergeService.IsPending).ToList();
            int total = pending.Sum(ev => ev.AudioFamilies.Count);
            if (total == 0) return;

            int completed = 0;
            _progressService.Report(0);
            await _audioFamilyMergeService.MergeAsync((IReadOnlyList<PreviewEventModel>)pending, token, family =>
            {
                if (onFamilyMerged != null) { onFamilyMerged(family); return; }
                completed++;
                double pct = (double)completed / total * 100.0;
                _progressService.Report(pct, $"Merging audio families: {completed}/{total} ({pct:0}%)");
            }, status => _progressService.SetStatus(status));
        }

        private async void PrepareTranscription_Click(object sender, RoutedEventArgs e)
        {
            if (!_model.CanRunWorkflow) return;
            var eventsToPrepare = _model.GetSelectedVisibleWorkflowEvents().ToList();
            if (eventsToPrepare.Count == 0) return;

            var token = _cancellationService.CreateNewToken();
            _model.IsProcessing = true;
            _logger.LogInfo(">>> STARTING BATCH PREPARATION (STAGE 1)...");

            try
            {
                string selectedLang = AppSettings.Instance.DefaultDictionaryLanguage ?? "EN";
                await Task.Run(async () =>
                {
                    PreparationWorkPlan workPlan = _productionWorkPlanningService.CreatePreparationPlan(eventsToPrepare);
                    var summary = new List<string> { $"{workPlan.TranscriptionWork} audio", $"{workPlan.ImageWork} HUD" };
                    if (workPlan.IconWork > 0) summary.Add($"{workPlan.IconWork} icons");
                    if (workPlan.MergeWork > 0) summary.Add($"{workPlan.MergeWork} merge");
                    _progressService.StartWork($"Preparing: {string.Join(" + ", summary)}", workPlan.TotalWork);

                    await EnsureAudioFamiliesMergedAsync(eventsToPrepare, token, family =>
                        _progressService.Advance(family.AudioFiles.Count, $"Merged audio: {family.Name}"));

                    foreach (var ev in eventsToPrepare)
                    {
                        token.ThrowIfCancellationRequested();
                        _progressService.SetStatus($"Preparing: {ev.FolderName}");

                        if (EventIconResolutionService.RequiresIcon(ev.ParsedData) && string.IsNullOrEmpty(ev.ParsedData.IconPath))
                        {
                            _progressService.SetStatus($"Resolving icon for: {ev.FolderName}");
                            string iconPath = await _eventIconResolutionService.ResolveAsync(ev.ParsedData);
                            if (string.IsNullOrEmpty(iconPath))
                                _logger.LogWarn($"Failed to resolve icon for event '{ev.FolderName}'.");
                            token.ThrowIfCancellationRequested();
                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                ev.ParsedData.IconPath = iconPath;
                                ev.UpdateStatusAfterIconResolution(iconPath);
                            });
                            _progressService.Advance(1, $"Resolved icon: {ev.FolderName}");
                        }

                        if (ev.Status == EventStatuses.NoAudio || ev.Status == EventStatuses.MissingIcon || ev.NeedsMapping || ev.ParsedData == null)
                        {
                            int skipped = workPlan.TranscriptionWorkByEvent[ev] + workPlan.ImageWorkByEvent[ev];
                            if (skipped > 0) _progressService.Advance(skipped, $"Skipped invalid event: {ev.FolderName}");
                            continue;
                        }

                        string dialogue = ev.Dialogue;
                        bool shouldTranscribe = AppSettings.Instance.EnableTranscriptions && ev.AudioFiles.Count > 0 &&
                            (string.IsNullOrEmpty(dialogue) || AppSettings.Instance.ForceBatchRetranscribe);

                        if (shouldTranscribe)
                        {
                            string transcription = await _transcriptionService.TranscribeAudiosAsync(
                                ev.AudioFiles,
                                p => _progressService.SetStatus($"Transcribing: {Path.GetFileName(p)}"),
                                p => _progressService.Advance(1, $"Transcribed: {Path.GetFileName(p)}"),
                                token);
                            token.ThrowIfCancellationRequested();
                            if (!string.IsNullOrEmpty(transcription))
                            {
                                dialogue = transcription;
                                ev.Dialogue = transcription;
                                ev.IsDialogueValidated = false;
                                if (ev.ParsedData != null) ev.ParsedData.Dialogue = transcription;
                                _dialogueService.SetDialogue(selectedLang, ev.FolderName, transcription);
                                _dialogueService.SetDialogueValidation(selectedLang, ev.FolderName, false);
                                if (_model.SelectedEvent == ev)
                                    Dispatcher.UIThread.Post(() => QuickEditDialogue.Text = transcription);
                            }
                        }
                        else if (AppSettings.Instance.CleanWhisperHallucinations && !string.IsNullOrEmpty(dialogue))
                        {
                            string cleaned = DialogueService.CleanDialogue(dialogue);
                            if (cleaned != dialogue)
                            {
                                dialogue = cleaned;
                                ev.Dialogue = cleaned;
                                if (ev.ParsedData != null) ev.ParsedData.Dialogue = cleaned;
                                _dialogueService.SetDialogue(selectedLang, ev.FolderName, cleaned);
                                if (_model.SelectedEvent == ev)
                                    Dispatcher.UIThread.Post(() => QuickEditDialogue.Text = cleaned);
                            }
                        }

                        IReadOnlyList<string> imagePaths = await _hudImagePreparationService.PrepareAsync(
                            ev, dialogue, reuseExistingImages: false, cancellationToken: token,
                            status => _progressService.SetStatus(status),
                            (work, status) => _progressService.Advance(work, status));

                        int unusedBudget = workPlan.ImageWorkByEvent[ev] - imagePaths.Count;
                        if (unusedBudget > 0)
                            _progressService.Advance(unusedBudget, $"Completed image set: {ev.FolderName}");

                        token.ThrowIfCancellationRequested();
                        Dispatcher.UIThread.Post(() => ev.MarkReadyAfterProcessing());
                    }
                    _progressService.FinishWork("Preparation complete - opening dialogue editor");
                }, token);

                _logger.LogInfo(">>> BATCH PREPARATION COMPLETE. You can now REVIEW DIALOGUES or RENDER VIDEOS.");
            }
            catch (OperationCanceledException) { HandleCancellation(); }
            catch (Exception ex) { _logger.LogError("Preparation failed", ex); }
            finally
            {
                _model.IsProcessing = false;
                await _progressService.CompleteAsync();
            }

            if (!token.IsCancellationRequested)
                ReviewDialogues_Click(null, null);
        }

        private async void ReviewDialogues_Click(object sender, RoutedEventArgs e)
        {
            if (!_model.IsAnalyzed) return;
            var events = _model.GetSelectedVisibleWorkflowEvents().ToList();
            if (events.Count == 0) return;

            bool hasPendingFamilies = events.Any(ev =>
                AppSettings.Instance.MergeAudioFamilies && ev.AudioFamilies.Count > 0 && !ev.AreAudioFamiliesMerged);
            int pendingSourceAudios = events
                .Where(ev => AppSettings.Instance.MergeAudioFamilies && ev.AudioFamilies.Count > 0 && !ev.AreAudioFamiliesMerged)
                .SelectMany(ev => ev.AudioFamilies)
                .Sum(f => f.AudioFiles.Count);
            bool ownsProcessingState = hasPendingFamilies && !_model.IsProcessing;
            CancellationToken mergeToken = ownsProcessingState ? _cancellationService.CreateNewToken() : CancellationToken.None;

            try
            {
                if (ownsProcessingState)
                {
                    _model.IsProcessing = true;
                    _progressService.StartWork($"Review: merging {pendingSourceAudios} audio", pendingSourceAudios);
                    await EnsureAudioFamiliesMergedAsync(events, mergeToken, family =>
                        _progressService.Advance(family.AudioFiles.Count, $"Merged audio: {family.Name}"));
                    _progressService.FinishWork("Audio families ready - opening dialogue editor");
                    await Task.Delay(200, mergeToken);
                }
                else
                {
                    await EnsureAudioFamiliesMergedAsync(events, mergeToken);
                }
            }
            catch (OperationCanceledException) { HandleCancellation(); return; }
            catch (Exception ex) { _logger.LogError("Failed to prepare audio families for dialogue review", ex); return; }
            finally
            {
                if (ownsProcessingState)
                {
                    _model.IsProcessing = false;
                    await _progressService.CompleteAsync();
                }
            }

            var dialog = new DialogueEditorWindow(
                events,
                _transcriptionService,
                _dialogueService,
                _imageGenerator,
                _videoService,
                AppSettings.Instance.DefaultDictionaryLanguage ?? "EN",
                _model.SelectedEvent);

            var owner = TopLevel.GetTopLevel(this) as Window;
            bool? approved = owner != null ? await dialog.ShowDialog<bool?>(owner) : null;
            if (approved == true)
            {
                _logger.LogInfo("Dialogues reviewed and approved by user.");
                SyncQuickEditFields();
                _ = UpdatePreviewAsync();
            }
        }

        private async void Generate_Click(object sender, RoutedEventArgs e)
        {
            if (!_model.CanRunWorkflow) return;
            var eventsToRender = _model.GetSelectedVisibleWorkflowEvents().ToList();
            if (eventsToRender.Count == 0) return;

            var token = _cancellationService.CreateNewToken();
            _model.IsProcessing = true;
            _logger.LogInfo(">>> STARTING BATCH VIDEO RENDERING (STAGE 2)...");

            try
            {
                await Task.Run(async () =>
                {
                    double silenceDuration = AppSettings.Instance.SilenceDuration;
                    RenderWorkPlan workPlan = _productionWorkPlanningService.CreateRenderPlan(eventsToRender);
                    _progressService.StartWork("Rendering videos", workPlan.TotalWork);

                    await EnsureAudioFamiliesMergedAsync(eventsToRender, token, family =>
                        _progressService.Advance(family.AudioFiles.Count, $"Merged family: {family.Name}"));

                    foreach (var ev in eventsToRender)
                    {
                        token.ThrowIfCancellationRequested();
                        _progressService.SetStatus($"Rendering video: {ev.FolderName}");

                        if (ev.Status == EventStatuses.NoAudio || ev.Status == EventStatuses.MissingIcon ||
                            ev.NeedsMapping || ev.ParsedData == null || ev.AudioFiles.Count == 0)
                            continue;

                        string dialogue = ev.Dialogue;
                        IReadOnlyList<string> imagePaths = await _hudImagePreparationService.PrepareAsync(
                            ev, dialogue, reuseExistingImages: false, cancellationToken: token,
                            status => _progressService.SetStatus(status),
                            (work, status) => _progressService.Advance(work, status));

                        token.ThrowIfCancellationRequested();
                        _progressService.SetStatus($"Compiling video for {ev.FolderName}");

                        string outputVideoDir = Path.Combine(AppConfig.OutputVideosDir, ev.CharacterName);
                        DirectoriesCreator.CreateDirectory(outputVideoDir);
                        string outputPath = Path.Combine(outputVideoDir, ev.FolderName + ".mp4");

                        bool rendered = await _videoService.CreateVideoAsync(
                            imagePaths.ToList(),
                            ev.AudioFiles,
                            outputPath,
                            silenceDuration,
                            dialogue,
                            step => _progressService.Advance(1, $"{step}: {ev.FolderName}"),
                            token);
                        if (!rendered)
                            throw new InvalidOperationException($"Video rendering did not complete for {ev.FolderName}.");
                    }
                    _progressService.FinishWork("Video rendering complete");
                }, token);

                token.ThrowIfCancellationRequested();
                _logger.LogInfo(">>> VIDEO RENDERING COMPLETED.");
            }
            catch (OperationCanceledException) { HandleCancellation(); }
            catch (Exception ex) { _logger.LogError("Rendering failed", ex); }
            finally
            {
                _model.IsProcessing = false;
                await _progressService.CompleteAsync();
            }
        }

        private async void Transcribe_Click(object sender, RoutedEventArgs e)
        {
            if (_model.SelectedEvent == null || _model.SelectedEvent.AudioFiles.Count == 0) return;
            var ev = _model.SelectedEvent;

            _logger.LogInfo($"Starting transcription for: {ev.FolderName}");
            var token = _cancellationService.CreateNewToken();
            _model.IsProcessing = true;
            _progressService.Start($"Transcribing: {ev.FolderName}");

            try
            {
                await EnsureAudioFamiliesMergedAsync(ev, token);
                if (ev.AudioFiles != null && ev.AudioFiles.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    string transcription = await _transcriptionService.TranscribeAudiosAsync(ev.AudioFiles, cancellationToken: token);
                    token.ThrowIfCancellationRequested();
                    if (!string.IsNullOrEmpty(transcription))
                    {
                        ev.Dialogue = transcription;
                        ev.IsDialogueValidated = false;
                        if (ev.ParsedData != null) ev.ParsedData.Dialogue = transcription;
                        ev.MarkImagesDirty();
                        QuickEditDialogue.Text = transcription;
                        string selectedLang = AppSettings.Instance.DefaultDictionaryLanguage ?? "EN";
                        _dialogueService.SetDialogue(selectedLang, ev.FolderName, transcription);
                        _dialogueService.SetDialogueValidation(selectedLang, ev.FolderName, false);
                        _logger.LogInfo($"Successfully transcribed: {transcription}");
                        await UpdatePreviewAsync();
                    }
                    else
                    {
                        _logger.LogWarn("Transcription returned empty or failed.");
                    }
                }
            }
            catch (OperationCanceledException) { HandleCancellation(); }
            catch (Exception ex) { _logger.LogError("Failed to auto-transcribe audio", ex); }
            finally
            {
                _model.IsProcessing = false;
                await _progressService.CompleteAsync();
            }
        }
    }
}
