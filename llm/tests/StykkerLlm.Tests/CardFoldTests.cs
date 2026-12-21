using Microsoft.VisualStudio.TestTools.UnitTesting;
using StykkerLlm.Core;
using StykkerLlm.Core.Eval;

namespace StykkerLlm.Tests;

[TestClass]
public class CardFoldTests
{
    private static double[] Zeros(int n) => new double[n];

    [TestMethod]
    public void Quiet_ErstNachGenugRuhe()
    {
        Assert.IsFalse(CardFold.IsQuiet(Zeros(CardFold.QuietSamples - 1), idle: true), "zu wenige Messwerte");
        Assert.IsTrue(CardFold.IsQuiet(Zeros(CardFold.QuietSamples), idle: true));
        Assert.IsFalse(CardFold.IsQuiet(Zeros(CardFold.QuietSamples), idle: false), "arbeitet oder ist aus");
    }

    [TestMethod]
    public void Quiet_ZaehltNurDieLetztenWerte()
    {
        var early = Zeros(CardFold.QuietSamples + 1); early[0] = 50;
        Assert.IsTrue(CardFold.IsQuiet(early, idle: true));
        var late = Zeros(CardFold.QuietSamples + 1); late[^1] = 50;
        Assert.IsFalse(CardFold.IsQuiet(late, idle: true));
        var edge = Zeros(CardFold.QuietSamples + 1); edge[1] = 50;
        Assert.IsFalse(CardFold.IsQuiet(edge, idle: true));
    }

    [TestMethod]
    public void Quiet_NachDerUhr_WennBekannt()
    {
        Assert.IsFalse(CardFold.IsQuiet(Zeros(CardFold.QuietSamples), idle: true, TimeSpan.FromSeconds(30)), "die Uhr geht vor");
        Assert.IsTrue(CardFold.IsQuiet(Zeros(3), idle: true, CardFold.QuietAfter), "wenige Messwerte, aber lange still");
        Assert.IsFalse(CardFold.IsQuiet(Zeros(3), idle: false, CardFold.QuietAfter));
    }

    [TestMethod]
    public void Summary_ModelleUndSpeicher()
    {
        Assert.AreEqual("llama3.2:3b · holds 2.0 GB VRAM", CardFold.Summary(new[] { "llama3.2:3b" }, 2.0));
        Assert.AreEqual("holds 6.6 GB VRAM", CardFold.Summary(Array.Empty<string>(), 6.6));
        Assert.AreEqual(Strings.CardQuiet, CardFold.Summary(Array.Empty<string>(), null));
        Assert.AreEqual(Strings.CardQuiet, CardFold.Summary(new[] { "" }, 0));
    }

    [TestMethod]
    public void Pace_Stufen()
    {
        Assert.AreEqual(0, CardFold.Pace(0));
        Assert.AreEqual(1, CardFold.Pace(5));
        Assert.AreEqual(2, CardFold.Pace(20));
        Assert.AreEqual(3, CardFold.Pace(80));
    }

    [TestMethod]
    public void Rangliste_EinRechnerBrauchtKeineSpalte()
    {
        Assert.AreEqual("PC-A", EvalView.OnlyMachine(new[] { "PC-A", "PC-A" }));
        Assert.IsNull(EvalView.OnlyMachine(new[] { "PC-A", "PC-B" }));
        Assert.IsNull(EvalView.OnlyMachine(new[] { "PC-A", "" }), "unbekannt neben bekannt: die Spalte sagt etwas aus");
        Assert.IsNull(EvalView.OnlyMachine(new[] { "", "" }));
        Assert.IsNull(EvalView.OnlyMachine(Array.Empty<string>()));
    }
}
