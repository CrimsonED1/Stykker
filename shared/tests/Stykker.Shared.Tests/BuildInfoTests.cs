namespace Stykker.Shared.Tests;

public class BuildInfoTests
{
    // Mittags in UTC: der Tag ist in fast jeder Zeitzone derselbe
    private const string Commit = "4f7da3a 2026-12-23T12:00:00+00:00";

    [Fact]
    public void VersionAndCommitAreShown()
    {
        var b = BuildInfo.Parse("0.4.0", Commit, changed: false);
        var local = DateTimeOffset.Parse("2026-12-23T12:00:00+00:00", System.Globalization.CultureInfo.InvariantCulture).ToLocalTime();
        Assert.Equal($"4f7da3a · {local.Day} Dec", b.Label);
        Assert.Equal($"0.4.0 · 4f7da3a · {local:yyyy-MM-dd HH:mm}", b.Text);
        Assert.DoesNotContain("not committed", b.Tip);
    }

    [Fact]
    public void ChangesWithoutACommitAreMarked()
    {
        var b = BuildInfo.Parse("0.4.0", Commit, changed: true);
        Assert.StartsWith("4f7da3a+ · ", b.Label);
        Assert.Contains("4f7da3a+", b.Text);
        Assert.Contains("not committed", b.Tip);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void WithoutGitOnlyTheVersionIsShown(string? commit)
    {
        var b = BuildInfo.Parse("0.4.0", commit, changed: false);
        Assert.Equal("v0.4.0", b.Label);
        Assert.Equal("0.4.0", b.Text);
    }

    [Fact]
    public void AnUnreadableDateLeavesTheCommit() => Assert.Equal("4f7da3a", BuildInfo.Parse("0.4.0", "4f7da3a gestern", changed: false).Label);

    [Fact]
    public void TheVersionComesFromTheToolWithoutItsSuffix() => Assert.DoesNotContain("+", BuildInfo.Of(typeof(BuildInfo).Assembly).Version);
}
