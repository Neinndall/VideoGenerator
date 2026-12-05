using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using NAudio.Wave;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using VideoGenerator.Models;
using VideoGenerator.Utils;

namespace VideoGenerator.Services
{
    /// <summary>
    /// Self-contained FFmpeg + NAudio preview player for Avalonia.
    /// Renders video frames directly to an Avalonia WriteableBitmap (zero native HWND airspace issues)
    /// and plays synchronized audio via NAudio WaveOutEvent.
    /// </summary>
    public sealed class VideoPreviewPlayer : IDisposable
    {
        private const int PreviewWidth = 854;
        private const int PreviewHeight = 480;
        private const double PreviewFps = 25.0;

        private readonly VideoService _videoService;
        private readonly object _stateLock = new();

        private CancellationTokenSource _playCts;
        private Process _videoProcess;
        private Process _audioProcess;
        private WaveOutEvent _waveOut;
        private BufferedWaveProvider _waveProvider;

        private string _sourcePath;
        private bool _isAudioOnly;
        private bool _isPlaying;
        private bool _isMuted;
        private double _volume = 1.0;
        private double _currentSeconds;
        private double _durationSeconds;
        private double _playbackOriginSeconds;
        private Stopwatch _playbackClock;

        public event Action<WriteableBitmap> FrameReady;
        public event Action<double> PositionChanged;
        public event Action PlaybackEnded;

        public bool IsPlaying => _isPlaying;
        public bool IsAudioOnly => _isAudioOnly;
        public string SourcePath => _sourcePath;
        public double CurrentSeconds => _isPlaying && _playbackClock != null
            ? Math.Min(_durationSeconds > 0 ? _durationSeconds : double.MaxValue, _playbackOriginSeconds + _playbackClock.Elapsed.TotalSeconds)
            : _currentSeconds;

        public double Volume
        {
            get => _volume;
            set
            {
                _volume = Math.Clamp(value, 0.0, 1.0);
                ApplyAudioGain();
            }
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                _isMuted = value;
                ApplyAudioGain();
            }
        }

        public VideoPreviewPlayer(VideoService videoService)
        {
            _videoService = videoService;
        }

        public async Task LoadAsync(string sourcePath, bool isAudioOnly, double durationSeconds, double startSeconds = 0, bool autoPlay = false, CancellationToken token = default)
        {
            StopInternal(resetPosition: false);

            _sourcePath = sourcePath;
            _isAudioOnly = isAudioOnly;
            _durationSeconds = Math.Max(0, durationSeconds);
            _currentSeconds = Math.Clamp(startSeconds, 0, Math.Max(0, _durationSeconds));

            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                FrameReady?.Invoke(null);
                return;
            }

            await _videoService.EnsureBinariesReadyAsync();
            token.ThrowIfCancellationRequested();

            if (!isAudioOnly)
            {
                await RenderSingleFrameAsync(sourcePath, _currentSeconds, token);
            }
            else
            {
                FrameReady?.Invoke(null);
            }

            if (autoPlay)
            {
                Play();
            }
        }

        public async Task SeekAsync(double seconds, CancellationToken token = default)
        {
            bool wasPlaying = _isPlaying;
            StopInternal(resetPosition: false);

            _currentSeconds = Math.Clamp(seconds, 0, Math.Max(0, _durationSeconds > 0 ? _durationSeconds : seconds));
            PositionChanged?.Invoke(_currentSeconds);

            if (string.IsNullOrWhiteSpace(_sourcePath) || !File.Exists(_sourcePath))
                return;

            if (wasPlaying)
            {
                Play();
            }
            else if (!_isAudioOnly)
            {
                await RenderSingleFrameAsync(_sourcePath, _currentSeconds, token);
            }
        }

        public void Play()
        {
            if (string.IsNullOrWhiteSpace(_sourcePath) || !File.Exists(_sourcePath))
                return;

            StopInternal(resetPosition: false);

            if (_durationSeconds > 0 && _currentSeconds >= _durationSeconds - 0.08)
            {
                _currentSeconds = 0;
            }

            var cts = new CancellationTokenSource();
            lock (_stateLock)
            {
                _playCts = cts;
                _isPlaying = true;
                _playbackOriginSeconds = _currentSeconds;
                _playbackClock = Stopwatch.StartNew();
            }

            string ffmpegExe = Path.Combine(AppConfig.RuntimeFfmpegDir, "ffmpeg.exe");
            if (!File.Exists(ffmpegExe))
            {
                StopInternal(resetPosition: false);
                return;
            }

            string source = _sourcePath;
            double startAt = _currentSeconds;
            bool audioOnly = _isAudioOnly;

            _ = Task.Run(() => RunPlaybackAsync(ffmpegExe, source, startAt, audioOnly, cts.Token), cts.Token);
        }

        public void Pause()
        {
            if (!_isPlaying) return;
            _currentSeconds = CurrentSeconds;
            StopInternal(resetPosition: false);
        }

        public void Stop()
        {
            StopInternal(resetPosition: true);
        }

        private async Task RunPlaybackAsync(string ffmpegExe, string sourcePath, double startSeconds, bool audioOnly, CancellationToken token)
        {
            Task audioTask = Task.Run(() => StreamAudio(ffmpegExe, sourcePath, startSeconds, token), token);
            Task videoTask = audioOnly
                ? Task.CompletedTask
                : Task.Run(() => StreamVideo(ffmpegExe, sourcePath, startSeconds, token), token);

            // Ticker for UI position updates
            Task clockTask = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested && _isPlaying)
                {
                    double pos = CurrentSeconds;
                    PositionChanged?.Invoke(pos);
                    if (_durationSeconds > 0 && pos >= _durationSeconds)
                        break;
                    try { await Task.Delay(40, token); } catch { break; }
                }
            }, token);

            try
            {
                await Task.WhenAll(audioTask, videoTask);
                await clockTask;
            }
            catch { }

            bool finishedNaturally = !token.IsCancellationRequested;
            if (finishedNaturally)
            {
                _currentSeconds = _durationSeconds > 0 ? _durationSeconds : CurrentSeconds;
                StopInternal(resetPosition: false);
                Dispatcher.UIThread.Post(() => PlaybackEnded?.Invoke());
            }
        }

        private void StreamAudio(string ffmpegExe, string sourcePath, double startSeconds, CancellationToken token)
        {
            try
            {
                string ssArg = startSeconds > 0.01
                    ? $"-ss {startSeconds.ToString("0.###", CultureInfo.InvariantCulture)} "
                    : string.Empty;

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegExe,
                    Arguments = $"-nostdin -hide_banner -loglevel error {ssArg}-i \"{sourcePath}\" -vn -f s16le -acodec pcm_s16le -ar 48000 -ac 2 pipe:1",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                var proc = Process.Start(psi);
                if (proc == null) return;

                var waveFormat = new WaveFormat(48000, 16, 2);
                var provider = new BufferedWaveProvider(waveFormat)
                {
                    BufferDuration = TimeSpan.FromSeconds(3),
                    DiscardOnBufferOverflow = true
                };
                var waveOut = new WaveOutEvent { DesiredLatency = 80 };
                waveOut.Volume = _isMuted ? 0f : (float)_volume;
                waveOut.Init(provider);
                waveOut.Play();

                lock (_stateLock)
                {
                    if (token.IsCancellationRequested)
                    {
                        TryKill(proc);
                        waveOut.Stop();
                        waveOut.Dispose();
                        return;
                    }
                    _audioProcess = proc;
                    _waveProvider = provider;
                    _waveOut = waveOut;
                }

                byte[] buffer = new byte[16384];
                Stream stdout = proc.StandardOutput.BaseStream;
                while (!token.IsCancellationRequested)
                {
                    int read = stdout.Read(buffer, 0, buffer.Length);
                    if (read <= 0) break;

                    while (!token.IsCancellationRequested && provider.BufferedDuration > TimeSpan.FromMilliseconds(400))
                    {
                        Thread.Sleep(15);
                    }
                    if (token.IsCancellationRequested) break;
                    provider.AddSamples(buffer, 0, read);
                }

                // Drain remaining buffered audio
                while (!token.IsCancellationRequested && provider.BufferedBytes > 0 && waveOut.PlaybackState == PlaybackState.Playing)
                {
                    Thread.Sleep(25);
                }
            }
            catch { }
        }

        private void StreamVideo(string ffmpegExe, string sourcePath, double startSeconds, CancellationToken token)
        {
            try
            {
                string ssArg = startSeconds > 0.01
                    ? $"-ss {startSeconds.ToString("0.###", CultureInfo.InvariantCulture)} "
                    : string.Empty;

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegExe,
                    Arguments = $"-nostdin -hide_banner -loglevel error {ssArg}-i \"{sourcePath}\" -an -vf \"scale={PreviewWidth}:{PreviewHeight}:force_original_aspect_ratio=decrease,pad={PreviewWidth}:{PreviewHeight}:(ow-iw)/2:(oh-ih)/2:black,fps={PreviewFps.ToString("0.##", CultureInfo.InvariantCulture)}\" -f rawvideo -pix_fmt bgra pipe:1",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                var proc = Process.Start(psi);
                if (proc == null) return;

                lock (_stateLock)
                {
                    if (token.IsCancellationRequested)
                    {
                        TryKill(proc);
                        return;
                    }
                    _videoProcess = proc;
                }

                int frameSize = PreviewWidth * PreviewHeight * 4;
                byte[] frameBuffer = new byte[frameSize];
                Stream stdout = proc.StandardOutput.BaseStream;
                long frameIndex = 0;

                while (!token.IsCancellationRequested)
                {
                    if (!ReadExact(stdout, frameBuffer, frameSize))
                        break;

                    double targetElapsed = frameIndex / PreviewFps;
                    double actualElapsed = _playbackClock?.Elapsed.TotalSeconds ?? targetElapsed;
                    double sleepMs = (targetElapsed - actualElapsed) * 1000.0;
                    if (sleepMs > 3)
                    {
                        Thread.Sleep((int)Math.Min(sleepMs, 100));
                    }

                    if (token.IsCancellationRequested) break;

                    // Copy frame into a fresh WriteableBitmap on UI thread or reuse
                    byte[] frameCopy = new byte[frameSize];
                    Buffer.BlockCopy(frameBuffer, 0, frameCopy, 0, frameSize);

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        var bmp = CreateWriteableBitmapFromBgra(frameCopy, PreviewWidth, PreviewHeight);
                        FrameReady?.Invoke(bmp);
                    }, DispatcherPriority.Render);

                    frameIndex++;
                }
            }
            catch { }
        }

        private async Task RenderSingleFrameAsync(string sourcePath, double atSeconds, CancellationToken token)
        {
            string ffmpegExe = Path.Combine(AppConfig.RuntimeFfmpegDir, "ffmpeg.exe");
            if (!File.Exists(ffmpegExe)) return;

            byte[] frame = await Task.Run(() =>
            {
                try
                {
                    string ssArg = atSeconds > 0.01
                        ? $"-ss {atSeconds.ToString("0.###", CultureInfo.InvariantCulture)} "
                        : string.Empty;

                    var psi = new ProcessStartInfo
                    {
                        FileName = ffmpegExe,
                        Arguments = $"-nostdin -hide_banner -loglevel error {ssArg}-i \"{sourcePath}\" -frames:v 1 -vf \"scale={PreviewWidth}:{PreviewHeight}:force_original_aspect_ratio=decrease,pad={PreviewWidth}:{PreviewHeight}:(ow-iw)/2:(oh-ih)/2:black\" -f rawvideo -pix_fmt bgra pipe:1",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };

                    using var proc = Process.Start(psi);
                    if (proc == null) return null;

                    int frameSize = PreviewWidth * PreviewHeight * 4;
                    byte[] buffer = new byte[frameSize];
                    bool ok = ReadExact(proc.StandardOutput.BaseStream, buffer, frameSize);
                    proc.WaitForExit(3000);
                    return ok ? buffer : null;
                }
                catch
                {
                    return null;
                }
            }, token);

            if (token.IsCancellationRequested || frame == null) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (token.IsCancellationRequested) return;
                var bmp = CreateWriteableBitmapFromBgra(frame, PreviewWidth, PreviewHeight);
                FrameReady?.Invoke(bmp);
            });
        }

        private static WriteableBitmap CreateWriteableBitmapFromBgra(byte[] bgraBytes, int width, int height)
        {
            var bmp = new WriteableBitmap(
                new PixelSize(width, height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Premul);

            using var fb = bmp.Lock();
            int stride = width * 4;
            if (fb.RowBytes == stride)
            {
                Marshal.Copy(bgraBytes, 0, fb.Address, bgraBytes.Length);
            }
            else
            {
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(bgraBytes, y * stride, fb.Address + y * fb.RowBytes, stride);
                }
            }
            return bmp;
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        private void ApplyAudioGain()
        {
            lock (_stateLock)
            {
                if (_waveOut != null)
                {
                    try { _waveOut.Volume = _isMuted ? 0f : (float)_volume; } catch { }
                }
            }
        }

        private void StopInternal(bool resetPosition)
        {
            CancellationTokenSource cts;
            Process videoProc;
            Process audioProc;
            WaveOutEvent waveOut;

            lock (_stateLock)
            {
                _isPlaying = false;
                _playbackClock?.Stop();
                _playbackClock = null;
                if (resetPosition) _currentSeconds = 0;

                cts = _playCts;
                videoProc = _videoProcess;
                audioProc = _audioProcess;
                waveOut = _waveOut;

                _playCts = null;
                _videoProcess = null;
                _audioProcess = null;
                _waveOut = null;
                _waveProvider = null;
            }

            try { cts?.Cancel(); } catch { }
            try { cts?.Dispose(); } catch { }
            TryKill(videoProc);
            TryKill(audioProc);
            if (waveOut != null)
            {
                try { waveOut.Stop(); } catch { }
                try { waveOut.Dispose(); } catch { }
            }
        }

        private static void TryKill(Process proc)
        {
            if (proc == null) return;
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch { }
            try { proc.Dispose(); } catch { }
        }

        public void Dispose()
        {
            StopInternal(resetPosition: true);
        }
    }
}
