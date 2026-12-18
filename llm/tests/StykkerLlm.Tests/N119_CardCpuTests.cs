using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// CPU auf der Serverkarte: die Last des ganzen PCs wie in SYS, der Modell-Server nur im Tooltip
[TestClass]
public class N119_CardCpuTests
{
    private static SystemSample Sys(double cpu) => new(cpu, 16, 20, 64, 30, 80, null);

    [TestMethod]
    public void ShowsWholePc_ServerShareInTip()
    {
        // ein CUDA-Build lastet alle Kerne aus, der Modell-Server selbst rechnet kaum
        var c = CardCpu.Of(Sys(97), 4)!;
        Assert.AreEqual(97, c.Percent);
        Assert.AreEqual("CPU load of the whole PC (16 logical cores) · model server 4 %", c.Tip);
    }

    [TestMethod]
    public void WithoutServerValue_TipNamesOnlyThePc()
    {
        var c = CardCpu.Of(Sys(12), null)!;
        Assert.AreEqual(12, c.Percent);
        Assert.AreEqual("CPU load of the whole PC (16 logical cores)", c.Tip);
    }

    [TestMethod]
    public void WithoutSystemValue_FallsBackToServer()
    {
        // ein Host älterer Version schickt keinen Systemwert
        var c = CardCpu.Of(null, 6)!;
        Assert.AreEqual(6, c.Percent);
        Assert.AreEqual(Strings.CardCpu, c.Tip);
        Assert.IsNull(CardCpu.Of(null, null));
    }
}
