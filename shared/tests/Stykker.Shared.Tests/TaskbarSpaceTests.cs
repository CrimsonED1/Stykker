using Stykker.Shared.Windows;
using Area = Stykker.Shared.Windows.TaskbarSpace.Area;
using Edges = Stykker.Shared.Windows.TaskbarSpace.Edges;

namespace Stykker.Shared.Tests;

// Wohin ein maximiertes randloses Fenster darf (TaskbarSpace): bis zur Taskleiste, nicht darüber
public class TaskbarSpaceTests
{
    [Fact]
    public void EndsAtTheTaskbar()
    {
        var work = new Area(0, 0, 2560, 1392);
        Assert.Equal(work, TaskbarSpace.Maximized(new Area(0, 0, 2560, 1440), work, Edges.None));
    }

    [Theory]
    [InlineData(-3840, -300, 0, 1860, 1788)]     // zweiter Bildschirm links vom Hauptbildschirm, 150 %: Leiste 72 Pixel hoch
    [InlineData(2560, 0, 6400, 2160, 2064)]      // größerer Bildschirm rechts, 200 %: Leiste 96 Pixel hoch
    public void StaysOnItsOwnScreen(int left, int top, int right, int bottom, int workBottom)
    {
        var work = new Area(left, top, right, workBottom);
        Assert.Equal(work, TaskbarSpace.Maximized(new Area(left, top, right, bottom), work, Edges.None));
    }

    [Fact]
    public void ScreenWithoutTaskbar_IsUsedCompletely()
    {
        var screen = new Area(2560, 0, 4480, 1080);
        Assert.Equal(screen, TaskbarSpace.Maximized(screen, screen, Edges.None));
    }

    [Theory]
    [InlineData(Edges.Bottom, 0, 0, 2560, 1438)]
    [InlineData(Edges.Top, 0, 2, 2560, 1440)]
    [InlineData(Edges.Left, 2, 0, 2560, 1440)]
    [InlineData(Edges.Right, 0, 0, 2558, 1440)]
    public void HiddenTaskbar_KeepsItsEdgeReachable(Edges bar, int left, int top, int right, int bottom)
    {
        var screen = new Area(0, 0, 2560, 1440);
        Assert.Equal(new Area(left, top, right, bottom), TaskbarSpace.Maximized(screen, screen, bar));
    }
}
