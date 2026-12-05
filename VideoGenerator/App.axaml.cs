using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using VideoGenerator.Models;
using VideoGenerator.Services;
using VideoGenerator.Utils;
using VideoGenerator.Views;
using VideoGenerator.Views.Dialogs;

namespace VideoGenerator
{
    public partial class App : Application
    {
        public static IServiceProvider ServiceProvider { get; private set; }

        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            AppDomain.CurrentDomain.UnhandledException += (_, ev) => LogException(ev.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, ev) =>
            {
                LogException(ev.Exception);
                ev.SetObserved();
            };

            var serviceCollection = new ServiceCollection();
            ConfigureServices(serviceCollection);
            ServiceProvider = serviceCollection.BuildServiceProvider();

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var mainWindow = ServiceProvider.GetRequiredService<MainWindow>();
                desktop.MainWindow = mainWindow;

                // Prepare locally installed and cached game data in background.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var dbBuilder = ServiceProvider.GetRequiredService<DatabaseBuilder>();
                        try
                        {
                            await ServiceProvider.GetRequiredService<LocalGameDataRefreshService>()
                                .RefreshAsync();
                        }
                        catch (Exception ex)
                        {
                            ServiceProvider.GetRequiredService<LogService>()
                                .LogWarn($"Could not prepare all local WAD catalogs: {ex.Message}");
                        }
                        await dbBuilder.InitializeDatabasesAsync("local");
                        ServiceProvider.GetRequiredService<LogService>()
                            .LogInfo("Local League of Legends catalogs are ready. Existing settings and offline caches were preserved.");
                    }
                    catch (Exception ex)
                    {
                        ServiceProvider.GetRequiredService<LogService>()
                            .LogError("Failed to initialize local game catalogs", ex);
                    }
                });
            }

            base.OnFrameworkInitializationCompleted();
        }

        private static void ConfigureServices(IServiceCollection services)
        {
            // --- Core Services (Singletons) ---
            services.AddSingleton(_ => AppSettings.Instance);
            services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(15) });
            services.AddSingleton<LogService>();
            services.AddSingleton<DatabaseBuilder>();
            services.AddSingleton<DataFetcher>();
            services.AddSingleton<TranslationService>();
            services.AddSingleton<RuleManager>();
            services.AddSingleton<SkinlineManager>();
            services.AddSingleton<GroupManager>();
            services.AddSingleton<AliasManager>();
            services.AddSingleton(provider => new LeagueWadAssetSource(
                provider.GetRequiredService<LogService>(),
                provider.GetRequiredService<AppSettings>().LeagueGameDirectory));
            services.AddSingleton<LeagueWadHashResolver>();
            services.AddSingleton(provider => new OfflineSkinCatalog(logger:
                provider.GetRequiredService<LogService>()));
            services.AddSingleton<LocalWadCatalogBootstrapper>();
            services.AddSingleton<LocalGameIconManager>();
            services.AddSingleton<LocalGameDataRefreshService>();
            services.AddSingleton<IEventNameParser, EventNameParser>();
            services.AddSingleton<ImageGenerator>();
            services.AddSingleton<VideoService>();
            services.AddSingleton<VideoTimelineRenderService>();
            services.AddSingleton<RenderPresetManager>();
            services.AddSingleton<TranscriptionService>();
            services.AddSingleton<DialogueService>();
            services.AddSingleton<IDialogueStore>(provider => provider.GetRequiredService<DialogueService>());
            services.AddSingleton<TaskCancellationService>();
            services.AddSingleton<ProgressService>();
            services.AddSingleton<EventFilterService>();
            services.AddSingleton<AudioFolderDiscoveryService>();
            services.AddSingleton<EventAnalysisService>();
            services.AddSingleton<EventIconResolutionService>();
            services.AddSingleton<PreviewImageService>();
            services.AddSingleton<AudioFamilyMergeService>();
            services.AddSingleton<HudImagePreparationService>();
            services.AddSingleton<ProductionWorkPlanningService>();

            // --- Views (Singletons for state preservation) ---
            services.AddSingleton<MainWindow>();
            services.AddSingleton<DashboardView>();
            services.AddSingleton<BackgroundDesignView>();
            services.AddSingleton<RenderVideoView>();
            services.AddSingleton<EventRulesView>(provider => new EventRulesView(
                provider.GetRequiredService<RuleManager>(),
                provider.GetRequiredService<GroupManager>(),
                provider.GetRequiredService<AliasManager>(),
                provider.GetRequiredService<TranslationService>(),
                provider.GetRequiredService<DataFetcher>()));
            services.AddSingleton<TranslationsView>();
            services.AddSingleton<SettingsView>();
        }

        private static void LogException(Exception ex)
        {
            if (ex == null) return;

            var logger = ServiceProvider?.GetService<LogService>();
            if (logger != null)
            {
                logger.LogError("Critical Unhandled Exception", ex);
            }
            else
            {
                string logPath = AppConfig.ApplicationErrorsPath;
                DirectoriesCreator.CreateParentDirectory(logPath);
                File.AppendAllText(logPath, $"[CRITICAL] {DateTime.Now}: {ex.Message}\n{ex.StackTrace}\n\n");
            }
        }
    }
}
