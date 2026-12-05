using VideoGenerator.Views.Dialogs;
using Xunit;

namespace VideoGenerator.Tests.Views;

public sealed class ModernMessageBoxTests
{
    [Fact]
    public void MessageBoxEnumsExposeExpectedValues()
    {
        Assert.NotEqual(MessageBoxResult.Yes, MessageBoxResult.No);
        Assert.NotEqual(MessageBoxButton.OK, MessageBoxButton.YesNoCancel);
        Assert.NotEqual(MessageBoxImage.Information, MessageBoxImage.Error);
    }
}
