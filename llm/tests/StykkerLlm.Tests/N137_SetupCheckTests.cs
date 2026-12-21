using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// UI-Top-10 Platz 13: Einrichtungsprüfung der Startkarte
[TestClass]
public class N137_SetupCheckTests
{
    [TestMethod]
    public void FindsAProgramByPathOrOnPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stykker-n137-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server");
            File.WriteAllText(exe, "");
            Assert.AreEqual(exe, SetupCheck.FindProgram(exe));
            Assert.AreEqual(exe, SetupCheck.FindProgram("llama-server", dir));
            Assert.IsNull(SetupCheck.FindProgram("llama-server", Path.Combine(dir, "nowhere")));
            Assert.IsNull(SetupCheck.FindProgram(Path.Combine(dir, "missing.exe")));
            Assert.IsNull(SetupCheck.FindProgram(" "));
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void FiveItemsWithWordAndButton()
    {
        var items = SetupCheck.Items("RTX", null, 3, false, true);
        Assert.AreEqual(5, items.Count);
        Assert.AreEqual(3, items.Count(i => i.Ready));
        Assert.AreEqual("missing", items[1].Word);
        Assert.AreEqual("3 GGUF files", items[2].Text);
        Assert.AreEqual("looking …", SetupCheck.Items(null, null, null, false, false)[2].Text);
        Assert.IsTrue(items.All(i => i.Button.Length > 0 && i.Href.Length > 0));
    }
}
