using Microsoft.Extensions.Logging;
using Stykker.Shared.Logging;

namespace Stykker.Shared.Tests;

public class FileLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "stykker-filelog-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private FileLogOptions Options(ManualTime time) => new()
    {
        Directory = _dir,
        FilePrefix = "demo",
        RetentionDays = 14,
        OwnCategoryPrefix = "Demo.",
        Time = time,
    };

    [Fact]
    public void WritesOneLinePerEntryIntoTheFileOfTheDay()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 3, 5, 14, 30, 7, TimeSpan.Zero));
        using (var provider = new FileLoggerProvider(Options(time)))
        {
            var log = provider.CreateLogger("Demo.Services.Worker");
            log.LogInformation("started {N}", 3);
            log.LogError(new InvalidOperationException("boom"), "failed");
        }

        var lines = File.ReadAllLines(Path.Combine(_dir, "demo-20260305.log"));
        Assert.Equal(2, lines.Length);
        Assert.Equal("14:30:07 INFO Worker: started 3", lines[0]);
        Assert.Equal("14:30:07 ERRO Worker: failed | InvalidOperationException: boom", lines[1]);
    }

    [Fact]
    public void OtherCategoriesNeedWarningOwnOnesOnlyInformation()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 3, 5, 9, 0, 0, TimeSpan.Zero));
        using (var provider = new FileLoggerProvider(Options(time)))
        {
            var own = provider.CreateLogger("Demo.Thing");
            var other = provider.CreateLogger("Microsoft.Hosting.Lifetime");
            Assert.False(own.IsEnabled(LogLevel.Debug));
            Assert.True(own.IsEnabled(LogLevel.Information));
            Assert.False(other.IsEnabled(LogLevel.Information));
            Assert.True(other.IsEnabled(LogLevel.Warning));
        }
    }

    [Fact]
    public void ANewDayStartsANewFileAndDeletesOldOnes()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 3, 5, 23, 59, 0, TimeSpan.Zero));
        Directory.CreateDirectory(_dir);
        var old = Path.Combine(_dir, "demo-20260101.log");
        var fresh = Path.Combine(_dir, "demo-20260301.log");
        var foreign = Path.Combine(_dir, "other-20260101.log");
        foreach (var f in new[] { old, fresh, foreign }) File.WriteAllText(f, "x");
        File.SetLastWriteTime(old, new DateTime(2026, 1, 1));
        File.SetLastWriteTime(foreign, new DateTime(2026, 1, 1));
        File.SetLastWriteTime(fresh, new DateTime(2026, 3, 1));

        using (var provider = new FileLoggerProvider(Options(time)))
        {
            Assert.False(File.Exists(old));      // schon beim Start aufgeräumt
            Assert.True(File.Exists(fresh));
            Assert.True(File.Exists(foreign));   // fremde Präfixe bleiben unberührt

            var log = provider.CreateLogger("Demo.A");
            log.LogInformation("before midnight");
            WaitFor(() => File.Exists(Path.Combine(_dir, "demo-20260305.log")));

            time.Now = time.Now.AddMinutes(2);   // 00:01 am nächsten Tag
            File.SetLastWriteTime(fresh, new DateTime(2026, 2, 1));   // jetzt älter als 14 Tage
            log.LogInformation("after midnight");
        }

        Assert.Contains("before midnight", File.ReadAllText(Path.Combine(_dir, "demo-20260305.log")));
        Assert.Contains("after midnight", File.ReadAllText(Path.Combine(_dir, "demo-20260306.log")));
        Assert.False(File.Exists(fresh));        // beim Tageswechsel gelöscht
    }

    [Fact]
    public void TheDirectoryIsRequired()
    {
        Assert.Throws<ArgumentException>(() => new FileLoggerProvider(new FileLogOptions()));
    }

    private static void WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until) Thread.Sleep(10);
    }
}
