using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using System.Threading.Tasks;

namespace VideoGenerator.Views.Dialogs
{
    public enum MessageBoxButton
    {
        OK,
        OKCancel,
        YesNo,
        YesNoCancel
    }

    public enum MessageBoxImage
    {
        None,
        Information,
        Question,
        Warning,
        Error
    }

    public enum MessageBoxResult
    {
        None,
        OK,
        Cancel,
        Yes,
        No
    }

    public partial class ModernMessageBoxWindow : Window
    {
        public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;

        private MessageBoxResult _primaryResult = MessageBoxResult.OK;
        private MessageBoxResult _secondaryResult = MessageBoxResult.No;
        private MessageBoxResult _tertiaryResult = MessageBoxResult.Cancel;

        public ModernMessageBoxWindow()
        {
            InitializeComponent();
        }

        public ModernMessageBoxWindow(
            string message,
            string title = "VideoGenerator",
            MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.Information,
            string primaryButtonText = null,
            string secondaryButtonText = null,
            string tertiaryButtonText = null)
        {
            InitializeComponent();

            Title = string.IsNullOrWhiteSpace(title) ? "VideoGenerator" : title;
            TitleText.Text = Title;
            MessageText.Text = message ?? string.Empty;

            ConfigureIcon(icon);
            ConfigureButtons(buttons, primaryButtonText, secondaryButtonText, tertiaryButtonText);

            KeyDown += OnWindowKeyDown;
        }

        private void ConfigureIcon(MessageBoxImage icon)
        {
            switch (icon)
            {
                case MessageBoxImage.Warning:
                    IconBadge.Background = new SolidColorBrush(Color.Parse("#2B2111"));
                    IconBadge.BorderBrush = new SolidColorBrush(Color.Parse("#D97706"));
                    IconGlyph.Text = "!";
                    IconGlyph.Foreground = new SolidColorBrush(Color.Parse("#F59E0B"));
                    SubtitleText.Text = "WARNING";
                    break;
                case MessageBoxImage.Error:
                    IconBadge.Background = new SolidColorBrush(Color.Parse("#2D1418"));
                    IconBadge.BorderBrush = new SolidColorBrush(Color.Parse("#DC2626"));
                    IconGlyph.Text = "✕";
                    IconGlyph.Foreground = new SolidColorBrush(Color.Parse("#F87171"));
                    SubtitleText.Text = "ERROR";
                    break;
                case MessageBoxImage.Question:
                    IconBadge.Background = new SolidColorBrush(Color.Parse("#1F1B3A"));
                    IconBadge.BorderBrush = new SolidColorBrush(Color.Parse("#6366F1"));
                    IconGlyph.Text = "?";
                    IconGlyph.Foreground = new SolidColorBrush(Color.Parse("#818CF8"));
                    SubtitleText.Text = "CONFIRMATION";
                    break;
                default:
                    IconBadge.Background = new SolidColorBrush(Color.Parse("#132944"));
                    IconBadge.BorderBrush = new SolidColorBrush(Color.Parse("#0284C7"));
                    IconGlyph.Text = "i";
                    IconGlyph.Foreground = new SolidColorBrush(Color.Parse("#38BDF8"));
                    SubtitleText.Text = "INFORMATION";
                    break;
            }
        }

        private void ConfigureButtons(
            MessageBoxButton buttons,
            string primaryText,
            string secondaryText,
            string tertiaryText)
        {
            switch (buttons)
            {
                case MessageBoxButton.OK:
                    _primaryResult = MessageBoxResult.OK;
                    PrimaryButton.Content = primaryText ?? "OK";
                    SecondaryButton.IsVisible = false;
                    TertiaryButton.IsVisible = false;
                    break;
                case MessageBoxButton.OKCancel:
                    _primaryResult = MessageBoxResult.OK;
                    _secondaryResult = MessageBoxResult.Cancel;
                    PrimaryButton.Content = primaryText ?? "OK";
                    SecondaryButton.Content = secondaryText ?? "Cancel";
                    SecondaryButton.IsVisible = true;
                    TertiaryButton.IsVisible = false;
                    break;
                case MessageBoxButton.YesNo:
                    _primaryResult = MessageBoxResult.Yes;
                    _secondaryResult = MessageBoxResult.No;
                    PrimaryButton.Content = primaryText ?? "Yes";
                    SecondaryButton.Content = secondaryText ?? "No";
                    SecondaryButton.IsVisible = true;
                    TertiaryButton.IsVisible = false;
                    break;
                case MessageBoxButton.YesNoCancel:
                    _primaryResult = MessageBoxResult.Yes;
                    _secondaryResult = MessageBoxResult.No;
                    _tertiaryResult = MessageBoxResult.Cancel;
                    PrimaryButton.Content = primaryText ?? "Yes";
                    SecondaryButton.Content = secondaryText ?? "No";
                    TertiaryButton.Content = tertiaryText ?? "Cancel";
                    SecondaryButton.IsVisible = true;
                    TertiaryButton.IsVisible = true;
                    break;
            }
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                Result = _primaryResult;
                Close(Result);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Result = TertiaryButton.IsVisible
                    ? _tertiaryResult
                    : SecondaryButton.IsVisible ? _secondaryResult : MessageBoxResult.Cancel;
                Close(Result);
                e.Handled = true;
            }
        }

        private void PrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            Result = _primaryResult;
            Close(Result);
        }

        private void SecondaryButton_Click(object sender, RoutedEventArgs e)
        {
            Result = _secondaryResult;
            Close(Result);
        }

        private void TertiaryButton_Click(object sender, RoutedEventArgs e)
        {
            Result = _tertiaryResult;
            Close(Result);
        }
    }

    public static class ModernMessageBox
    {
        public static async Task<MessageBoxResult> ShowAsync(
            string message,
            string title = "VideoGenerator",
            MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.Information,
            Window owner = null,
            string primaryButtonText = null,
            string secondaryButtonText = null,
            string tertiaryButtonText = null)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() =>
                    ShowAsync(message, title, buttons, icon, owner, primaryButtonText, secondaryButtonText, tertiaryButtonText));
            }

            var resolvedOwner = owner ?? GetActiveWindow();
            var dialog = new ModernMessageBoxWindow(
                message, title, buttons, icon, primaryButtonText, secondaryButtonText, tertiaryButtonText);

            if (resolvedOwner != null && resolvedOwner.IsVisible)
            {
                await dialog.ShowDialog(resolvedOwner);
            }
            else
            {
                var tcs = new TaskCompletionSource<MessageBoxResult>();
                dialog.Closed += (_, _) => tcs.TrySetResult(dialog.Result);
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                dialog.Show();
                await tcs.Task;
            }

            return dialog.Result;
        }

        private static Window GetActiveWindow()
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                foreach (var w in desktop.Windows)
                {
                    if (w.IsActive && w.IsVisible) return w;
                }
                return desktop.MainWindow;
            }
            return null;
        }
    }
}
