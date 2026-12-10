using Xunit;

namespace WinGovernor.Tests;

public class WindowScaleTests
{
    [Theory]
    [InlineData(1920, 1040, 1)]          // large screens are never enlarged
    [InlineData(1093, 574, 1)]           // 1366x768 at 125%
    [InlineData(540, 560, 0.5)]          // limited by width
    [InlineData(1080, 280, 0.5)]         // limited by height
    public void Interface_shrinks_only_when_the_window_is_too_small(double width, double height, double expected) =>
        Assert.Equal(expected, MainWindow.FitScale(width, height), 3);
}
