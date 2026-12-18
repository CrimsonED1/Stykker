using StykkerMeshShare.Server;

namespace StykkerMeshShare.Tests;

// Hintergrundschleifen der Peer-Verwaltung: ein Fehler wird gemeldet und die Schleife läuft neu an.
public class SurviveTests
{
    [Fact]
    public async Task AFailingLoopIsReportedAndStartedAgain()
    {
        int runs = 0;
        var reports = new List<string>();
        await PeerManager.Survive("test", _ =>
        {
            if (++runs < 3) throw new InvalidOperationException("broken");
            return Task.CompletedTask;
        }, CancellationToken.None, reports.Add, TimeSpan.FromMilliseconds(1));
        Assert.Equal(3, runs);
        Assert.Equal(2, reports.Count);
        Assert.Contains("test failed", reports[0]);
        Assert.Contains("broken", reports[0]);
    }

    [Fact]
    public async Task StoppingEndsTheLoopQuietly()
    {
        using var stop = new CancellationTokenSource();
        var reports = new List<string>();
        var run = PeerManager.Survive("test", async ct => await Task.Delay(Timeout.Infinite, ct), stop.Token, reports.Add);
        stop.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(reports);
    }
}
