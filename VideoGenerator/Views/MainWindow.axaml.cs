using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using VideoGenerator.Services;
using VideoGenerator.Utils;

namespace VideoGenerator.Views
{
    public partial class MainWindow : Window
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ProgressService _progressService;
        private readonly TaskCancellationService _cancellationService;
        private readonly Dictionary<string, Button> _navButtons;
        private readonly TextBlock[] _collapsibleLabels;
        private bool _sidebarCollapsed = true;

        public MainWindow(
            IServiceProvider serviceProvider,
            ProgressService progressService,
            TaskCancellationService cancellationService)
        {
            InitializeComponent();

            _serviceProvider = serviceProvider;
            _progressService = progressService;
            _cancellationService = cancellationService;

            VersionBadgeText.Text = AssemblyVersion.Version;

            _navButtons = new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase)
            {
                ["Dashboard"] = NavDashboardButton,
                ["BackgroundDesign"] = NavDesignButton,
                ["RenderVideo"] = NavRenderButton,
                ["EventRules"] = NavRulesButton,
                ["Translations"] = NavTranslationsButton,
                ["Settings"] = NavSettingsButton
            };

            _collapsibleLabels = new[]
            {
                NavLabelPanel,
                NavGroupProductionLabel,
                NavGroupDataLabel,
                NavLabelDashboard,
                NavLabelDesign,
                NavLabelRender,
                NavLabelRules,
                NavLabelTranslations,
                NavLabelSettings
            };

            // Bind status bar controls to ProgressService
            StatusTextBlock.DataContext = _progressService;
            GlobalProgressBar.DataContext = _progressService;
            CancelTaskButton.DataContext = _progressService;
            _progressService.PropertyChanged += OnProgressPropertyChanged;

            KeyDown += MainWindow_KeyDown;
            ApplySidebarState();
            NavigateTo("Dashboard");
        }

        private void OnProgressPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ProgressService.IsBusy) || e.PropertyName == nameof(ProgressService.StatusText))
            {
                if (_progressService.IsBusy)
                {
                    StatusTextBlock.Foreground = new SolidColorBrush(Color.Parse("#38BDF8"));
                }
                else if (_progressService.StatusText.Contains("CANCELED", StringComparison.OrdinalIgnoreCase))
                {
                    StatusTextBlock.Foreground = new SolidColorBrush(Color.Parse("#F59E0B"));
                }
                else
                {
                    StatusTextBlock.Foreground = new SolidColorBrush(Color.Parse("#94A3B8"));
                }
            }
        }

        private void MainWindow_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                if (e.Key == Key.B)
                {
                    ToggleSidebar();
                    e.Handled = true;
                    return;
                }

                if (e.Key == Key.F && ContentArea.Content is DashboardView dashboard)
                {
                    if (dashboard.FocusEventSearch())
                        e.Handled = true;
                    return;
                }

                string target = e.Key switch
                {
                    Key.D1 or Key.NumPad1 => "Dashboard",
                    Key.D2 or Key.NumPad2 => "BackgroundDesign",
                    Key.D3 or Key.NumPad3 => "RenderVideo",
                    Key.D4 or Key.NumPad4 => "EventRules",
                    Key.D5 or Key.NumPad5 => "Translations",
                    Key.D6 or Key.NumPad6 => "Settings",
                    _ => null
                };
                if (target != null)
                {
                    NavigateTo(target);
                    e.Handled = true;
                    return;
                }
            }

            if (e.Key == Key.Escape && _progressService.IsBusy)
            {
                _cancellationService.Cancel();
                _progressService.Cancel();
                e.Handled = true;
            }
        }

        private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
        {
            ToggleSidebar();
        }

        private void ToggleSidebar()
        {
            _sidebarCollapsed = !_sidebarCollapsed;
            ApplySidebarState();
        }

        private void ApplySidebarState()
        {
            WorkbenchGrid.ColumnDefinitions[0].Width = _sidebarCollapsed
                ? new GridLength(54)
                : new GridLength(214);

            foreach (var lbl in _collapsibleLabels)
            {
                lbl.IsVisible = !_sidebarCollapsed;
            }
        }

        private void NavButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string target)
            {
                NavigateTo(target);
            }
        }

        public void NavigateTo(string key)
        {
            UserControl targetView = key switch
            {
                "Dashboard" => _serviceProvider.GetRequiredService<DashboardView>(),
                "BackgroundDesign" => _serviceProvider.GetRequiredService<BackgroundDesignView>(),
                "RenderVideo" => _serviceProvider.GetRequiredService<RenderVideoView>(),
                "EventRules" => _serviceProvider.GetRequiredService<EventRulesView>(),
                "Translations" => _serviceProvider.GetRequiredService<TranslationsView>(),
                "Settings" => _serviceProvider.GetRequiredService<SettingsView>(),
                _ => _serviceProvider.GetRequiredService<DashboardView>()
            };

            ActiveWorkspaceTitle.Text = key switch
            {
                "Dashboard" => "Production Studio",
                "BackgroundDesign" => "HUD Designer",
                "RenderVideo" => "Render Video Studio",
                "EventRules" => "Event Mapping",
                "Translations" => "Translations Dictionary",
                "Settings" => "Settings",
                _ => "Production Studio"
            };

            foreach (var kvp in _navButtons)
            {
                if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
                    kvp.Value.Classes.Add("active");
                else
                    kvp.Value.Classes.Remove("active");
            }

            // Keep live dashboard counters bound in top bar
            var dashboard = _serviceProvider.GetRequiredService<DashboardView>();
            WorkspaceCounters.DataContext = dashboard.Model;

            ContentArea.Content = targetView;
        }

        private void CancelTaskButton_Click(object sender, RoutedEventArgs e)
        {
            _cancellationService.Cancel();
            _progressService.Cancel();
        }
    }
}
