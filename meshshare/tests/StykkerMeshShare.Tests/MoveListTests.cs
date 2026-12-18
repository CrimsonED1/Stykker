using StykkerMeshShare.Server;

namespace StykkerMeshShare.Tests;

// /api/files/move: nur vollständige Paare zählen; bleibt keins übrig, antwortet die Schnittstelle 400.
public class MoveListTests
{
    [Fact]
    public void MissingOrEmptyMovesGiveNothingToMove()
    {
        Assert.Empty(UiEndpoints.MoveList(new MoveRequest(null)));
        Assert.Empty(UiEndpoints.MoveList(new MoveRequest([])));
        Assert.Empty(UiEndpoints.MoveList(new MoveRequest([null!, new MoveItem(null, "b"), new MoveItem("a", " ")])));
    }

    [Fact]
    public void CompletePairsAreKept() =>
        Assert.Equal([("a.txt", "x/a.txt")], UiEndpoints.MoveList(new MoveRequest([new MoveItem("a.txt", "x/a.txt"), new MoveItem("b", null)])));
}
