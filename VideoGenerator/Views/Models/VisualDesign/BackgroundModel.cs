using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Media.Imaging;

namespace VideoGenerator.Views.Models
{
    public partial class BackgroundModel : ObservableObject
    {
        [ObservableProperty]
        private string _previewText = "First Encounter · Aatrox";

        [ObservableProperty]
        private Bitmap _previewImage;

        [ObservableProperty]
        private string _customBackgroundPath;

        [ObservableProperty]
        private System.Collections.ObjectModel.ObservableCollection<string> _fontNames = new();

        [ObservableProperty]
        private string _selectedFontName = "Segoe UI";

        [ObservableProperty]
        private bool _showGuides = false;
    }
}
