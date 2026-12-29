using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using StykkerLlm.Core;
using StykkerLlm.Server;
using StykkerLlm.Server.Components;

namespace StykkerLlm.Tests;

// Bausteine mit laufenden Werten: Blazor überspringt einen Baustein ohne geänderte Parameter, wenn die Seite neu zeichnet.
// So stand die Hardware-Leiste auf den Werten vom Öffnen der Seite, während der Rest weiterlief.
[TestClass]
[SupportedOSPlatform("windows")]
public class N142_LiveComponentTests
{
    private static string Components() => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "StykkerLlm.Web", "Components");

    // Zeichnen sich beim Öffnen oder über einen Parameter mit laufenden Objekten neu; keine stehenden Messwerte
    private static readonly HashSet<string> Exempt = new() { "App", "CommandPalette", "ClientDialog", "FitDialog", "ModelView" };

    [TestMethod]
    public void ComponentsReadingTheHost_HaveATimerOrATick()
    {
        var files = Directory.GetFiles(Components(), "*.razor", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);
        int ticked = 0;
        foreach (var (file, text) in files)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (Regex.IsMatch(text, @"^@page\b", RegexOptions.Multiline) || Exempt.Contains(name) || !text.Contains("Host.") || text.Contains("new Timer(")) continue;
            StringAssert.Matches(text, new Regex(@"\[Parameter[^\]]*\] public int Tick\b"), $"{name} liest Host ohne eigenen Takt und ohne Tick");
            foreach (var use in files.Values.SelectMany(t => Regex.Matches(t, $@"<{name}\b[^>]*>")))
                StringAssert.Contains(use.Value, "Tick=\"Host.Engine.Ticks\"");
            ticked++;
        }
        Assert.IsTrue(ticked >= 2, "HwRail und HwMiniBar");
    }

    [TestMethod]
    public Task HwRail_FollowsTheMeasurements() => Follows<HwRail>();

    [TestMethod]
    public Task HwMiniBar_FollowsTheMeasurements() => Follows<HwMiniBar>();

    private static async Task Follows<T>() where T : IComponent
    {
        if (!OperatingSystem.IsWindows()) Assert.Inconclusive("EngineHost mit Windows-Ablage");
        var sim = new SimHost(SimServerSpec.Defaults(), seed: 1, autoStep: false);
        using var host = new EngineHost(sim.Paths, sim: sim, pairingFile: Path.Combine(sim.Paths.Root, "pairing.dat"));
        await host.Engine.TickAsync();
        await using var services = new ServiceCollection().AddLogging().AddSingleton(host).AddSingleton<IJSRuntime>(new NoJs()).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        Page<T>.Last = null;
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<Page<T>>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Host"] = host }));
            var before = root.ToHtmlString();
            StringAssert.Contains(before, Value(host));
            var first = Value(host);
            for (int i = 0; i < 40 && Value(host) == first; i++)
            {
                sim.World.Step(DateTime.Now.AddSeconds(i + 1));
                await host.Engine.TickAsync();
            }
            Assert.AreNotEqual(first, Value(host), "der Simulator ändert die Messwerte");
            Page<T>.Last!.Redraw();
            StringAssert.Contains(root.ToHtmlString(), Value(host), "die Leiste zeigt den neuen Wert ohne Klick");
        });
    }

    private static string Value(EngineHost h) =>
        ">" + System.Text.Encodings.Web.HtmlEncoder.Default.Encode(MiniBar.Build(h.Engine.Gpu, h.Engine.Sys, h.Engine.Disks, h.Engine.Net).First(c => c.Key == "cpu").Value) + "<";

    // Wie MainLayout: zeichnet sich neu und reicht den Zähler der Messungen weiter
    private sealed class Page<T> : ComponentBase where T : IComponent
    {
        public static Page<T>? Last;
        [Parameter] public EngineHost Host { get; set; } = null!;
        protected override void OnInitialized() => Last = this;
        public void Redraw() => StateHasChanged();
        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<T>(0);
            b.AddComponentParameter(1, "Tick", Host.Engine.Ticks);
            b.CloseComponent();
        }
    }

    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => throw new InvalidOperationException();
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken ct, object?[]? args) => throw new InvalidOperationException();
    }
}
