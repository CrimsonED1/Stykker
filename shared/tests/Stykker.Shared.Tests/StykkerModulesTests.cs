using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stykker.Shared.Modules;

namespace Stykker.Shared.Tests;

// Die Module im Prozess der Zentrale (docs/plan-hub-module.md): Pfad → Modul (für die Rolle je Modul), Kacheln, die zu
// spät kommen oder scheitern, und Module, die beim Laden scheitern.
public class StykkerModulesTests
{
    private static readonly string[] Ids = ["display", "sys"];

    [Theory]
    [InlineData("/display/", "display")]
    [InlineData("/display", "display")]
    [InlineData("/display/api/displays/ab12cd34", "display")]
    [InlineData("/DISPLAY/api/displays", "display")]
    [InlineData("/api/hub/modules/display/actions/toggle:ab", "display")]
    [InlineData("/sys/api/snapshot", "sys")]
    [InlineData("/displays/", null)]          // nur der ganze Abschnitt zählt
    [InlineData("/api/snapshot", null)]       // die Zentrale selbst
    [InlineData("/api/hub/modules", null)]    // die Liste der Kacheln gehört der Zentrale
    [InlineData("/hub", null)]
    [InlineData("/", null)]
    [InlineData("", null)]
    public void APathBelongsToItsModule(string path, string? expected) =>
        Assert.Equal(expected, StykkerModules.ModuleOfPath(path, Ids));

    [Theory]
    [InlineData("display", true)]
    [InlineData("mesh-share2", true)]
    [InlineData("", false)]
    [InlineData("Display", false)]
    [InlineData("a/b", false)]
    [InlineData("api", true)]
    public void IdsAreSmallAndSafe(string id, bool valid) => Assert.Equal(valid, StykkerModules.ValidId(id));

    [Fact]
    public async Task ASlowTileSaysNoAnswer()
    {
        var tile = await StykkerModules.SafeTileAsync(() => { Thread.Sleep(1000); return new ModuleTile(TileState.Ok, "late"); },
            TimeSpan.FromMilliseconds(100));
        Assert.Equal(TileState.Bad, tile.State);
        Assert.Equal("No answer.", tile.Headline);
    }

    [Fact]
    public async Task AFailingTileShowsItsMessage()
    {
        var tile = await StykkerModules.SafeTileAsync(() => throw new InvalidOperationException("broken"), TimeSpan.FromSeconds(1));
        Assert.Equal(TileState.Bad, tile.State);
        Assert.Equal("broken", tile.Headline);
    }

    [Fact]
    public async Task AModuleThatFailsToLoadShowsAProblemAndTheOthersStay()
    {
        var log = new List<string>();
        var modules = new StykkerModules([new FakeModule("good"), new FakeModule("bad", failLoad: true)], log.Add);
        modules.AddServices(new ServiceCollection(), info => new ModuleContext(Path.GetTempPath()));

        var tiles = await modules.TilesAsync();
        Assert.Equal(2, tiles.Count);
        Assert.Contains(log, l => l.Contains("bad") && l.Contains("load failed"));
        var bad = (ModuleTile)tiles[1].GetType().GetProperty("tile")!.GetValue(tiles[1])!;
        var good = (ModuleTile)tiles[0].GetType().GetProperty("tile")!.GetValue(tiles[0])!;
        Assert.Equal(TileState.Bad, bad.State);
        Assert.Equal(TileState.Ok, good.State);
    }

    [Fact]
    public void AnUnknownActionIsNotFoundAndAFailedOneAConflict()
    {
        Assert.Equal(404, StykkerModules.ActionErrorStatus(new KeyNotFoundException("Unknown action.")));
        Assert.Equal(409, StykkerModules.ActionErrorStatus(new InvalidOperationException("The Starter is not running.")));
        Assert.Equal(409, StykkerModules.ActionErrorStatus(new TimeoutException()));
    }

    [Fact]
    public void DuplicateAndInvalidIdsAreNotLoaded()
    {
        var log = new List<string>();
        var modules = new StykkerModules([new FakeModule("one"), new FakeModule("one"), new FakeModule("Bad Id")], log.Add);
        Assert.Single(modules.All);
        Assert.Equal(2, log.Count);
    }

    private sealed class FakeModule(string id, bool failLoad = false) : IStykkerModule
    {
        public ModuleInfo Info { get; } = new(id, id, "test", "--m-test");
        public void AddServices(IServiceCollection services, ModuleContext ctx)
        {
            if (failLoad) throw new InvalidOperationException("cannot load");
        }
        public void Map(IEndpointRouteBuilder routes) { }
        public Task StartAsync(IServiceProvider services, CancellationToken ct) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
        public ModuleTile Tile() => new(TileState.Ok, "fine");
        public Task<ModuleTile> RunAsync(string actionId, CancellationToken ct) => Task.FromResult(Tile());
    }
}
