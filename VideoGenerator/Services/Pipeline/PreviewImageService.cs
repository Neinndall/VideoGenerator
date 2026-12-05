using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VideoGenerator.Models;

namespace VideoGenerator.Services
{
    /// <summary>
    /// Produces immutable Avalonia preview bitmaps from parsed events without mutating UI state.
    /// </summary>
    public sealed class PreviewImageService
    {
        private readonly ImageGenerator _imageGenerator;
        private readonly AppSettings _settings;

        public PreviewImageService(ImageGenerator imageGenerator, AppSettings settings)
        {
            _imageGenerator = imageGenerator;
            _settings = settings;
        }

        public async Task<IImage> CreateAsync(ParsedEvent parsedEvent, CancellationToken cancellationToken)
        {
            if (parsedEvent == null)
            {
                return null;
            }

            byte[] bytes = await _imageGenerator.CreateImageBytesAsync(
                parsedEvent,
                _settings.SelectedFontName,
                _settings.CustomBackgroundPath,
                _settings.TextVerticalOffset,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (bytes == null)
            {
                return null;
            }

            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
    }
}
