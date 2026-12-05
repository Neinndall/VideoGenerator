using Avalonia.Controls;
using Avalonia.Interactivity;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using VideoGenerator.Services;
using VideoGenerator.Views.Dialogs;
using VideoGenerator.Views.Models;

namespace VideoGenerator.Views
{
    public partial class TranslationsView : UserControl
    {
        private readonly TranslationsModel _model = new();
        private readonly TranslationService _translationService;
        private readonly RuleManager _ruleManager;
        private bool _suppressFilter;

        public TranslationsView(TranslationService translationService, RuleManager ruleManager)
        {
            InitializeComponent();
            _translationService = translationService;
            _ruleManager = ruleManager;
            DataContext = _model;

            _model.PropertyChanged += (_, e) =>
            {
                if (!_suppressFilter && e.PropertyName is nameof(_model.SelectedLanguage) or nameof(_model.SearchQuery))
                    ApplyFilter();
            };

            Loaded += (_, _) => LoadEntriesAsync();
        }

        private async void LoadEntriesAsync()
        {
            _model.AllEntries.Clear();
            try
            {
                _model.IsLoading = true;
                _model.StatusMessage = "Loading dictionary...";

                var data = await Task.Run(() =>
                {
                    string rawJson = _translationService.GetRawJson();
                    return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(rawJson);
                });

                _suppressFilter = true;
                try
                {
                    _model.SelectedLanguage = null;
                    _model.AvailableLanguages.Clear();
                    _model.AvailableLanguages.Add("ALL");

                    if (data != null)
                    {
                        foreach (var langPair in data)
                        {
                            if (!_model.AvailableLanguages.Contains(langPair.Key))
                                _model.AvailableLanguages.Add(langPair.Key);

                            foreach (var keyPair in langPair.Value)
                            {
                                _model.AllEntries.Add(new TranslationEntry
                                {
                                    Language = langPair.Key,
                                    Key = keyPair.Key,
                                    Value = keyPair.Value
                                });
                            }
                        }
                    }

                    string defaultLang = AppSettings.Instance.DefaultDictionaryLanguage;
                    string targetLang = _model.AvailableLanguages.Contains(defaultLang) ? defaultLang : "ALL";
                    _model.SelectedLanguage = targetLang;
                    LanguageFilterBox.SelectedItem = targetLang;
                }
                finally
                {
                    _suppressFilter = false;
                }

                ApplyFilter();
                _model.StatusMessage = $"✓ Loaded {_model.AllEntries.Count} entries.";
            }
            catch (Exception ex)
            {
                _model.StatusMessage = $"Failed to load: {ex.Message}";
            }
            finally
            {
                _model.IsLoading = false;
            }
        }

        private void ApplyFilter()
        {
            string query = _model.SearchQuery?.ToLowerInvariant() ?? string.Empty;
            string lang = _model.SelectedLanguage ?? "ALL";

            var filtered = _model.AllEntries.Where(e =>
                (lang == "ALL" || e.Language == lang) &&
                (string.IsNullOrEmpty(query) ||
                 (e.Key?.ToLowerInvariant().Contains(query) ?? false) ||
                 (e.Value?.ToLowerInvariant().Contains(query) ?? false))
            ).ToList();

            _model.FilteredEntries.Clear();
            foreach (var entry in filtered) _model.FilteredEntries.Add(entry);
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dict = new Dictionary<string, Dictionary<string, string>>();
                var seenKeys = new HashSet<string>();

                foreach (var entry in _model.AllEntries)
                {
                    if (string.IsNullOrWhiteSpace(entry.Language) || string.IsNullOrWhiteSpace(entry.Key))
                        continue;

                    string comboKey = $"{entry.Language.ToUpperInvariant()}_{entry.Key.ToLowerInvariant()}";
                    if (!seenKeys.Add(comboKey))
                    {
                        await ModernMessageBox.ShowAsync(
                            $"Duplicate entry detected: key '{entry.Key}' is defined multiple times for language '{entry.Language}'.",
                            "Duplicate Entry", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    if (!dict.ContainsKey(entry.Language))
                        dict[entry.Language] = new Dictionary<string, string>();
                    dict[entry.Language][entry.Key] = entry.Value ?? string.Empty;
                }

                string newJson = JsonSerializer.Serialize(dict, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
                _translationService.SaveRawJson(newJson);
                _model.StatusMessage = "✓ Dictionary saved successfully.";
            }
            catch (Exception ex)
            {
                _model.StatusMessage = $"✗ Save failed: {ex.Message}";
            }
        }

        private void AddNew_Click(object sender, RoutedEventArgs e)
        {
            string lang = _model.SelectedLanguage == "ALL" ? "EN" : _model.SelectedLanguage;
            var newEntry = new TranslationEntry { Language = lang, Key = "new_event", Value = "New Text" };
            _model.AllEntries.Insert(0, newEntry);
            ApplyFilter();
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is TranslationEntry entry)
            {
                _model.AllEntries.Remove(entry);
                _model.FilteredEntries.Remove(entry);
            }
        }
    }
}
