using StykkerMeshShare.Server;

namespace StykkerMeshShare.Tests;

// Der Scan im Timer darf den Prozess nie beenden: jede Ausnahme wird gemeldet, nicht geworfen.
public class FolderWatcherTests
{
    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(ArgumentException))]
    public void AFailingScanIsReportedNotThrown(Type kind)
    {
        var reports = new List<string>();
        bool ok = FolderWatcher.Guarded(() => throw (Exception)Activator.CreateInstance(kind, "broken")!, reports.Add);
        Assert.False(ok);
        Assert.Single(reports);
        Assert.Contains("broken", reports[0]);
    }

    [Fact]
    public void AGoodScanSaysSo() => Assert.True(FolderWatcher.Guarded(() => { }, _ => throw new Xunit.Sdk.XunitException("no report expected")));
}
