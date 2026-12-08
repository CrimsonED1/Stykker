using StykkerMeshShare.Server;

namespace StykkerMeshShare.Tests;

// Zeile und Kennzahl zu den anderen PCs auf der Kachel in der Zentrale (MeshShareModule.PeerText).
public class TileTextTests
{
    [Theory]
    [InlineData(0, 0, 0, "No other PC yet", "–")]
    [InlineData(0, 0, 2, "No other PC connected", "0/2")]   // bekannt aus früheren Abgleichen, gerade keine Adresse
    [InlineData(1, 1, 2, "1 of 2 PCs online", "1/2")]
    [InlineData(0, 2, 2, "0 of 2 PCs online", "0/2")]
    [InlineData(2, 3, 0, "2 of 3 PCs online", "2/3")]        // neue Gegenstelle, noch nie abgeglichen
    public void The_tile_counts_known_pcs_too(int online, int peers, int known, string line, string metric) =>
        Assert.Equal((line, metric), MeshShareModule.PeerText(online, peers, known));
}
