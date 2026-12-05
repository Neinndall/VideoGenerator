using FFMpegCore;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Threading;
using System.Security.Cryptography;
using System.Text;
using VideoGenerator.Models;
using VideoGenerator.Utils;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("VideoGenerator.Tests")]

namespace VideoGenerator.Services
{
    public class VideoService
    {
        private readonly LogService _logger;
        private readonly string _ffmpegDir;
        private readonly string _cacheDir;
        private static readonly SemaphoreSlim _binaryInitializationGate = new(1, 1);
        private bool _binariesReady;

        public VideoService(LogService logger, string cacheDirectory = null)
        {
            _logger = logger;
            _ffmpegDir = AppConfig.RuntimeFfmpegDir;
            _cacheDir = string.IsNullOrWhiteSpace(cacheDirectory) ? AppConfig.CacheDir : cacheDirectory;
        }

        public async Task EnsureBinariesReadyAsync()
        {
            if (_binariesReady && ValidateFFmpeg()) return;

            await _binaryInitializationGate.WaitAsync();
            try
            {
                if (_binariesReady && ValidateFFmpeg()) return;

                if (ValidateFFmpeg())
                {
                    _binariesReady = true;
                    return;
                }

                _logger.LogInfo("FFmpeg binaries not found. Extracting to temp folder...");
                DirectoriesCreator.CreateDirectory(_ffmpegDir);
                
                var assembly = Assembly.GetExecutingAssembly();
                string resourcePrefix = "VideoGenerator.Resources.ffmpeg.";
                
                var resources = assembly.GetManifestResourceNames()
                    .Where(r => r.StartsWith(resourcePrefix));

                foreach (var resourceName in resources)
                {
                    string fileName = resourceName.Substring(resourcePrefix.Length);
                    string targetPath = Path.Combine(_ffmpegDir, fileName);
                    
                    if (!File.Exists(targetPath) || new FileInfo(targetPath).Length == 0)
                    {
                        using Stream stream = assembly.GetManifestResourceStream(resourceName);
                        if (stream != null)
                        {
                            using var fileStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write);
                            await stream.CopyToAsync(fileStream);
                        }
                    }
                }

                // Configure GlobalFFOptions only after extraction
                GlobalFFOptions.Configure(options => {
                    options.BinaryFolder = _ffmpegDir;
                });

                if (ValidateFFmpeg())
                {
                    _binariesReady = true;
                    _logger.LogInfo("FFmpeg binaries extracted successfully.");
                }
                else
                {
                    throw new Exception("Extraction completed but binaries are still missing.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to extract FFmpeg binaries", ex);
                throw;
            }
            finally
            {
                _binaryInitializationGate.Release();
            }
        }

        public static int CalculateVideoWorkUnits(int imageCount, int audioCount, double silenceDuration)
        {
            if (imageCount > 1)
            {
                return audioCount + 1;
            }

            if (audioCount > 1)
                return 2;

            return 1;
        }

        public async Task<bool> CreateVideoAsync(
            string imagePath,
            List<string> audioPaths,
            string outputPath,
            double silenceDuration,
            string dialogue = "",
            Action<string> onWorkCompleted = null,
            CancellationToken cancellationToken = default)
        {
            if (audioPaths == null || audioPaths.Count == 0)
                throw new ArgumentException("At least one audio track is required.", nameof(audioPaths));

            return await CreateVideoAsync(new List<string> { imagePath }, audioPaths, outputPath, silenceDuration, dialogue, onWorkCompleted, cancellationToken);
        }

        public string GetMergedAudioFamilyPath(
            IReadOnlyList<string> audioPaths,
            string eventName,
            string familyName,
            string eventPath,
            double silenceDuration = 0)
        {
            if (audioPaths == null || audioPaths.Count == 0)
                return null;

            string Sanitize(string value) => string.Concat(value.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var fingerprint = new StringBuilder()
                .Append(eventPath)
                .Append('|')
                .Append(eventName)
                .Append('|')
                .Append(familyName)
                .Append('|')
                .Append(silenceDuration.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));

            foreach (string audioPath in audioPaths)
            {
                try
                {
                    var fileInfo = new FileInfo(audioPath);
                    fingerprint
                        .Append('|')
                        .Append(Path.GetFullPath(audioPath))
                        .Append('|')
                        .Append(fileInfo.Exists ? fileInfo.Length : -1)
                        .Append('|')
                        .Append(fileInfo.Exists ? fileInfo.LastWriteTimeUtc.Ticks : 0);
                }
                catch
                {
                    fingerprint.Append('|').Append(audioPath);
                }
            }

            string sourceId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint.ToString())))[..16];
            string familyCacheDir = Path.Combine(_cacheDir, "AudioFamilies");
            string currentPath = Path.Combine(familyCacheDir, $"{Sanitize(eventName)}_{Sanitize(familyName)}_{sourceId}.wav");
            if (File.Exists(currentPath) && new FileInfo(currentPath).Length > 0)
                return currentPath;

            // Keep compatibility with merged families created before the source
            // fingerprint was added to the cache filename.
            string legacySourceId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(eventPath)))[..12];
            string legacyPath = Path.Combine(familyCacheDir, $"{Sanitize(eventName)}_{Sanitize(familyName)}_{legacySourceId}.wav");
            return IsCacheCurrent(legacyPath, audioPaths)
                ? legacyPath
                : currentPath;
        }

        private static bool IsCacheCurrent(string cachePath, IReadOnlyList<string> sourceAudioPaths)
        {
            try
            {
                if (!File.Exists(cachePath) || new FileInfo(cachePath).Length == 0)
                    return false;

                DateTime cacheWriteTime = File.GetLastWriteTimeUtc(cachePath);
                return sourceAudioPaths.All(audioPath =>
                    File.Exists(audioPath) && File.GetLastWriteTimeUtc(audioPath) <= cacheWriteTime);
            }
            catch
            {
                return false;
            }
        }

        public async Task<string> MergeAudioFamilyAsync(
            IReadOnlyList<string> audioPaths,
            string eventName,
            string familyName,
            string eventPath,
            double silenceDuration = 0,
            CancellationToken cancellationToken = default)
        {
            if (audioPaths == null || audioPaths.Count == 0)
                throw new ArgumentException("An audio family must contain at least one file.", nameof(audioPaths));

            string outputPath = GetMergedAudioFamilyPath(audioPaths, eventName, familyName, eventPath, silenceDuration);
            if (!string.IsNullOrEmpty(outputPath) && File.Exists(outputPath) && new FileInfo(outputPath).Length > 0)
            {
                _logger.LogDebug($"Reusing cached audio family: {Path.GetFileName(outputPath)}");
                return outputPath;
            }

            await EnsureBinariesReadyAsync();
            cancellationToken.ThrowIfCancellationRequested();

            string familyCacheDir = Path.GetDirectoryName(outputPath) ?? Path.Combine(_cacheDir, "AudioFamilies");
            DirectoriesCreator.CreateDirectory(familyCacheDir);
            string concatPath = Path.Combine(familyCacheDir, $"concat_{Guid.NewGuid():N}.txt");
            var temporaryMediaPaths = new List<string>();

            try
            {
                var tempWavs = new List<string>();
                for (int i = 0; i < audioPaths.Count; i++)
                {
                    string pcmPath = Path.Combine(familyCacheDir, $"temp_family_pcm_{i}_{Guid.NewGuid():N}.wav");
                    temporaryMediaPaths.Add(pcmPath);
                    tempWavs.Add(pcmPath);

                    await FFMpegArguments
                        .FromFileInput(audioPaths[i])
                        .OutputToFile(pcmPath, true, options => options
                            .WithAudioCodec("pcm_s16le"))
                        .CancellableThrough(cancellationToken)
                        .ProcessAsynchronously();
                }

                using (var writer = new StreamWriter(concatPath))
                {
                    foreach (string pcmPath in tempWavs)
                    {
                        string escapedPath = Path.GetFullPath(pcmPath).Replace("\\", "/").Replace("'", "'\\''");
                        writer.WriteLine($"file '{escapedPath}'");
                    }
                }

                string padFilter = silenceDuration > 0
                    ? $"-af \"apad=pad_dur={silenceDuration.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}\""
                    : "";

                bool result = await FFMpegArguments
                    .FromFileInput(concatPath, true, options => options.WithCustomArgument("-f concat -safe 0"))
                    .OutputToFile(outputPath, true, options => options
                        .WithAudioCodec("pcm_s16le")
                        .WithCustomArgument(padFilter))
                    .CancellableThrough(cancellationToken)
                    .ProcessAsynchronously();

                if (!result || !File.Exists(outputPath))
                    throw new InvalidOperationException($"FFmpeg could not merge audio family '{familyName}'.");

                return outputPath;
            }
            finally
            {
                try { if (File.Exists(concatPath)) File.Delete(concatPath); } catch { }
                foreach (string temporaryMediaPath in temporaryMediaPaths)
                {
                    try { if (File.Exists(temporaryMediaPath)) File.Delete(temporaryMediaPath); } catch { }
                }
            }
        }

        public async Task<bool> CreateVideoAsync(
            List<string> imagePaths,
            List<string> audioPaths,
            string outputPath,
            double silenceDuration,
            string dialogue = "",
            Action<string> onWorkCompleted = null,
            CancellationToken cancellationToken = default)
        {
            if (imagePaths == null || imagePaths.Count == 0)
                throw new ArgumentException("At least one image is required.", nameof(imagePaths));
            if (audioPaths == null || audioPaths.Count == 0)
                throw new ArgumentException("At least one audio track is required.", nameof(audioPaths));

            string tempAudioPath = null;
            string concatListPath = null;
            string finalAudioInput = null;
            string srtPath = null;
            string temporaryOutputPath = null;
            var temporaryMediaPaths = new List<string>();

            try
            {
                // Defer to lazy initialization
                await EnsureBinariesReadyAsync();

                DirectoriesCreator.CreateParentDirectory(outputPath);
                string cacheDir = _cacheDir;
                DirectoriesCreator.CreateDirectory(cacheDir);
                // Render alongside the destination so publishing the finished MP4 is atomic.
                temporaryOutputPath = Path.Combine(
                    Path.GetDirectoryName(Path.GetFullPath(outputPath)),
                    $"{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.partial.mp4");

                if (imagePaths != null && imagePaths.Count > 1)
                {
                    var tempClips = new List<string>();

                    for (int i = 0; i < audioPaths.Count; i++)
                    {
                        string imageForClip = i < imagePaths.Count ? imagePaths[i] : imagePaths.Last();
                        string audioForClip = audioPaths[i];

                        // Generate the temporary video clip
                        string clipOutputPath = Path.Combine(cacheDir, $"temp_clip_{i}_{Guid.NewGuid()}.mp4");
                        temporaryMediaPaths.Add(clipOutputPath);
                        var audioAnalysis = await FFProbe.AnalyseAsync(audioForClip);
                        var duration = audioAnalysis.Duration;

                        string audioFilter = silenceDuration > 0
                            ? $"-af \"apad=pad_dur={silenceDuration.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}\" "
                            : "";
                        var clipDuration = silenceDuration > 0
                            ? duration + TimeSpan.FromSeconds(silenceDuration)
                            : duration;

                        string customArgs = $"-tune stillimage -preset ultrafast -pix_fmt yuv420p -crf 28 -shortest {audioFilter}";

                        await FFMpegArguments
                            .FromFileInput(imageForClip, true, options => options.Loop(1))
                            .AddFileInput(audioForClip)
                            .OutputToFile(clipOutputPath, true, options => options
                                .WithVideoCodec("libx264")
                                .WithAudioCodec("aac")
                                .WithAudioBitrate(192)
                                .WithDuration(clipDuration)
                                .WithCustomArgument(customArgs))
                            .CancellableThrough(cancellationToken)
                            .ProcessAsynchronously();

                        tempClips.Add(clipOutputPath);
                        onWorkCompleted?.Invoke($"Created temporary clip {i + 1}/{audioPaths.Count}");
                    }

                    // Concatenate all temporary clips into the final video
                    concatListPath = Path.Combine(cacheDir, $"final_concat_{Guid.NewGuid()}.txt");
                    using (var writer = new StreamWriter(concatListPath))
                    {
                        foreach (var clip in tempClips)
                        {
                            writer.WriteLine($"file '{Path.GetFullPath(clip).Replace("\\", "/")}'");
                        }
                    }

                    var finalResult = await FFMpegArguments
                        .FromFileInput(concatListPath, true, options => options
                            .WithCustomArgument("-f concat -safe 0"))
                        .OutputToFile(temporaryOutputPath, true, options => options
                            .WithCustomArgument("-c copy"))
                        .CancellableThrough(cancellationToken)
                        .ProcessAsynchronously();

                    if (finalResult)
                    {
                        PublishRenderedVideo(temporaryOutputPath, outputPath, cancellationToken);
                        onWorkCompleted?.Invoke("Concatenated final video");
                    }

                    // Clean up temporary clips
                    foreach (var clip in tempClips)
                    {
                        try { if (File.Exists(clip)) File.Delete(clip); } catch { }
                    }

                    if (finalResult)
                    {
                        _logger.LogInfo($"    [SUCCESS] Multi-image Video generated: {Path.GetFileName(outputPath)}");
                    }

                    return finalResult;
                }
                else
                {
                    // Fallback to single image logic
                    string singleImagePath = (imagePaths != null && imagePaths.Count > 0) ? imagePaths[0] : "";

                    if (audioPaths.Count > 1)
                    {
                        var tempPaddedAudios = new List<string>();
                        string padFilter = silenceDuration > 0
                            ? $"-af \"apad=pad_dur={silenceDuration.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}\""
                            : "";

                        for (int i = 0; i < audioPaths.Count; i++)
                        {
                            string paddedPath = Path.Combine(cacheDir, $"temp_padded_{i}_{Guid.NewGuid():N}.wav");
                            temporaryMediaPaths.Add(paddedPath);
                            tempPaddedAudios.Add(paddedPath);

                            await FFMpegArguments
                                .FromFileInput(audioPaths[i])
                                .OutputToFile(paddedPath, true, options => options
                                    .WithAudioCodec("pcm_s16le")
                                    .WithCustomArgument(padFilter))
                                .CancellableThrough(cancellationToken)
                                .ProcessAsynchronously();
                        }

                        // Create Concat List for the padded PCM WAV files
                        concatListPath = Path.Combine(cacheDir, $"concat_list_{Guid.NewGuid():N}.txt");
                        using (var writer = new StreamWriter(concatListPath))
                        {
                            foreach (var paddedPath in tempPaddedAudios)
                            {
                                string sPath = Path.GetFullPath(paddedPath).Replace("\\", "/");
                                writer.WriteLine($"file '{sPath}'");
                            }
                        }

                        // Join audios
                        tempAudioPath = Path.Combine(cacheDir, $"temp_combined_audio_{Guid.NewGuid():N}.wav");
                        await FFMpegArguments
                            .FromFileInput(concatListPath, true, options => options
                                .WithCustomArgument("-f concat -safe 0"))
                            .OutputToFile(tempAudioPath, true, options => options
                                .WithAudioCodec("pcm_s16le"))
                            .CancellableThrough(cancellationToken)
                            .ProcessAsynchronously();
                        onWorkCompleted?.Invoke("Combined event audio");

                        finalAudioInput = tempAudioPath;
                    }
                    else
                    {
                        finalAudioInput = audioPaths[0];
                    }

                    // Analysis and Assembly
                    if (!File.Exists(finalAudioInput)) 
                    {
                        throw new FileNotFoundException($"Audio target not found: {finalAudioInput}");
                    }

                    var audioAnalysis = await FFProbe.AnalyseAsync(finalAudioInput);
                    var duration = audioAnalysis.Duration;

                    if (!File.Exists(singleImagePath)) throw new FileNotFoundException($"Image input not found: {singleImagePath}");

                    string audioFilter = (silenceDuration > 0 && audioPaths.Count == 1)
                        ? $"-af \"apad=pad_dur={silenceDuration.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}\" "
                        : "";
                    var totalDuration = (silenceDuration > 0 && audioPaths.Count == 1)
                        ? duration + TimeSpan.FromSeconds(silenceDuration)
                        : duration;

                    string customArgs = $"-tune stillimage -preset ultrafast -pix_fmt yuv420p -crf 28 -shortest {audioFilter}";

                    var result = await FFMpegArguments
                        .FromFileInput(singleImagePath, true, options => options.Loop(1))
                        .AddFileInput(finalAudioInput)
                        .OutputToFile(temporaryOutputPath, true, options => options
                            .WithVideoCodec("libx264")
                            .WithAudioCodec("aac")
                            .WithAudioBitrate(192)
                            .WithDuration(totalDuration)
                            .WithCustomArgument(customArgs))
                        .CancellableThrough(cancellationToken)
                        .ProcessAsynchronously();

                    if (result)
                    {
                        PublishRenderedVideo(temporaryOutputPath, outputPath, cancellationToken);
                        onWorkCompleted?.Invoke("Encoded final video");
                        _logger.LogInfo($"    [SUCCESS] Video generated: {Path.GetFileName(outputPath)}");
                    }

                    return result;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"FFmpeg failed for {Path.GetFileName(outputPath)}", ex);
                throw;
            }
            finally
            {
                try
                {
                    if (tempAudioPath != null && File.Exists(tempAudioPath)) File.Delete(tempAudioPath);
                    if (concatListPath != null && File.Exists(concatListPath)) File.Delete(concatListPath);
                    if (srtPath != null && File.Exists(srtPath)) File.Delete(srtPath);
                    if (temporaryOutputPath != null && File.Exists(temporaryOutputPath)) File.Delete(temporaryOutputPath);
                    foreach (string temporaryMediaPath in temporaryMediaPaths)
                    {
                        try
                        {
                            if (File.Exists(temporaryMediaPath)) File.Delete(temporaryMediaPath);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        internal static void PublishRenderedVideo(string temporaryOutputPath, string outputPath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!File.Exists(temporaryOutputPath) || new FileInfo(temporaryOutputPath).Length == 0)
                throw new IOException($"Rendered video is missing or empty: {temporaryOutputPath}");

            // Both paths live in the same directory, so this replaces the previous
            // output only after rendering succeeds. A failed render keeps it intact.
            File.Move(temporaryOutputPath, outputPath, true);
        }

        private bool ValidateFFmpeg()
        {
            string binFolder = GlobalFFOptions.Current.BinaryFolder;
            if (string.IsNullOrEmpty(binFolder)) return false;

            string ffmpeg = Path.Combine(binFolder, "ffmpeg.exe");
            string ffprobe = Path.Combine(binFolder, "ffprobe.exe");

            return File.Exists(ffmpeg) && File.Exists(ffprobe);
        }
    }
}
