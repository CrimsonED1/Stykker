using System.Text.Json;
using StykkerHub.Server;

namespace StykkerHub.Tests;

// Die Kachel von LLM auf der Übersicht der Zentrale (LlmTile): aus dem Zustand des Servers, ohne Server.
public class LlmTileTests
{
    private static Stykker.Shared.Modules.ModuleTile Tile(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return LlmTile.From(doc.RootElement, null);
    }

    [Theory]
    [InlineData(@"C:\models\qwen3\Qwen3-4B-Q4_K_M.gguf", "Qwen3-4B-Q4_K_M")]
    [InlineData("D:/models/Qwen3-4B-Q4_K_M.GGUF", "Qwen3-4B-Q4_K_M")]
    [InlineData("/srv/models/Llama-3.1-8B", "Llama-3.1-8B")]
    [InlineData("Qwen3-4B-Q4_K_M.gguf", "Qwen3-4B-Q4_K_M")]
    [InlineData("qwen3:8b", "qwen3:8b")]
    [InlineData("Qwen/Qwen3-8B", "Qwen/Qwen3-8B")]
    [InlineData("–", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void The_model_name_drops_the_path_and_gguf(string? model, string expected) =>
        Assert.Equal(expected, LlmTile.ModelName(model));

    [Fact]
    public void The_headline_names_the_model_file_without_its_folders()
    {
        var tile = Tile("""{"servers":[{"name":"local","online":true,"backend":"llama.cpp","model":"C:\\models\\a\\Qwen3-4B-Q4_K_M.gguf"}]}""");
        Assert.Equal("Qwen3-4B-Q4_K_M · llama.cpp", tile.Headline);
        Assert.Equal(new[] { "1 of 1 model servers online" }, tile.Lines);
    }

    [Fact]
    public void Several_running_servers_are_counted_and_each_gets_a_line()
    {
        var tile = Tile("""
            {"servers":[
              {"name":"a","online":true,"backend":"llama.cpp","model":"C:\\m\\Qwen3-4B.gguf"},
              {"name":"b","online":false,"backend":"ollama","model":"x"},
              {"name":"c","online":true,"backend":"ollama","model":"qwen3:8b"}]}
            """);
        Assert.Equal("2 models running", tile.Headline);
        Assert.Equal(new[] { "Qwen3-4B · llama.cpp", "qwen3:8b · ollama", "2 of 3 model servers online" }, tile.Lines);
    }

    [Fact]
    public void More_than_three_running_servers_end_in_a_count()
    {
        var servers = string.Join(",", Enumerable.Range(1, 5).Select(i => $$"""{"name":"s{{i}}","online":true,"backend":"","model":"m{{i}}"}"""));
        var tile = Tile($$"""{"servers":[{{servers}}]}""");
        Assert.Equal("5 models running", tile.Headline);
        Assert.Equal(new[] { "m1", "m2", "m3", "+2 more", "5 of 5 model servers online" }, tile.Lines);
    }

    [Fact]
    public void Without_a_model_the_headline_takes_the_server_name()
    {
        var tile = Tile("""{"servers":[{"name":"local","online":true,"backend":"","model":"–"}]}""");
        Assert.Equal("local", tile.Headline);
    }

    [Fact]
    public void Without_a_server_the_tile_says_where_to_add_one_instead_of_0_of_0()
    {
        var tile = Tile("""{"servers":[],"proxy":{"port":17500}}""");
        Assert.Equal("No model server", tile.Headline);
        Assert.Equal(new[] { "Add one on the LLM page." }, tile.Lines);
        Assert.Contains(tile.Metrics!, m => m.Label == "Proxy" && m.Value == ":17500");
    }
}
