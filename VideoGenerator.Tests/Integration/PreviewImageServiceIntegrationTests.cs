using Avalonia;
using Avalonia.Media.Imaging;
using VideoGenerator.Models;
using VideoGenerator.Services;
using Xunit;

namespace VideoGenerator.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class PreviewImageServiceIntegrationTests
{
    private static readonly object AvaloniaInitLock = new();
    private static bool _avaloniaInitialized;

    private static void EnsureAvaloniaSkia()
    {
        lock (AvaloniaInitLock)
        {
            if (_avaloniaInitialized) return;
            if (Application.Current == null)
            {
                Exception? initError = null;
                var thread = new Thread(() =>
                {
                    try
                    {
                        AppBuilder.Configure<Application>()
                            .UsePlatformDetect()
                            .SetupWithoutStarting();
                    }
                    catch (Exception ex)
                    {
                        initError = ex;
                    }
                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                thread.Join();
                if (initError != null) throw initError;
            }
            _avaloniaInitialized = true;
        }
    }

    [Fact]
    public async Task CreatesPreviewBitmapFromEmbeddedBackground()
    {
        EnsureAvaloniaSkia();

        var service = new PreviewImageService(
            new ImageGenerator(new LogService()),
            new AppSettings());

        var image = await service.CreateAsync(new ParsedEvent
        {
            OriginalFolder = "Preview_Test",
            DisplayText = "Preview test",
            IconType = "generic"
        }, CancellationToken.None);

        var bitmap = Assert.IsType<Bitmap>(image);
        Assert.Equal(1920, bitmap.PixelSize.Width);
        Assert.Equal(1080, bitmap.PixelSize.Height);
    }

    [Fact]
    public async Task CreatePreviewHonorsCancellationBeforeRendering()
    {
        var service = new PreviewImageService(
            new ImageGenerator(new LogService()),
            new AppSettings());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreateAsync(
            new ParsedEvent
            {
                OriginalFolder = "Canceled_Preview",
                DisplayText = "Canceled preview",
                IconType = "generic"
            },
            cancellation.Token));
    }
}
