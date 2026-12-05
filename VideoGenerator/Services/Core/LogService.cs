using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using System;
using System.Collections.ObjectModel;
using System.IO;
using VideoGenerator.Models;
using VideoGenerator.Utils;

namespace VideoGenerator.Services
{
    public enum LogLevel
    {
        Info,
        Warning,
        Error
    }

    public sealed class LogEntry
    {
        private static readonly IBrush TimestampBrushValue = new SolidColorBrush(Color.Parse("#64748B"));
        private static readonly IBrush InfoBrushValue = new SolidColorBrush(Color.Parse("#E2E8F0"));
        private static readonly IBrush WarnBrushValue = new SolidColorBrush(Color.Parse("#F59E0B"));
        private static readonly IBrush ErrorBrushValue = new SolidColorBrush(Color.Parse("#F87171"));

        public LogEntry(DateTime timestamp, LogLevel level, string message)
        {
            Timestamp = timestamp;
            Level = level;
            Message = message;
        }

        public DateTime Timestamp { get; }
        public LogLevel Level { get; }
        public string Message { get; }
        public string TimestampText => $"[{Timestamp:HH:mm:ss}]";
        public IBrush TimestampBrush => TimestampBrushValue;
        public IBrush MessageBrush => Level switch
        {
            LogLevel.Error => ErrorBrushValue,
            LogLevel.Warning => WarnBrushValue,
            _ => InfoBrushValue
        };
        public FontWeight MessageFontWeight => Level == LogLevel.Info ? FontWeight.Normal : FontWeight.SemiBold;
    }

    public class LogService
    {
        private readonly string _infoLogPath;
        private readonly string _errorLogPath;
        private readonly object _fileLock = new();

        // Centralized collections for UI binding and test compatibility
        public ObservableCollection<string> Logs { get; } = new();
        public ObservableCollection<LogEntry> Entries { get; } = new();

        public LogService()
        {
            string logsDir = AppConfig.LogsDir;
            DirectoriesCreator.CreateDirectory(logsDir);

            _infoLogPath = AppConfig.ApplicationLogPath;
            _errorLogPath = AppConfig.ApplicationErrorsPath;
        }

        public void LogInfo(string message)
        {
            WriteToFile(_infoLogPath, "INFO", message);
            AddToCollection(LogLevel.Info, message);
        }

        public void LogDebug(string message)
        {
            // Technical diagnostics remain available on disk without flooding the UI console.
            WriteToFile(_infoLogPath, "DEBUG", message);
        }

        public void LogWarn(string message)
        {
            WriteToFile(_infoLogPath, "WARN", message);
            AddToCollection(LogLevel.Warning, $"[WARN] {message}");
        }

        public void LogError(string message, Exception ex = null)
        {
            string fullMessage = message;
            if (ex != null)
            {
                fullMessage += $"{Environment.NewLine}Exception: {ex}";
            }
            WriteToFile(_errorLogPath, "ERROR", fullMessage);
            AddToCollection(LogLevel.Error, $"!!! ERROR: {message}");
        }

        public void Clear()
        {
            Dispatch(() =>
            {
                Logs.Clear();
                Entries.Clear();
            });
        }

        private void AddToCollection(LogLevel level, string message)
        {
            var now = DateTime.Now;
            Dispatch(() =>
            {
                Logs.Add(message);
                if (Logs.Count > 1000) Logs.RemoveAt(0);

                Entries.Add(new LogEntry(now, level, message));
                if (Entries.Count > 1000) Entries.RemoveAt(0);
            });
        }

        private static void Dispatch(Action action)
        {
            if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
            {
                action();
            }
            else
            {
                Dispatcher.UIThread.Post(action);
            }
        }

        private void WriteToFile(string path, string level, string message)
        {
            try
            {
                string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}{Environment.NewLine}";
                lock (_fileLock)
                {
                    File.AppendAllText(path, entry);
                }
            }
            catch
            {
                // Silence logging errors
            }
        }
    }
}
