using StykkerLlm.Core;

namespace StykkerLlm.Tests;

// Modelle auf der Karte ohne Server-API (GpuModels.cs), z. B. eine Sprachausgabe als Python-Skript
[TestClass]
public class N139_GpuModelsTests
{
    private static readonly HashSet<int> NoServers = new();

    private static void Proc(FakePlatform p, int pid, string image, string? cmd, string? cwd = null, int parent = 1000, long start = 111) =>
        p.Processes[pid] = new ProcessDetails(pid, start, parent, image, cmd, cwd, new Dictionary<string, string>());

    // Wie live gesehen: der Starter der venv ohne Grafikspeicher, darunter das Python des Systems, das rechnet; das Skript relativ
    private static FakePlatform Speech()
    {
        var p = new FakePlatform();
        Proc(p, 20, @"E:\ai\qwen3-tts\venv\Scripts\python.exe", @"E:\ai\qwen3-tts\venv\Scripts\python.exe samples.py draft", @"E:\ai\qwen3-tts");
        Proc(p, 21, @"C:\Python312\python.exe", @"E:\ai\qwen3-tts\venv\Scripts\python.exe samples.py draft", @"E:\ai\qwen3-tts", parent: 20);
        p.GpuProcesses = new() { new(21, "python", 4.4, 18), new(900, "dwm", 0.6, 2) };
        return p;
    }

    [TestMethod]
    public void SpeechScript_WithoutPort_IsFoundAndNamedAfterItsFolder()
    {
        var p = Speech();
        var m = new GpuModelWatch(p).Update(p.GpuProcesses, NoServers).Single();
        Assert.AreEqual("qwen3-tts", m.Title);
        Assert.AreEqual("samples.py · Python", m.Detail);
        Assert.AreEqual(GpuModelKind.Speech, m.Kind);
        Assert.AreEqual(4.4, m.VramGb);
        Assert.AreEqual(18, m.GpuPercent);
        Assert.IsNull(m.Port);
    }

    [TestMethod]
    public void Servers_TheirWorkers_AndSmallProcesses_AreLeftOut()
    {
        var p = Speech();
        var w = new GpuModelWatch(p);
        Assert.AreEqual(0, w.Update(p.GpuProcesses, new HashSet<int> { 21 }).Count);
        Assert.AreEqual(0, w.Update(p.GpuProcesses, new HashSet<int> { 20 }).Count, "Kindprozess eines Servers");
        Assert.AreEqual(0, w.Update(new[] { new GpuProcessRow(21, "python", 0.1) }, NoServers).Count);
        Assert.AreEqual(0, w.Update(null, NoServers).Count);
    }

    [TestMethod]
    public void WithPort_WaitsForTheServerDetection()
    {
        var p = Speech();
        p.Listeners.Add(new ListenerInfo("127.0.0.1", 8188, 21));
        var w = new GpuModelWatch(p);
        Assert.AreEqual(0, w.Update(p.GpuProcesses, NoServers).Count);
        Assert.AreEqual(0, w.Update(p.GpuProcesses, NoServers).Count);
        Assert.AreEqual(8188, w.Update(p.GpuProcesses, NoServers).Single().Port);
    }

    [TestMethod]
    public void CommandLine_IsReadOncePerProcess_AndAgainForAReusedPid()
    {
        var p = Speech();
        var w = new GpuModelWatch(p);
        w.Update(p.GpuProcesses, NoServers);
        Assert.AreEqual(4.4, w.Update(new[] { new GpuProcessRow(21, "python", 2.0) }, NoServers).Single().MaxVramGb, "Höchstwert bleibt");
        Assert.AreEqual(1, p.ReadProcessCalls);
        Proc(p, 21, @"C:\Python312\python.exe", "python train.py", @"D:\work\cats", start: 222);
        var m = w.Update(new[] { new GpuProcessRow(21, "python", 2.0) }, NoServers).Single();
        Assert.AreEqual("cats", m.Title);
        Assert.AreEqual(GpuModelKind.Training, m.Kind);
        Assert.AreEqual(2.0, m.MaxVramGb);
    }

    [TestMethod]
    [DataRow(@"python -u -X utf8 gen.py --model_path=D:\m\Kokoro-82M", @"C:\w\audio", "Kokoro-82M", "audio · gen.py · Python", GpuModelKind.Speech)]
    [DataRow(@"python run.py --model openai/whisper-large-v3 --api-key geheim", @"C:\w\x1", "whisper-large-v3", "x1 · run.py · Python", GpuModelKind.Transcription)]
    [DataRow(@"C:\ai\my-tts\.venv\Scripts\python.exe C:\Users\u\Temp\scratchpad\gen.py", @"C:\w", "my-tts", "gen.py · Python", GpuModelKind.Speech)]
    [DataRow(@"python D:\ComfyUI\main.py", @"D:\", "ComfyUI", "main.py · Python", GpuModelKind.Image)]
    [DataRow(@"python -m f5.infer", @"C:\w", "f5.infer", "Python", GpuModelKind.Unknown)]
    [DataRow("python -c \"token='geheim'\"", @"C:\w\lab", "lab", "Python", GpuModelKind.Unknown)]
    public void Describe_NamesModelFolderOrScript(string cmd, string cwd, string title, string detail, GpuModelKind kind)
    {
        var d = new ProcessDetails(1, 1, 0, @"C:\Python312\python.exe", cmd, cwd, new Dictionary<string, string>());
        Assert.AreEqual((title, detail, kind), GpuModelWatch.Describe(d, null, "python"));
    }

    [TestMethod]
    public void UnreadableProcess_StillShowsUp()
    {
        Assert.AreEqual(("python", "", GpuModelKind.Unknown), GpuModelWatch.Describe(null, null, "python"));
        Assert.AreEqual(GpuModelKind.Unknown, GpuModelWatch.KindOf("https-barking"));
    }

    [TestMethod]
    public async Task Engine_PutsThemIntoTheState()
    {
        var dir = Directory.CreateTempSubdirectory("gpumodels").FullName;
        try
        {
            using var e = new MonitorEngine(Speech(), new AppPaths(dir), new AppSettings(), new HttpClient(new FakeHandler()));
            await e.TickAsync();
            for (int i = 0; i < 100 && e.GpuModels.Count == 0; i++) await Task.Delay(20);
            Assert.AreEqual("qwen3-tts", e.GpuModels.Single().Title);
            var state = StateSnapshot.Parse(StateJson.WriteText(e, null, null, 8078, DateTimeOffset.Now));
            Assert.AreEqual(("qwen3-tts", 4.4), state.GpuModels.Single());
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
