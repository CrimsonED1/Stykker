using StykkerHub.Server;

namespace StykkerHub.Tests;

// Die Kachel des Starters zählt laufende Programme nach Ordner, wie der Starter selbst (StarterList).
public class StarterListTests
{
    private static string Json(string programs) => "{\"schemaVersion\":1,\"programs\":[" + programs + "]}";

    private static List<StarterList.Entry> Read(string json)
    {
        string file = Path.Combine(Path.GetTempPath(), "starter-test-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        File.WriteAllText(file, json);
        try { return StarterList.Read(file); }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_program_without_a_local_copy_runs_from_the_folder_of_its_source()
    {
        if (!OperatingSystem.IsWindows()) return;
        var programs = Read(Json("""
            {"id":"copy","name":"Copied","copyToLocal":true,"sourceExe":"D:\\src\\copy\\copy.exe"},
            {"id":"inplace","name":"In place","copyToLocal":false,"sourceExe":"D:\\tools\\web\\node.exe"}
            """));
        Assert.Null(programs[0].Folder);
        Assert.Equal(@"D:\tools\web", programs[1].Folder);

        var files = new[] { @"C:\Starter\copy\v3\copy.exe", @"D:\tools\web\node.exe" };
        Assert.Equal(2, StarterList.CountRunning(programs, @"C:\Starter", files));
    }

    [Fact]
    public void A_process_from_the_source_folder_does_not_count_for_a_copied_program()
    {
        if (!OperatingSystem.IsWindows()) return;
        var programs = Read(Json("""{"id":"copy","name":"Copied","copyToLocal":true,"sourceExe":"D:\\src\\copy\\copy.exe"}"""));
        Assert.Equal(0, StarterList.CountRunning(programs, @"C:\Starter", [@"D:\src\copy\copy.exe", @"C:\Starter\copyother\x.exe"]));
    }

    [Fact]
    public void A_missing_or_broken_list_has_no_programs()
    {
        Assert.Empty(StarterList.Read(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N") + ".json")));
        Assert.Empty(Read("{ not json"));
    }

    // Eine unbekannte Aktion wird nicht ausgeführt und gilt als "nicht gefunden" (404), nicht als Konflikt.
    [Fact]
    public async Task AnUnknownStarterActionIsNotFound() =>
        await Assert.ThrowsAsync<KeyNotFoundException>(() => new StarterService().RunAsync("format", CancellationToken.None));
}
