using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VideoGenerator.Models;
using VideoGenerator.Services;
using VideoGenerator.Utils;
using VideoGenerator.Views.Dialogs;
using VideoGenerator.Views.Helpers;
using VideoGenerator.Views.Models;

namespace VideoGenerator.Views
{
    public partial class BackgroundDesignView : UserControl
    {
        private readonly BackgroundModel _model = new();
        private readonly LocalGameIconManager _iconManager;
        private readonly LocalGameDataRefreshService _gameDataRefresh;
        private readonly ImageGenerator _imageGenerator;

        private CancellationTokenSource _previewCts;
        private long _previewGeneration;
        private bool _splashSearchBusy;
        private string _splashSearchChampion;
        private bool _syncingControls;
        private bool _isMaximized;

        public BackgroundDesignView(
            LocalGameIconManager iconManager,
            ImageGenerator imageGenerator,
            LocalGameDataRefreshService gameDataRefresh)
        {
            InitializeComponent();
            _iconManager = iconManager;
            _imageGenerator = imageGenerator;
            _gameDataRefresh = gameDataRefresh;

            foreach (var family in SixLabors.Fonts.SystemFonts.Families.OrderBy(f => f.Name))
                _model.FontNames.Add(family.Name);

            if (_model.FontNames.Count > 0)
            {
                string savedFont = AppSettings.Instance.SelectedFontName;
                _model.SelectedFontName = !string.IsNullOrEmpty(savedFont) && _model.FontNames.Contains(savedFont)
                    ? savedFont
                    : (_model.FontNames.Contains("Segoe UI") ? "Segoe UI" : _model.FontNames[0]);
            }

            DataContext = _model;

            SyncControlsFromSettings();

            _model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(_model.PreviewText))
                    RequestPreview(debounce: true);
                else if (e.PropertyName == nameof(_model.SelectedFontName))
                {
                    AppSettings.Instance.SelectedFontName = _model.SelectedFontName;
                    RequestPreview(debounce: true);
                }
            };

            AppSettings.Instance.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppSettings.SelectedFontName) &&
                    _model.SelectedFontName != AppSettings.Instance.SelectedFontName)
                {
                    _model.SelectedFontName = AppSettings.Instance.SelectedFontName;
                }
                RequestPreview(debounce: true);
            };

            RequestPreview(debounce: false);
        }

        private void SyncControlsFromSettings()
        {
            _syncingControls = true;
            try
            {
                var s = AppSettings.Instance;
                BrightnessSlider.Value = s.BackgroundBrightness;
                ContrastSlider.Value = s.BackgroundContrast;
                SaturationSlider.Value = s.BackgroundSaturate;
                TextOffsetSlider.Value = s.TextVerticalOffset;
                IconOffsetSlider.Value = s.IconVerticalOffset;
                IconBorderThicknessSlider.Value = s.IconBorderThickness;
                BubbleTextSizeSlider.Value = s.BubbleTextSize;
                BubbleHeightSlider.Value = s.BubbleHeight;
                BubbleWidthSlider.Value = s.BubbleWidth;
                BubbleOpacitySlider.Value = s.BubbleOpacity;
                BubbleVOffsetSlider.Value = s.BubbleVerticalOffset;
                BubbleHOffsetSlider.Value = s.BubbleHorizontalOffset;
                BubbleBorderThicknessSlider.Value = s.BubbleBorderThickness;

                AlignRightRadio.IsChecked = s.IconAlignment.Equals("Right", StringComparison.OrdinalIgnoreCase);
                AlignLeftRadio.IsChecked = !AlignRightRadio.IsChecked.GetValueOrDefault();

                SelectComboByTag(IconBorderColorCombo, s.IconBorderColor);
                SelectComboByTag(BubbleBorderColorCombo, s.BubbleBorderColor);
                UpdateReadouts();
            }
            finally
            {
                _syncingControls = false;
            }
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
            combo.SelectedIndex = 0;
        }

        private void UpdateReadouts()
        {
            BrightnessValueText.Text = $"{BrightnessSlider.Value:0.00}";
            ContrastValueText.Text = $"{ContrastSlider.Value:0.00}";
            SaturationValueText.Text = $"{SaturationSlider.Value:0.00}";
            TextOffsetValueText.Text = $"{TextOffsetSlider.Value:0} px";
            IconOffsetValueText.Text = $"{IconOffsetSlider.Value:0} px";
            IconBorderThickText.Text = $"{IconBorderThicknessSlider.Value:0} px";
            BubbleTextSizeText.Text = $"{BubbleTextSizeSlider.Value:0} px";
            BubbleHeightText.Text = $"{BubbleHeightSlider.Value:0} px";
            BubbleWidthText.Text = $"{BubbleWidthSlider.Value:0} px";
            BubbleOpacityText.Text = $"{BubbleOpacitySlider.Value * 100:0}%";
            BubbleVOffsetText.Text = $"{BubbleVOffsetSlider.Value:0} px";
            BubbleHOffsetText.Text = $"{BubbleHOffsetSlider.Value:0} px";
            BubbleBorderThickText.Text = $"{BubbleBorderThicknessSlider.Value:0} px";
        }

        private void GradingSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_syncingControls) return;
            AppSettings.Instance.BackgroundBrightness = (float)BrightnessSlider.Value;
            AppSettings.Instance.BackgroundContrast = (float)ContrastSlider.Value;
            AppSettings.Instance.BackgroundSaturate = (float)SaturationSlider.Value;
            UpdateReadouts();
        }

        private void HudSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_syncingControls) return;
            AppSettings.Instance.TextVerticalOffset = (float)TextOffsetSlider.Value;
            AppSettings.Instance.IconVerticalOffset = (float)IconOffsetSlider.Value;
            AppSettings.Instance.IconBorderThickness = (float)Math.Round(IconBorderThicknessSlider.Value);
            UpdateReadouts();
        }

        private void BubbleSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_syncingControls) return;
            AppSettings.Instance.BubbleTextSize = (float)BubbleTextSizeSlider.Value;
            AppSettings.Instance.BubbleHeight = (float)BubbleHeightSlider.Value;
            AppSettings.Instance.BubbleWidth = (float)BubbleWidthSlider.Value;
            AppSettings.Instance.BubbleOpacity = (float)BubbleOpacitySlider.Value;
            AppSettings.Instance.BubbleVerticalOffset = (float)BubbleVOffsetSlider.Value;
            AppSettings.Instance.BubbleHorizontalOffset = (float)BubbleHOffsetSlider.Value;
            AppSettings.Instance.BubbleBorderThickness = (float)Math.Round(BubbleBorderThicknessSlider.Value);
            UpdateReadouts();
        }

        private void IconAlign_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncingControls) return;
            AppSettings.Instance.IconAlignment = AlignRightRadio.IsChecked == true ? "Right" : "Left";
        }

        private void BorderColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingControls) return;
            if (IconBorderColorCombo.SelectedItem is ComboBoxItem iconItem && iconItem.Tag is string iconColor)
                AppSettings.Instance.IconBorderColor = iconColor;
            if (BubbleBorderColorCombo.SelectedItem is ComboBoxItem bubbleItem && bubbleItem.Tag is string bubbleColor)
                AppSettings.Instance.BubbleBorderColor = bubbleColor;
        }

        private async void SelectBackground_Click(object sender, RoutedEventArgs e)
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null) return;

            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select Background Image",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Images") { Patterns = new[] { "*.jpg", "*.jpeg", "*.png", "*.bmp" } }
                }
            });

            if (files.Count > 0)
            {
                string path = files[0].TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(path))
                {
                    AppSettings.Instance.CustomBackgroundPath = path;
                    RequestPreview(debounce: false);
                }
            }
        }

        private void RemoveBackground_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.Instance.CustomBackgroundPath = null;
            RequestPreview(debounce: false);
        }

        private void SplashSearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) SearchSplash_Click(sender, new RoutedEventArgs());
        }

        private void SplashSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SplashResultsPanel.IsVisible = false;
            SplashSearchStatusText.IsVisible = false;
        }

        private async void SearchSplash_Click(object sender, RoutedEventArgs e)
        {
            if (_splashSearchBusy) return;
            SplashResultsPanel.IsVisible = false;

            if (!LeagueSplashQueryParser.TryParse(SplashSearchBox.Text, out var query))
            {
                SetSplashStatus("Enter a champion (Aatrox), a skin (Aatrox_1 or Aatrox1), or several skins (Aatrox1,2).");
                return;
            }

            _splashSearchBusy = true;
            SplashSearchButton.IsEnabled = false;
            SplashSearchBox.IsEnabled = false;
            SetSplashStatus("Checking installed game artwork…");

            try
            {
                await _gameDataRefresh.RefreshAsync();

                if (query.SkinIds.Count == 1 && await ApplySplashAsync(query.Champion, query.SkinIds[0]))
                    return;

                IReadOnlyList<LocalGameIconManager.LocalSplashSkin> available =
                    await _iconManager.GetAvailableSplashSkinsAsync(query.Champion);
                if (available.Count == 0)
                {
                    SetSplashStatus("No splash artwork for this champion was found in installed WADs. Check Settings → General.");
                    return;
                }

                if (query.HasSkinIds)
                    available = available.Where(skin => query.SkinIds.Contains(skin.SkinId)).ToArray();

                if (available.Count == 0)
                {
                    SetSplashStatus("Those skin numbers do not have a local splash in this installation.");
                    return;
                }

                _splashSearchChampion = query.Champion;
                SplashResultsList.SelectedItem = null;
                SplashResultsList.ItemsSource = available;
                SplashResultsPanel.IsVisible = true;
                SetSplashStatus($"Select a skin ({available.Count} available).");
            }
            catch
            {
                SetSplashStatus("Unable to read local WAD splash catalog. Check Settings → General.");
            }
            finally
            {
                _splashSearchBusy = false;
                SplashSearchButton.IsEnabled = true;
                SplashSearchBox.IsEnabled = true;
            }
        }

        private async void SplashResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_splashSearchBusy || SplashResultsList.SelectedItem is not LocalGameIconManager.LocalSplashSkin option)
                return;

            SplashResultsList.SelectedItem = null;
            _splashSearchBusy = true;
            SplashSearchButton.IsEnabled = false;
            SplashSearchBox.IsEnabled = false;
            SetSplashStatus($"Loading skin {option.SkinId}…");
            try
            {
                if (!await ApplySplashAsync(_splashSearchChampion, option.SkinId))
                    SetSplashStatus("Selected splash could not be decoded from the installed WAD.");
            }
            finally
            {
                _splashSearchBusy = false;
                SplashSearchButton.IsEnabled = true;
                SplashSearchBox.IsEnabled = true;
            }
        }

        private async Task<bool> ApplySplashAsync(string champion, int skinId)
        {
            string path = await _iconManager.FindSplashAsync(champion, skinId);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            AppSettings.Instance.CustomBackgroundPath = path;
            SplashResultsPanel.IsVisible = false;
            SetSplashStatus($"Applied {champion} skin {skinId} from local WAD files.");
            RequestPreview(debounce: false);
            return true;
        }

        private void SetSplashStatus(string message)
        {
            SplashSearchStatusText.Text = message;
            SplashSearchStatusText.IsVisible = !string.IsNullOrWhiteSpace(message);
        }

        private void RequestPreview(bool debounce)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => RequestPreview(debounce));
                return;
            }

            _previewCts?.Cancel();
            var cts = new CancellationTokenSource();
            _previewCts = cts;
            long generation = ++_previewGeneration;
            _ = GeneratePreviewAsync(generation, cts, debounce);
        }

        private async Task GeneratePreviewAsync(long generation, CancellationTokenSource cts, bool debounce)
        {
            CancellationToken token = cts.Token;
            try
            {
                if (debounce) await Task.Delay(50, token);
                token.ThrowIfCancellationRequested();

                string previewIconPath = null;
                try { previewIconPath = PreviewIconArtwork.EnsureCreated(AppConfig.PreviewDialogueIconPath); } catch { }

                var mockEvent = new ParsedEvent
                {
                    DisplayText = _model.PreviewText,
                    IconType = "champion",
                    IconLookupName = "Design Preview",
                    IconPath = previewIconPath,
                    Dialogue = "This is a dialogue preview. Adjust the bubble to suit your video."
                };

                byte[] imageBytes = await Task.Run(() =>
                    _imageGenerator.CreateImageBytesAsync(
                        mockEvent, _model.SelectedFontName, AppSettings.Instance.CustomBackgroundPath,
                        AppSettings.Instance.TextVerticalOffset, token), token);

                if (imageBytes != null && !token.IsCancellationRequested && generation == _previewGeneration)
                {
                    using var ms = new MemoryStream(imageBytes);
                    var bitmap = new Bitmap(ms);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!token.IsCancellationRequested && generation == _previewGeneration)
                            _model.PreviewImage = bitmap;
                    });
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch { }
            finally
            {
                if (ReferenceEquals(_previewCts, cts)) _previewCts = null;
                cts.Dispose();
            }
        }

        private void RenderCanvas_PointerPressed(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _isMaximized = !_isMaximized;
            RootGrid.ColumnDefinitions[0].Width = _isMaximized ? new GridLength(0) : new GridLength(360);
            RootGrid.ColumnDefinitions[1].Width = _isMaximized ? new GridLength(0) : new GridLength(10);
            InspectorPanel.IsVisible = !_isMaximized;
        }

        private async void ResetDefaults_Click(object sender, RoutedEventArgs e)
        {
            var result = await ModernMessageBox.ShowAsync(
                "Are you sure you want to reset all visual layout parameters to their default values?",
                "Reset Defaults",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes) return;

            var s = AppSettings.Instance;
            s.TextVerticalOffset = -8f;
            s.BackgroundBrightness = 1.0f;
            s.BackgroundContrast = 1.0f;
            s.BackgroundSaturate = 1.0f;
            s.IconVerticalOffset = 0f;
            s.IconAlignment = "Left";
            s.SelectedFontName = "Segoe UI";
            s.BubbleTextSize = 22f;
            s.BubbleHeight = 120f;
            s.BubbleOpacity = 0.85f;
            s.BubbleVerticalOffset = 0f;
            s.BubbleWidth = 900f;
            s.BubbleHorizontalOffset = 0f;
            s.BubbleBorderColor = "#C89B3C";
            s.IconBorderColor = "#C89B3C";
            s.IconBorderThickness = 2f;
            s.BubbleBorderThickness = 2f;

            _model.SelectedFontName = "Segoe UI";
            SyncControlsFromSettings();
            RequestPreview(debounce: false);
        }
    }
}
