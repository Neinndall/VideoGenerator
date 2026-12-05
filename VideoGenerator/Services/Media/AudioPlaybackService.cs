using FFMpegCore;
using NAudio.Wave;
using NVorbis;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VideoGenerator.Models;

namespace VideoGenerator.Services
{
    /// <summary>
    /// Lightweight cross-format audio player backed by NAudio and NVorbis,
    /// with transparent FFmpeg WAV fallback for uncommon codecs.
    /// </summary>
    public sealed class AudioPlaybackService : IDisposable
    {
        private sealed class VorbisSampleProvider : ISampleProvider, IDisposable
        {
            private readonly VorbisReader _vorbis;
            public WaveFormat WaveFormat { get; }

            public VorbisSampleProvider(string path)
            {
                _vorbis = new VorbisReader(path);
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(_vorbis.SampleRate, _vorbis.Channels);
            }

            public TimeSpan CurrentTime
            {
                get => _vorbis.TimePosition;
                set => _vorbis.TimePosition = value;
            }

            public TimeSpan TotalTime => _vorbis.TotalTime;

            public int Read(float[] buffer, int offset, int count) => _vorbis.ReadSamples(buffer, offset, count);

            public void Dispose() => _vorbis.Dispose();
        }

        private readonly VideoService _videoService;
        private readonly object _sync = new();
        private WaveOutEvent _output;
        private IDisposable _reader;
        private string _tempWavPath;
        private bool _isStopping;
        private float _volume = 1.0f;

        public event Action PlaybackEnded;

        public bool IsPlaying
        {
            get
            {
                lock (_sync)
                {
                    return _output?.PlaybackState == PlaybackState.Playing;
                }
            }
        }

        public float Volume
        {
            get => _volume;
            set
            {
                _volume = Math.Clamp(value, 0f, 1f);
                lock (_sync)
                {
                    if (_output != null)
                    {
                        try { _output.Volume = _volume; } catch { }
                    }
                }
            }
        }

        public AudioPlaybackService(VideoService videoService = null)
        {
            _videoService = videoService;
        }

        public async Task PlayFileAsync(string audioPath, TimeSpan? startAt = null, CancellationToken cancellationToken = default)
        {
            Stop();

            if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
                throw new FileNotFoundException("Audio file not found.", audioPath);

            string ext = Path.GetExtension(audioPath).ToLowerInvariant();
            string tempFile = null;
            IDisposable reader = null;

            try
            {
                var output = new WaveOutEvent { Volume = _volume };

                if (ext == ".ogg")
                {
                    try
                    {
                        var vorbis = new VorbisSampleProvider(audioPath);
                        if (startAt.HasValue && startAt.Value > TimeSpan.Zero && startAt.Value < vorbis.TotalTime)
                            vorbis.CurrentTime = startAt.Value;
                        reader = vorbis;
                        output.Init(vorbis);
                    }
                    catch
                    {
                        if (_videoService != null)
                        {
                            await _videoService.EnsureBinariesReadyAsync();
                            tempFile = await ConvertToTempWavAsync(audioPath);
                            var afr = new AudioFileReader(tempFile);
                            if (startAt.HasValue && startAt.Value > TimeSpan.Zero && startAt.Value < afr.TotalTime)
                                afr.CurrentTime = startAt.Value;
                            reader = afr;
                            output.Init(afr);
                        }
                        else throw;
                    }
                }
                else if (ext is ".wav" or ".mp3" or ".m4a" or ".aac" or ".wma" or ".aiff")
                {
                    var afr = new AudioFileReader(audioPath);
                    if (startAt.HasValue && startAt.Value > TimeSpan.Zero && startAt.Value < afr.TotalTime)
                        afr.CurrentTime = startAt.Value;
                    reader = afr;
                    output.Init(afr);
                }
                else if (_videoService != null)
                {
                    await _videoService.EnsureBinariesReadyAsync();
                    tempFile = await ConvertToTempWavAsync(audioPath);
                    var afr = new AudioFileReader(tempFile);
                    if (startAt.HasValue && startAt.Value > TimeSpan.Zero && startAt.Value < afr.TotalTime)
                        afr.CurrentTime = startAt.Value;
                    reader = afr;
                    output.Init(afr);
                }
                else
                {
                    var afr = new AudioFileReader(audioPath);
                    reader = afr;
                    output.Init(afr);
                }

                cancellationToken.ThrowIfCancellationRequested();
                output.PlaybackStopped += OnPlaybackStopped;

                lock (_sync)
                {
                    _reader = reader;
                    _output = output;
                    _tempWavPath = tempFile;
                    _isStopping = false;
                }

                output.Play();
            }
            catch
            {
                reader?.Dispose();
                TryDeleteTemp(tempFile);
                throw;
            }
        }

        public void Stop()
        {
            WaveOutEvent output;
            IDisposable reader;
            string tempFile;

            lock (_sync)
            {
                _isStopping = true;
                output = _output;
                reader = _reader;
                tempFile = _tempWavPath;
                _output = null;
                _reader = null;
                _tempWavPath = null;
            }

            if (output != null)
            {
                output.PlaybackStopped -= OnPlaybackStopped;
                try { output.Stop(); } catch { }
                try { output.Dispose(); } catch { }
            }

            try { reader?.Dispose(); } catch { }
            TryDeleteTemp(tempFile);
        }

        private void OnPlaybackStopped(object sender, StoppedEventArgs e)
        {
            bool notify;
            lock (_sync)
            {
                notify = !_isStopping && ReferenceEquals(sender, _output);
            }
            if (notify) PlaybackEnded?.Invoke();
        }

        private static async Task<string> ConvertToTempWavAsync(string sourcePath)
        {
            string tempWav = AppConfig.CreateTemporaryWavPath();
            bool ok = await FFMpegArguments
                .FromFileInput(sourcePath)
                .OutputToFile(tempWav, true, o => o.WithCustomArgument("-c:a pcm_s16le"))
                .ProcessAsynchronously();
            if (!ok || !File.Exists(tempWav))
                throw new InvalidOperationException("FFmpeg audio conversion failed.");
            return tempWav;
        }

        private static void TryDeleteTemp(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        public void Dispose() => Stop();
    }
}
