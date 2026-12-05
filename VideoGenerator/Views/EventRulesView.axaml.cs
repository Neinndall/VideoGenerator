using Avalonia.Controls;
using Avalonia.Interactivity;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using VideoGenerator.Models;
using VideoGenerator.Services;
using VideoGenerator.Utils;
using VideoGenerator.Views.Dialogs;
using VideoGenerator.Views.Models;

namespace VideoGenerator.Views
{
    public partial class EventRulesView : UserControl
    {
        private readonly RuleManager _ruleManager;
        private readonly GroupManager _groupManager;
        private readonly AliasManager _aliasManager;
        private readonly TranslationService _translationService;
        private readonly DataFetcher _dataFetcher;

        private EventRule _editingRule;
        private bool _isPopulatingRule;
        private bool _monsterCatalogWritable = true;
        private string _monsterRevisionAtLoad;
        private bool _structureCatalogWritable = true;
        private string _structureRevisionAtLoad;

        public RuleManager RuleManager => _ruleManager;
        public GroupManager GroupManager => _groupManager;
        public AliasManager AliasManager => _aliasManager;
        public ObservableCollection<EventRule> FilteredRules { get; } = new();
        public ObservableCollection<MonsterCatalogRow> MonsterList { get; } = new();
        public ObservableCollection<StructureCatalogRow> StructureList { get; } = new();

        public EventRulesView(
            RuleManager ruleManager,
            GroupManager groupManager,
            AliasManager aliasManager,
            TranslationService translationService,
            DataFetcher dataFetcher)
        {
            InitializeComponent();
            _ruleManager = ruleManager;
            _groupManager = groupManager;
            _aliasManager = aliasManager;
            _translationService = translationService;
            _dataFetcher = dataFetcher;

            DataContext = this;

            RuleSectionBox.SelectedIndex = 8; // OTHER
            RuleTypeBox.SelectedIndex = 0;
            IconTypeBox.SelectedIndex = 0;
            RuleRepositoryFilterBox.SelectedIndex = 0;
            GroupCategoryBox.SelectedIndex = 0;
            NewStructureTargetBox.SelectedIndex = 0;

            RefreshRulesList();
            LoadMonsters();
            LoadStructures();
        }

        private void RefreshRulesList()
        {
            string category = (RuleRepositoryFilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "ALL";
            string query = RuleSearchBox?.Text?.Trim() ?? string.Empty;

            FilteredRules.Clear();
            foreach (var r in _ruleManager.Rules)
            {
                bool catMatch = category == "ALL" || string.Equals(r.Section, category, StringComparison.OrdinalIgnoreCase);
                bool queryMatch = string.IsNullOrEmpty(query) ||
                                  r.Keyword.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                  (r.TranslationKey?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
                if (catMatch && queryMatch) FilteredRules.Add(r);
            }
        }

        private void RuleSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshRulesList();
        private void RuleCategoryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshRulesList();

        private void KeywordBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SuggestCategoryFromKeyword();
            SyncDictKey();
        }

        private void RuleTypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => SyncDictKey();

        private void SyncDictKey()
        {
            if (_isPopulatingRule || _editingRule != null) return;
            string keyword = KeywordBox.Text?.Trim() ?? string.Empty;
            string type = (RuleTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Simple";
            if (string.IsNullOrEmpty(keyword)) { DictKeyBox.Text = string.Empty; return; }
            string prefix = type == "Simple" ? "event_" : "interaction_";
            DictKeyBox.Text = $"{prefix}{keyword.ToLowerInvariant().Replace(" ", "_")}";
        }

        private void SuggestCategoryFromKeyword()
        {
            string keyword = KeywordBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(keyword)) return;
            string suggested = DetectCategory(keyword);
            SelectComboValue(RuleSectionBox, suggested);
        }

        private static string DetectCategory(string keyword)
        {
            string k = keyword.ToLowerInvariant();
            if (k.Contains("ping") || k.Contains("omw") || k.Contains("enemymissing") || k.Contains("caution") || k.Contains("retreat") || k == "mia")
                return "PINGS";
            if (k is "q" or "w" or "e" or "r")
                return "ABILITIES";

            var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["COMBAT"] = new[] { "kill", "death", "dead", "assist", "ace", "slay", "combat", "attack", "killstreak", "multikill", "firstblood", "execute", "shutdown" },
                ["EMOTES"] = new[] { "joke", "taunt", "laugh", "dance", "emote" },
                ["MOVEMENT"] = new[] { "teleport", "recall", "run", "dash", "move", "movespeed", "walk", "blink" },
                ["ITEMS"] = new[] { "item", "buy", "shop", "purchase", "sell", "gold", "spend" },
                ["ABILITIES"] = new[] { "spell", "cast", "hit", "ability", "passive", "skill" },
                ["INTERACTIONS"] = new[] { "encounter", "interact", "skin", "firstencounter", "firstmeet", "banter" },
                ["SYSTEM"] = new[] { "system", "shopopen", "shopclose", "end", "surrender", "start", "lockin", "hud", "menu", "pause" }
            };

            foreach (var pair in map)
                foreach (var token in pair.Value)
                    if (k.Contains(token)) return pair.Key;
            return "OTHER";
        }

        private static void SelectComboValue(ComboBox combo, string value)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                string itemVal = (combo.Items[i] as ComboBoxItem)?.Content?.ToString() ?? combo.Items[i]?.ToString();
                if (string.Equals(itemVal, value, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }

        public void PreFillFromDashboard(string folderName)
        {
            ExitEditMode();
            MappingTabControl.SelectedIndex = 0;
            string clean = folderName ?? string.Empty;
            clean = Regex.Replace(clean, @"^(_)?(Play_vo_|Play_|vo_)([A-Za-z0-9]+?)(Skin\d+)?_", "", RegexOptions.IgnoreCase);
            var match = Regex.Match(clean, @"^([A-Za-z][A-Za-z0-9_]*?)(2D|3D|General|inGeneral|Skin\d+|$)", RegexOptions.IgnoreCase);
            KeywordBox.Text = match.Success ? match.Groups[1].Value.Trim('_') : clean.Trim('_');
            SuggestCategoryFromKeyword();
            IconTypeBox.SelectedIndex = 0;
        }

        private void EditRule_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not EventRule rule) return;
            _editingRule = rule;
            _isPopulatingRule = true;
            try
            {
                KeywordBox.Text = rule.Keyword;
                DictKeyBox.Text = rule.TranslationKey;
                IconLookupBox.Text = rule.IconLookup ?? string.Empty;
                SelectComboValue(RuleSectionBox, rule.Section);
                SelectComboValue(IconTypeBox, rule.IconType);
                SelectComboValue(RuleTypeBox, rule.Type.ToString());
            }
            finally { _isPopulatingRule = false; }

            RuleFormTitle.Text = "Edit behavior rule";
            RuleFormSubtitle.Text = "Update an existing keyword rule and its HUD icon mapping.";
            SaveRuleButton.Content = "Save Changes";
            CancelEditButton.IsVisible = true;
            TranslationComposer.IsVisible = false;
            FormFieldsPanel.IsVisible = true;
        }

        private async void AddRule_Click(object sender, RoutedEventArgs e)
        {
            string keyword = KeywordBox.Text?.Trim() ?? string.Empty;
            string dictKey = DictKeyBox.Text?.Trim() ?? string.Empty;
            string section = (RuleSectionBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "OTHER";
            string iconType = (IconTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "generic";
            if (!Enum.TryParse<RuleType>((RuleTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out var ruleType))
                ruleType = RuleType.Simple;

            if (string.IsNullOrEmpty(keyword))
            {
                await ModernMessageBox.ShowAsync("Keyword is required.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrEmpty(dictKey))
            {
                await ModernMessageBox.ShowAsync("Dictionary key is required.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (_ruleManager.Rules.Any(r => !ReferenceEquals(r, _editingRule) && r.Keyword.Equals(keyword, StringComparison.OrdinalIgnoreCase)))
            {
                await ModernMessageBox.ShowAsync($"A rule with keyword '{keyword}' already exists.", "Duplicate Detected", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (_editingRule != null)
            {
                _editingRule.Keyword = keyword;
                _editingRule.Section = section;
                _editingRule.TranslationKey = dictKey;
                _editingRule.IconType = iconType;
                _editingRule.IconLookup = IconLookupBox.Text?.Trim() ?? string.Empty;
                _editingRule.Type = ruleType;
                _editingRule.ExtractsTarget = ruleType != RuleType.Simple;
                _ruleManager.SaveRules();
                RefreshRulesList();
                ExitEditMode();
                return;
            }

            var newRule = new EventRule
            {
                Keyword = keyword,
                Section = section,
                TranslationKey = dictKey,
                IconType = iconType,
                IconLookup = IconLookupBox.Text?.Trim() ?? string.Empty,
                Type = ruleType,
                ExtractsTarget = ruleType != RuleType.Simple
            };

            int idx = 0;
            while (idx < _ruleManager.Rules.Count && string.Compare(_ruleManager.Rules[idx].Keyword, keyword, StringComparison.OrdinalIgnoreCase) < 0)
                idx++;
            _ruleManager.Rules.Insert(idx, newRule);
            _ruleManager.SaveRules();
            RefreshRulesList();

            ComposerContextText.Text = $"{keyword} · {section} · {iconType} ({ruleType})";
            TransKeyBox.Text = dictKey;
            TransENBox.Text = TransESBox.Text = TransTRBox.Text = string.Empty;
            FormFieldsPanel.IsVisible = false;
            TranslationComposer.IsVisible = true;
        }

        private void CancelEdit_Click(object sender, RoutedEventArgs e) => ExitEditMode();

        private void ExitEditMode()
        {
            _editingRule = null;
            _isPopulatingRule = true;
            try
            {
                KeywordBox.Text = string.Empty;
                DictKeyBox.Text = string.Empty;
                IconLookupBox.Text = string.Empty;
                RuleSectionBox.SelectedIndex = 8;
                IconTypeBox.SelectedIndex = 0;
                RuleTypeBox.SelectedIndex = 0;
            }
            finally { _isPopulatingRule = false; }

            RuleFormTitle.Text = "New behavior rule";
            RuleFormSubtitle.Text = "Map voice-over folder keywords to HUD titles, categories, and icons.";
            SaveRuleButton.Content = "Register Rule";
            CancelEditButton.IsVisible = false;
            TranslationComposer.IsVisible = false;
            FormFieldsPanel.IsVisible = true;
        }

        private void SaveTranslation_Click(object sender, RoutedEventArgs e)
        {
            string key = TransKeyBox.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(key))
            {
                string en = TransENBox.Text?.Trim() ?? string.Empty;
                string es = TransESBox.Text?.Trim() ?? string.Empty;
                string tr = TransTRBox.Text?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(en) || !string.IsNullOrEmpty(es) || !string.IsNullOrEmpty(tr))
                    _translationService.UpdateTranslations(key, en, es, tr);
            }
            ExitEditMode();
        }

        private void SkipTranslation_Click(object sender, RoutedEventArgs e) => ExitEditMode();

        private async void DeleteRule_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not EventRule rule) return;
            var res = await ModernMessageBox.ShowAsync(
                $"Delete event rule '{rule.Keyword}'?", "Delete Event Rule", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes) return;

            _ruleManager.Rules.Remove(rule);
            _ruleManager.SaveRules();
            RefreshRulesList();
            if (ReferenceEquals(rule, _editingRule)) ExitEditMode();
        }

        // --- Groups ---
        private async void AddGroup_Click(object sender, RoutedEventArgs e)
        {
            string name = GroupNameBox.Text?.Trim() ?? string.Empty;
            string category = (GroupCategoryBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Custom";
            string champs = ChampionsBox.Text?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(champs))
            {
                await ModernMessageBox.ShowAsync("Group Name and Champions are required.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (_groupManager.Groups.Any(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                await ModernMessageBox.ShowAsync($"A group named '{name}' already exists.", "Duplicate Detected", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var group = new ThematicGroup { Name = name, Category = category, ChampionsRaw = champs, IsOfficial = false };
            _groupManager.Groups.Add(group);
            if (!_groupManager.SaveGroups())
            {
                _groupManager.Groups.Remove(group);
                await ModernMessageBox.ShowAsync("Could not save groups.json. Existing data preserved.", "Groups Unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            GroupNameBox.Text = ChampionsBox.Text = string.Empty;
        }

        private async void DeleteGroup_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not ThematicGroup group || group.IsOfficial) return;
            int idx = _groupManager.Groups.IndexOf(group);
            _groupManager.Groups.Remove(group);
            if (!_groupManager.SaveGroups())
            {
                _groupManager.Groups.Insert(idx, group);
                await ModernMessageBox.ShowAsync("Could not save groups.json.", "Groups Unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // --- Champions / Aliases ---
        private async void AddAlias_Click(object sender, RoutedEventArgs e)
        {
            string display = AliasDisplayBox.Text?.Trim() ?? string.Empty;
            string internalName = AliasInternalBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(display))
            {
                await ModernMessageBox.ShowAsync("Champion Name is required.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrEmpty(internalName))
                internalName = display.Replace(" ", "").Replace("'", "").Replace(".", "").Replace("-", "");

            if (_aliasManager.Aliases.Any(a => a.DisplayName.Equals(display, StringComparison.OrdinalIgnoreCase)))
            {
                await ModernMessageBox.ShowAsync($"Champion alias '{display}' already exists.", "Duplicate Detected", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var alias = new ChampionAlias { DisplayName = display, InternalName = internalName, IsOfficial = false };
            int idx = 0;
            while (idx < _aliasManager.Aliases.Count && string.Compare(_aliasManager.Aliases[idx].DisplayName, display, StringComparison.OrdinalIgnoreCase) < 0)
                idx++;
            _aliasManager.Aliases.Insert(idx, alias);
            if (!_aliasManager.SaveAliases())
            {
                _aliasManager.Aliases.Remove(alias);
                await ModernMessageBox.ShowAsync("Could not save champion_aliases.json.", "Champions Unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            AliasDisplayBox.Text = AliasInternalBox.Text = string.Empty;
        }

        private async void DeleteAlias_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not ChampionAlias alias || alias.IsOfficial) return;
            int idx = _aliasManager.Aliases.IndexOf(alias);
            _aliasManager.Aliases.Remove(alias);
            if (!_aliasManager.SaveAliases())
            {
                _aliasManager.Aliases.Insert(idx, alias);
                await ModernMessageBox.ShowAsync("Could not save champion_aliases.json.", "Champions Unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // --- Monsters ---
        private void LoadMonsters()
        {
            MonsterList.Clear();
            _monsterCatalogWritable = _dataFetcher.TryLoadMonsterDatabase(out MonsterDatabase db);
            _monsterRevisionAtLoad = _dataFetcher.MonsterCatalogRevision;
            foreach (var row in MonsterCatalogEditor.CreateRows(db)) MonsterList.Add(row);
        }

        private bool SaveMonsters()
        {
            if (!_monsterCatalogWritable || _monsterRevisionAtLoad != _dataFetcher.MonsterCatalogRevision)
                return false;
            try
            {
                string path = AppConfig.MonstersPath;
                DirectoriesCreator.CreateParentDirectory(path);
                string json = JsonSerializer.Serialize(MonsterCatalogEditor.ToDatabase(MonsterList), new JsonSerializerOptions { WriteIndented = true });
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.WriteAllText(temp, json); File.Move(temp, path, overwrite: true); }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                _monsterRevisionAtLoad = _dataFetcher.MonsterCatalogRevision;
                return true;
            }
            catch { return false; }
        }

        private async void AddMonster_Click(object sender, RoutedEventArgs e)
        {
            string name = NewMonsterBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(name) || DefaultMonsters.Normalize(name).Length == 0)
            {
                await ModernMessageBox.ShowAsync("Enter a valid monster name.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (DefaultMonsters.TryResolveName(name, out _) ||
                MonsterList.Any(r => DefaultMonsters.Normalize(r.Name) == DefaultMonsters.Normalize(name)))
            {
                await ModernMessageBox.ShowAsync($"'{name}' is already in the monster list.", "Duplicate Detected", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var row = new MonsterCatalogRow(name, false, MonsterCatalogSection.Large);
            int idx = 0;
            while (idx < MonsterList.Count && string.Compare(MonsterList[idx].Name, name, StringComparison.OrdinalIgnoreCase) < 0) idx++;
            MonsterList.Insert(idx, row);
            if (!SaveMonsters())
            {
                MonsterList.Remove(row);
                await ModernMessageBox.ShowAsync("Could not save monsters.json.", "Save Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            NewMonsterBox.Text = string.Empty;
        }

        private void DeleteMonster_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is MonsterCatalogRow row && row.CanDelete)
            {
                int idx = MonsterList.IndexOf(row);
                if (idx < 0) return;
                MonsterList.RemoveAt(idx);
                if (!SaveMonsters()) MonsterList.Insert(idx, row);
            }
        }

        // --- Structures ---
        private void LoadStructures()
        {
            StructureList.Clear();
            _structureCatalogWritable = _dataFetcher.TryLoadStructureMappings(out List<StructureMapping> userMappings);
            _structureRevisionAtLoad = _dataFetcher.StructureCatalogRevision;
            foreach (var row in StructureCatalogEditor.CreateRows(userMappings)) StructureList.Add(row);
        }

        private bool SaveStructures()
        {
            if (!_structureCatalogWritable || _structureRevisionAtLoad != _dataFetcher.StructureCatalogRevision)
                return false;
            try
            {
                string path = AppConfig.StructuresPath;
                DirectoriesCreator.CreateParentDirectory(path);
                string json = JsonSerializer.Serialize(StructureCatalogEditor.ToDatabaseMappings(StructureList), new JsonSerializerOptions { WriteIndented = true });
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.WriteAllText(temp, json); File.Move(temp, path, overwrite: true); }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                _structureRevisionAtLoad = _dataFetcher.StructureCatalogRevision;
                return true;
            }
            catch { return false; }
        }

        private async void AddStructure_Click(object sender, RoutedEventArgs e)
        {
            string keyword = NewStructureKeywordBox.Text?.Trim() ?? string.Empty;
            string target = (NewStructureTargetBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Turret";
            if (string.IsNullOrEmpty(keyword) || DefaultStructures.Normalize(keyword).Length == 0)
            {
                await ModernMessageBox.ShowAsync("Enter a valid structure keyword.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (StructureList.Any(s => DefaultStructures.Normalize(s.Keyword) == DefaultStructures.Normalize(keyword)))
            {
                await ModernMessageBox.ShowAsync($"Structure mapping '{keyword}' already exists.", "Duplicate Detected", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var row = new StructureCatalogRow(keyword, target, false);
            int idx = 0;
            while (idx < StructureList.Count && string.Compare(StructureList[idx].Keyword, keyword, StringComparison.OrdinalIgnoreCase) < 0) idx++;
            StructureList.Insert(idx, row);
            if (!SaveStructures())
            {
                StructureList.Remove(row);
                await ModernMessageBox.ShowAsync("Could not save structures.json.", "Save Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            NewStructureKeywordBox.Text = string.Empty;
        }

        private void DeleteStructure_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is StructureCatalogRow row && row.CanDelete)
            {
                int idx = StructureList.IndexOf(row);
                if (idx < 0) return;
                StructureList.RemoveAt(idx);
                if (!SaveStructures()) StructureList.Insert(idx, row);
                else if (DefaultStructures.Entries.Any(entry => DefaultStructures.Normalize(entry.Keyword) == DefaultStructures.Normalize(row.Keyword)))
                    LoadStructures();
            }
        }
    }
}
