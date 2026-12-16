using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 10: Diff gegen das Ursprungsprofil, Variantenvorschlag, Favoriten
[TestClass]
public class N133_ProfileDiffTests
{
    [TestMethod]
    public void DiffNamesChangesInShortForm()
    {
        var d = ProfileDiff.Of(["-m", "a.gguf", "-c", "8192", "-ngl", "99", "--mlock"], ["-m", "a.gguf", "--ctx-size", "32768", "-ngl", "40", "-fa"]);
        CollectionAssert.AreEqual(new[] { "ctx 8k → 32k", "-ngl 99 → 40", "+ -fa", "− --mlock" }, d.Select(c => c.Text).ToArray());
        Assert.AreEqual(0, ProfileDiff.Of(["-c", "8192"], ["--ctx-size", "8192"]).Count, "aliases are the same flag");
    }

    [TestMethod]
    public void SuggestionFollowsTheChange()
    {
        Assert.AreEqual(ProfileDiff.LongContext, ProfileDiff.Suggest(["-c", "8192"], ["-c", "65536"]));
        Assert.AreEqual(ProfileDiff.LowVram, ProfileDiff.Suggest(["-ngl", "99"], ["-ngl", "30"]));
        Assert.AreEqual(ProfileDiff.LowVram, ProfileDiff.Suggest(["-c", "8192"], ["-c", "8192", "--n-cpu-moe", "12"]));
        Assert.AreEqual(ProfileDiff.Fast, ProfileDiff.Suggest(["-c", "32768"], ["-c", "8192", "-fa"]));
        Assert.AreEqual("qwen · low VRAM", ProfileDiff.VariantName("qwen · fast", ProfileDiff.LowVram));
    }

    [TestMethod]
    public void OriginIsTheClosestProfileOfTheSameModel()
    {
        var a = new Profile { Name = "A", Program = "llama-server", Args = ["-m", "x.gguf", "-c", "8192", "-ngl", "10"] };
        var b = new Profile { Name = "B", Program = "llama-server", Args = ["-m", "x.gguf", "-c", "8192"] };
        var c = new Profile { Name = "C", Program = "llama-server", Args = ["-m", "y.gguf", "-c", "16384"] };
        Assert.AreEqual("B", ProfileDiff.Origin([a, b, c], "llama-server", ["-m", "x.gguf", "-c", "16384"])?.Name);
        Assert.IsNull(ProfileDiff.Origin([a, b, c], "llama-server", ["-m", "z.gguf"]));
    }

    [TestMethod]
    public void AtMostNineFavorites()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stykker-n133-" + Guid.NewGuid().ToString("N"));
        try
        {
            var lib = new Library(dir);
            var ids = new List<Guid>();
            for (int i = 0; i < 10; i++)
                ids.Add(lib.AddProfile(new HistoryEntry { Program = "llama-server", Args = ["-m", $"m{i}.gguf"], Name = $"p{i}" }, null, DateTime.Now)!.Id);
            for (int i = 0; i < 9; i++) Assert.IsTrue(lib.SetFavorite(ids[i], true));
            Assert.IsFalse(lib.SetFavorite(ids[9], true));
            Assert.AreEqual(9, lib.Favorites.Count);
            Assert.AreEqual("p0", lib.Favorites[0].Name);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
