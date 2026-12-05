using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using VideoGenerator.Services;
using VideoGenerator.Views.Models;

namespace VideoGenerator.Views.Dialogs
{
    public class DialoguePartItem : ObservableObject
    {
        public string AudioFilePath { get; set; }
        public string PartName => Path.GetFileName(AudioFilePath);

        private string _dialogue;
        public string Dialogue
        {
            get => _dialogue;
            set => SetProperty(ref _dialogue, value);
        }

        private bool _isValidated;
        public bool IsValidated
        {
            get => _isValidated;
            set => SetProperty(ref _isValidated, value);
        }
    }

    public partial class DialogueEditorWindow : Window, INotifyPropertyChanged
    {
        private readonly TranscriptionService _transcriptionService;
        private readonly DialogueService _dialogueService;
        private readonly ImageGenerator _imageGenerator;
        private readonly VideoService _videoService;
        private readonly AudioPlaybackService _audioPlayer;
        private readonly string _language;

        private string _currentlyPlayingFile;
        private Button _currentlyPlayingButton;

        public new event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string propertyName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        public ObservableCollection<PreviewEventModel> Events { get; } = new();
        public ObservableCollection<PreviewEventModel> FilteredEvents { get; } = new();
        public ObservableCollection<DialoguePartItem> CurrentParts { get; } = new();

        private PreviewEventModel _selectedEvent;
        public PreviewEventModel SelectedEvent
        {
            get => _selectedEvent;
            set
            {
                if (_selectedEvent != value)
                {
                    _selectedEvent = value;
                    OnPropertyChanged(nameof(SelectedEvent));
                    UpdateNavigationStates();
                }
            }
        }

        private string _selectedFilter = "ALL";
        public string SelectedFilter
        {
            get => _selectedFilter;
            set
            {
                if (_selectedFilter != value)
                {
                    _selectedFilter = value;
                    OnPropertyChanged(nameof(SelectedFilter));
                    ApplyFilter();
                }
            }
        }

        public int ValidatedCount => Events.Count(e => e.IsDialogueValidated);
        public int TotalCount => Events.Count;
        public int PendingCount => Events.Count(e => !e.IsDialogueValidated);
        public bool IsAllBatchValidated => TotalCount > 0 && ValidatedCount == TotalCount;
        public string ValidationProgressText => $"{ValidatedCount}/{TotalCount} VALIDATED";
        public string AllFilterLabel => $"ALL ({TotalCount})";
        public string PendingFilterLabel => $"PENDING ({PendingCount})";
        public string BatchReviewStatusText => IsAllBatchValidated
            ? $"All {TotalCount} events are validated. Ready to finish."
            : $"{ValidatedCount} of {TotalCount} events validated ({PendingCount} pending).";

        private bool _hasPreviousEvent;
        public bool HasPreviousEvent
        {
            get => _hasPreviousEvent;
            private set { if (_hasPreviousEvent != value) { _hasPreviousEvent = value; OnPropertyChanged(nameof(HasPreviousEvent)); } }
        }

        private bool _hasNextEvent;
        public bool HasNextEvent
        {
            get => _hasNextEvent;
            private set { if (_hasNextEvent != value) { _hasNextEvent = value; OnPropertyChanged(nameof(HasNextEvent)); } }
        }

        public bool HasPendingEvent => PendingCount > 0;

        public DialogueEditorWindow()
        {
            InitializeComponent();
        }

        public DialogueEditorWindow(
            IEnumerable<PreviewEventModel> events,
            TranscriptionService transcriptionService,
            DialogueService dialogueService,
            ImageGenerator imageGenerator,
            VideoService videoService,
            string language,
            PreviewEventModel initialSelectedEvent = null)
        {
            InitializeComponent();

            _transcriptionService = transcriptionService;
            _dialogueService = dialogueService;
            _imageGenerator = imageGenerator;
            _videoService = videoService;
            _language = language ?? "EN";
            _audioPlayer = new AudioPlaybackService(_videoService);
            _audioPlayer.PlaybackEnded += () => Dispatcher.UIThread.Post(StopAudio);

            DataContext = this;

            foreach (var ev in events)
            {
                ev.IsDialogueValidated = _dialogueService.IsDialogueValidated(_language, ev.FolderName);
                Events.Add(ev);
            }

            ApplyFilter();

            if (initialSelectedEvent != null)
            {
                var match = Events.FirstOrDefault(ev => ev.FolderName == initialSelectedEvent.FolderName);
                if (match != null)
                {
                    EventsListBox.SelectedItem = match;
                    EventsListBox.ScrollIntoView(match);
                }
                else if (FilteredEvents.Count > 0)
                {
                    EventsListBox.SelectedIndex = 0;
                }
            }
            else if (FilteredEvents.Count > 0)
            {
                EventsListBox.SelectedIndex = 0;
            }

            UpdateValidationCounters();
            Closed += (_, _) => _audioPlayer.Dispose();
        }

        private void UpdateValidationCounters()
        {
            OnPropertyChanged(nameof(ValidatedCount));
            OnPropertyChanged(nameof(TotalCount));
            OnPropertyChanged(nameof(PendingCount));
            OnPropertyChanged(nameof(IsAllBatchValidated));
            OnPropertyChanged(nameof(ValidationProgressText));
            OnPropertyChanged(nameof(AllFilterLabel));
            OnPropertyChanged(nameof(PendingFilterLabel));
            OnPropertyChanged(nameof(BatchReviewStatusText));
            OnPropertyChanged(nameof(HasPendingEvent));

            if (IsAllBatchValidated)
            {
                ValidationBadgeBorder.Background = new SolidColorBrush(Color.Parse("#0B2E22"));
                ValidationBadgeBorder.BorderBrush = new SolidColorBrush(Color.Parse("#10B981"));
                ValidationBadgeText.Foreground = new SolidColorBrush(Color.Parse("#34D399"));
            }
            else
            {
                ValidationBadgeBorder.Background = new SolidColorBrush(Color.Parse("#13233A"));
                ValidationBadgeBorder.BorderBrush = new SolidColorBrush(Color.Parse("#1E3A5F"));
                ValidationBadgeText.Foreground = new SolidColorBrush(Color.Parse("#38BDF8"));
            }

            ValidateEventButton.Content = SelectedEvent?.IsDialogueValidated == true ? "✓ Event Validated" : "Validate Event";
            UpdateNavigationStates();
        }

        private void UpdateNavigationStates()
        {
            if (SelectedEvent == null || FilteredEvents.Count == 0)
            {
                HasPreviousEvent = false;
                HasNextEvent = false;
                return;
            }

            int idx = FilteredEvents.IndexOf(SelectedEvent);
            HasPreviousEvent = idx > 0;
            HasNextEvent = idx >= 0 && idx < FilteredEvents.Count - 1;
        }

        private void AllFilter_Click(object sender, RoutedEventArgs e)
        {
            AllFilterBtn.Classes.Add("active");
            PendingFilterBtn.Classes.Remove("active");
            SelectedFilter = "ALL";
        }

        private void PendingFilter_Click(object sender, RoutedEventArgs e)
        {
            PendingFilterBtn.Classes.Add("active");
            AllFilterBtn.Classes.Remove("active");
            SelectedFilter = "PENDING";
        }

        private void ApplyFilter()
        {
            var currentSelected = SelectedEvent;
            FilteredEvents.Clear();

            var matches = _selectedFilter == "PENDING"
                ? Events.Where(e => !e.IsDialogueValidated)
                : Events;
            foreach (var ev in matches) FilteredEvents.Add(ev);

            if (currentSelected != null && FilteredEvents.Contains(currentSelected))
                EventsListBox.SelectedItem = currentSelected;
            else if (FilteredEvents.Count > 0)
                EventsListBox.SelectedIndex = 0;
            else
            {
                SelectedEvent = null;
                CurrentParts.Clear();
            }

            UpdateNavigationStates();
        }

        private void EventsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            StopAudio();

            if (e.RemovedItems != null && e.RemovedItems.Count > 0 && e.RemovedItems[0] is PreviewEventModel oldEv)
            {
                SaveEventEditsInternal(oldEv, regenerateImages: false);
            }

            if (EventsListBox.SelectedItem is PreviewEventModel newEv)
            {
                SelectedEvent = newEv;
                LoadEventParts(newEv);
            }
            else
            {
                SelectedEvent = null;
                CurrentParts.Clear();
            }

            UpdateValidationCounters();
        }

        private void LoadEventParts(PreviewEventModel ev)
        {
            foreach (var part in CurrentParts)
                part.PropertyChanged -= DialoguePartItem_PropertyChanged;

            CurrentParts.Clear();
            if (ev.AudioFiles == null || ev.AudioFiles.Count == 0) return;

            var parts = (ev.Dialogue ?? string.Empty)
                .Split(new[] { "||" }, StringSplitOptions.None)
                .Select(p => p.Trim())
                .ToList();

            for (int i = 0; i < ev.AudioFiles.Count; i++)
            {
                var partItem = new DialoguePartItem
                {
                    AudioFilePath = ev.AudioFiles[i],
                    Dialogue = i < parts.Count ? parts[i] : string.Empty,
                    IsValidated = ev.IsDialogueValidated
                };
                partItem.PropertyChanged += DialoguePartItem_PropertyChanged;
                CurrentParts.Add(partItem);
            }
        }

        private void DialoguePartItem_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DialoguePartItem.IsValidated))
                OnPartValidationChanged();
        }

        private void PartValidatedCheckBox_Click(object sender, RoutedEventArgs e) => OnPartValidationChanged();

        private void OnPartValidationChanged()
        {
            if (SelectedEvent == null || CurrentParts.Count == 0) return;
            bool allValidated = CurrentParts.All(p => p.IsValidated);
            SelectedEvent.IsDialogueValidated = allValidated;
            _dialogueService.SetDialogueValidation(_language, SelectedEvent.FolderName, allValidated);
            UpdateValidationCounters();
        }

        private void ValidateCurrentEvent_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedEvent == null || CurrentParts.Count == 0) return;
            bool targetState = !CurrentParts.All(p => p.IsValidated);
            foreach (var part in CurrentParts) part.IsValidated = targetState;
            SelectedEvent.IsDialogueValidated = targetState;
            _dialogueService.SetDialogueValidation(_language, SelectedEvent.FolderName, targetState);
            UpdateValidationCounters();
        }

        private void PrevEvent_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedEvent == null) return;
            SaveEventEditsInternal(SelectedEvent, regenerateImages: false);
            int idx = FilteredEvents.IndexOf(SelectedEvent);
            if (idx > 0)
            {
                EventsListBox.SelectedIndex = idx - 1;
                EventsListBox.ScrollIntoView(EventsListBox.SelectedItem);
            }
        }

        private void NextEvent_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedEvent == null) return;
            SaveEventEditsInternal(SelectedEvent, regenerateImages: false);
            int idx = FilteredEvents.IndexOf(SelectedEvent);
            if (idx >= 0 && idx < FilteredEvents.Count - 1)
            {
                EventsListBox.SelectedIndex = idx + 1;
                EventsListBox.ScrollIntoView(EventsListBox.SelectedItem);
            }
        }

        private async void NextPending_Click(object sender, RoutedEventArgs e)
        {
            await NavigateNextPendingAsync();
        }

        private async Task NavigateNextPendingAsync()
        {
            if (SelectedEvent != null)
                SaveEventEditsInternal(SelectedEvent, regenerateImages: false);
            if (Events.Count == 0) return;

            int currentIdx = SelectedEvent != null ? Events.IndexOf(SelectedEvent) : -1;
            PreviewEventModel nextPending = null;
            for (int i = currentIdx + 1; i < Events.Count; i++)
                if (!Events[i].IsDialogueValidated) { nextPending = Events[i]; break; }
            if (nextPending == null)
            {
                for (int i = 0; i <= currentIdx && i < Events.Count; i++)
                    if (!Events[i].IsDialogueValidated) { nextPending = Events[i]; break; }
            }

            if (nextPending != null)
            {
                if (_selectedFilter == "PENDING" && !FilteredEvents.Contains(nextPending))
                    ApplyFilter();
                EventsListBox.SelectedItem = nextPending;
                EventsListBox.ScrollIntoView(nextPending);
            }
            else
            {
                await ModernMessageBox.ShowAsync("All events in the queue have been validated!", "Review Complete",
                    MessageBoxButton.OK, MessageBoxImage.Information, owner: this);
            }
        }

        private async void PlayPartAudio_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not DialoguePartItem part) return;
            string file = part.AudioFilePath;
            if (!File.Exists(file)) return;

            if (_currentlyPlayingFile == file)
            {
                StopAudio();
                return;
            }

            StopAudio();
            btn.IsEnabled = false;
            try
            {
                await _audioPlayer.PlayFileAsync(file);
                _currentlyPlayingFile = file;
                _currentlyPlayingButton = btn;
                btn.Content = "■ Stop";
            }
            catch (Exception ex)
            {
                await ModernMessageBox.ShowAsync($"Failed to play audio: {ex.Message}", "Playback Error",
                    MessageBoxButton.OK, MessageBoxImage.Error, owner: this);
            }
            finally
            {
                btn.IsEnabled = true;
            }
        }

        private void StopAudio()
        {
            _audioPlayer.Stop();
            if (_currentlyPlayingButton != null)
                _currentlyPlayingButton.Content = "▶ Play";
            _currentlyPlayingFile = null;
            _currentlyPlayingButton = null;
        }

        private async void TranscribeCurrentEvent_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedEvent == null || SelectedEvent.AudioFiles.Count == 0) return;
            var btn = sender as Button;
            if (btn != null) btn.IsEnabled = false;

            try
            {
                string transcription = await _transcriptionService.TranscribeAudiosAsync(SelectedEvent.AudioFiles);
                if (!string.IsNullOrEmpty(transcription))
                {
                    SelectedEvent.Dialogue = transcription;
                    LoadEventParts(SelectedEvent);
                }
            }
            catch (Exception ex)
            {
                await ModernMessageBox.ShowAsync($"Transcription failed: {ex.Message}", "Transcription Error",
                    MessageBoxButton.OK, MessageBoxImage.Error, owner: this);
            }
            finally
            {
                if (btn != null) btn.IsEnabled = true;
            }
        }

        private async void ApplyEventChanges_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedEvent == null) return;
            await SaveEventEditsInternalAsync(SelectedEvent, regenerateImages: true);
            await ModernMessageBox.ShowAsync("Event dialogue updated and frames generated successfully!", "Changes Applied",
                MessageBoxButton.OK, MessageBoxImage.Information, owner: this);
        }

        private void SaveEventEditsInternal(PreviewEventModel ev, bool regenerateImages)
        {
            if (ev == null || CurrentParts.Count == 0) return;
            var segments = CurrentParts.Select(p => p.Dialogue?.Trim() ?? string.Empty).ToList();
            string combined = segments.All(string.IsNullOrWhiteSpace) ? string.Empty : string.Join(" || ", segments);

            ev.Dialogue = combined;
            if (ev.ParsedData != null) ev.ParsedData.Dialogue = combined;
            _dialogueService.SetDialogue(_language, ev.FolderName, combined);

            bool allValidated = CurrentParts.All(p => p.IsValidated);
            ev.IsDialogueValidated = allValidated;
            _dialogueService.SetDialogueValidation(_language, ev.FolderName, allValidated);

            if (regenerateImages) ev.MarkImagesDirty();
        }

        private async Task SaveEventEditsInternalAsync(PreviewEventModel ev, bool regenerateImages)
        {
            if (ev == null) return;
            SaveEventEditsInternal(ev, regenerateImages);

            if (regenerateImages && ev.ParsedData != null)
            {
                try
                {
                    string combined = ev.Dialogue ?? string.Empty;
                    var dialogueParts = combined.Split(new[] { "||" }, StringSplitOptions.None).Select(s => s.Trim()).ToArray();
                    if (dialogueParts.Length > 1 && ev.AudioFiles.Count > 1)
                    {
                        for (int i = 0; i < ev.AudioFiles.Count; i++)
                        {
                            string partDialogue = i < dialogueParts.Length ? dialogueParts[i] : string.Empty;
                            string oldDialogue = ev.ParsedData.Dialogue;
                            ev.ParsedData.Dialogue = partDialogue;
                            await _imageGenerator.CreateImageAsync(
                                ev.ParsedData, AppSettings.Instance.SelectedFontName, AppSettings.Instance.CustomBackgroundPath,
                                AppSettings.Instance.TextVerticalOffset, $"part_{i}", ev.CharacterName);
                            ev.ParsedData.Dialogue = oldDialogue;
                        }
                    }
                    else
                    {
                        await _imageGenerator.CreateImageAsync(
                            ev.ParsedData, AppSettings.Instance.SelectedFontName, AppSettings.Instance.CustomBackgroundPath,
                            AppSettings.Instance.TextVerticalOffset, string.Empty, ev.CharacterName);
                    }

                    ev.MarkReadyAfterProcessing();
                    ev.MarkImagesReady();
                }
                catch (Exception ex)
                {
                    await ModernMessageBox.ShowAsync($"Failed to regenerate preview frames: {ex.Message}", "Warning",
                        MessageBoxButton.OK, MessageBoxImage.Warning, owner: this);
                }
            }
            UpdateValidationCounters();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Close(false);
        }

        private async void Done_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedEvent != null)
                SaveEventEditsInternal(SelectedEvent, regenerateImages: false);

            int unvalidated = Events.Count(ev => !ev.IsDialogueValidated);
            if (unvalidated > 0)
            {
                var result = await ModernMessageBox.ShowAsync(
                    $"There are {unvalidated} event(s) with unvalidated segments in this batch.\n\n" +
                    "• Validate All: Mark all remaining events as validated and finish.\n" +
                    "• Keep Unvalidated: Save and finish keeping current unvalidated statuses.\n" +
                    "• Review Pending: Return to editor and navigate to next pending event.",
                    "Unvalidated Events Warning",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question,
                    owner: this,
                    primaryButtonText: "VALIDATE ALL",
                    secondaryButtonText: "KEEP UNVALIDATED",
                    tertiaryButtonText: "REVIEW PENDING");

                if (result == MessageBoxResult.Yes)
                {
                    foreach (var ev in Events)
                    {
                        ev.IsDialogueValidated = true;
                        _dialogueService.SetDialogueValidation(_language, ev.FolderName, true);
                    }
                }
                else if (result == MessageBoxResult.Cancel)
                {
                    await NavigateNextPendingAsync();
                    return;
                }
            }

            Close(true);
        }
    }
}
