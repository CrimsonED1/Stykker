using System.Text;
using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// N121 – Bilder werden nur umgeleitet oder beschrieben, wenn das antwortende Modell sie nicht selbst lesen kann
[TestClass]
public class N121_VisionOnlyWhenNeededTests
{
    private static ProxyTarget Def(bool? vision, bool ready = true) =>
        new("main|m", "http://127.0.0.1:1", "main-model", BackendKind.LlamaCpp, ready, false, Vision: vision);
    private static readonly ProxyTarget Eye = new("eye|v", "http://127.0.0.1:2", "vision-model", BackendKind.LlamaCpp, true, false, Vision: true);
    private static readonly ProxyTarget Blind = new("blind|b", "http://127.0.0.1:3", "blind-model", BackendKind.LlamaCpp, true, false, Vision: false);

    private static byte[] Img(string model = "stykker") => Encoding.UTF8.GetBytes(
        "{\"model\":\"" + model + "\",\"messages\":[{\"role\":\"user\",\"content\":[{\"type\":\"image_url\",\"image_url\":{\"url\":\"data:image/png;base64,AAA\"}}]}]}");

    private static RouterProxy Proxy(params ProxyTarget[] targets)
    {
        var p = new RouterProxy(0);
        p.SetTargets(targets, targets[0].Key, null, Eye.Key);
        return p;
    }

    [TestMethod]
    public void Props_report_vision_from_modalities()
    {
        Assert.AreEqual(true, LlamaProps.Parse("{\"build_info\":\"b1\",\"modalities\":{\"vision\":true,\"audio\":false}}")!.Vision);
        Assert.AreEqual(false, LlamaProps.Parse("{\"build_info\":\"b1\",\"modalities\":{\"vision\":false}}")!.Vision);
        Assert.IsNull(LlamaProps.Parse("{\"build_info\":\"b1\"}")!.Vision, "ältere Server: unbekannt");
    }

    [TestMethod]
    public void A_default_model_with_vision_keeps_its_images()
    {
        var main = Def(true);
        var p = Proxy(main, Eye);
        var targets = new[] { main, Eye };
        Assert.IsNull(p.VisionTarget(targets, Img()), "keine Umleitung");
        Assert.AreEqual(ProxyRoutes.Default, p.Pick(targets, Img()).Route);
    }

    [TestMethod]
    public void A_default_model_without_or_with_unknown_vision_still_uses_the_vision_model()
    {
        foreach (var v in new bool?[] { false, null })
        {
            var main = Def(v);
            var targets = new[] { main, Eye };
            Assert.AreSame(Eye, Proxy(main, Eye).VisionTarget(targets, Img()), $"Vision={v}");
        }
    }

    [TestMethod]
    public void An_offline_default_counts_as_unknown()
    {
        var main = Def(true, ready: false);
        var targets = new[] { main, Eye };
        Assert.AreSame(Eye, Proxy(main, Eye).VisionTarget(targets, Img()), "ein Ersatzziel könnte antworten – sicherheitshalber umleiten");
    }

    [TestMethod]
    public void The_named_model_decides_not_the_default()
    {
        var main = Def(true);
        var targets = new[] { main, Blind, Eye };
        var p = Proxy(main, Blind, Eye);
        Assert.AreSame(main, p.AnswerTarget(targets, Img("unknown-name")), "unbekannter Name → Standardziel");
        Assert.AreSame(Blind, p.AnswerTarget(targets, Img("blind-model")));
        Assert.AreSame(main, p.AnswerTarget(targets, Img()));
    }

    [TestMethod]
    public async Task Description_is_skipped_when_the_answering_model_sees_images()
    {
        var main = Def(true);
        var targets = new[] { main, Blind, Eye };
        var p = Proxy(main, Blind, Eye);
        p.VisionDescribe = true;
        int asked = 0;
        Task<string> Describe(ProxyTarget vt, string url, string key) { asked++; return Task.FromResult("a red square"); }

        var same = Img();
        Assert.AreSame(same, await p.DescribeImagesAsync(targets, same, Describe), "Standardziel liest Bilder selbst");
        Assert.AreEqual(0, asked);

        var toBlind = await p.DescribeImagesAsync(targets, Img("blind-model"), Describe);
        StringAssert.Contains(Encoding.UTF8.GetString(toBlind!), "[Image: a red square]");
        Assert.AreEqual(1, asked);

        var forFallback = await p.DescribeImagesAsync(targets, Img(), Describe, answer: Blind);
        Assert.IsFalse(RouterProxy.HasImage(forFallback), "Ersatzziel ohne Bildeingabe bekommt die Beschreibung");
    }
}
