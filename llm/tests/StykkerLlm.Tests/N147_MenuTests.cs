using System.Text.RegularExpressions;

namespace StykkerLlm.Tests;

// Menüs als popover: jeder Knopf findet sein Menü, ui.js schließt sie, und „Free VRAM“ fragt vorher
[TestClass]
public class N147_MenuTests
{
    private static string Web(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "StykkerLlm.Web"))) dir = dir.Parent;
        Assert.IsNotNull(dir, "source folder not found");
        return File.ReadAllText(Path.Combine(new[] { dir.FullName, "src", "StykkerLlm.Web" }.Concat(path).ToArray()));
    }

    [TestMethod]
    public void EveryMenuButton_HasItsMenu()
    {
        foreach (var file in new[] { Web("Components", "Layout", "MainLayout.razor"), Web("Components", "ServerCard.razor") })
        {
            var target = Regex.Match(file, "popovertarget=\"([^\"]+)\"").Groups[1].Value;
            Assert.AreNotEqual("", target);
            StringAssert.Contains(file, $"id=\"{target}\" popover=\"auto\"");
        }
        StringAssert.Contains(Web("wwwroot", "ui.js"), "'.pop a, .pop [data-shut]'");
    }

    // Die Aktion „freevram“ bejaht die Rückfrage selbst (RemotePrompt); aus der Oberfläche muss sie erscheinen
    [TestMethod]
    public void FreeVram_AsksInTheBrowser()
    {
        var layout = Web("Components", "Layout", "MainLayout.razor");
        StringAssert.Contains(layout, "Launcher.FreeVramAsync()");
        Assert.IsFalse(layout.Contains("Action = \"freevram\"", StringComparison.Ordinal));
    }
}
