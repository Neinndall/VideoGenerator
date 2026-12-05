using Avalonia.Data.Converters;
using Avalonia.Media;
using System;
using System.Globalization;

namespace VideoGenerator.Views.Converters
{
    public class StatusToBrushConverter : IValueConverter
    {
        private static readonly IBrush ReadyBrush = new SolidColorBrush(Color.Parse("#34D399"));
        private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
        private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#F87171"));
        private static readonly IBrush InfoBrush = new SolidColorBrush(Color.Parse("#38BDF8"));

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string s = value?.ToString() ?? string.Empty;
            if (s.Contains("Ready", StringComparison.OrdinalIgnoreCase) || s.Contains("Done", StringComparison.OrdinalIgnoreCase))
                return ReadyBrush;
            if (s.Contains("Missing", StringComparison.OrdinalIgnoreCase) || s.Contains("Needs", StringComparison.OrdinalIgnoreCase) || s.Contains("No Audio", StringComparison.OrdinalIgnoreCase))
                return WarnBrush;
            if (s.Contains("Error", StringComparison.OrdinalIgnoreCase) || s.Contains("Fail", StringComparison.OrdinalIgnoreCase))
                return ErrorBrush;
            return InfoBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
