using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StykkerLlm.Core;

// Bild zu 3D mit TRELLIS.2: ein fertiges Programm (trellis.cpp) statt Python. Es rechnet einen Auftrag, schreibt result.glb und endet.
public sealed partial class MediaStudio
{
    // Diese Dateien braucht jeder Lauf; daran erkennt die Suche auch den Ordner. birefnet.gguf (Freistellen) ist freiwillig.
    internal static readonly string[] TrellisFiles =
        { "dinov3.gguf", "ss_flow.gguf", "ss_dec.gguf", "shape_flow_512.gguf", "shape_flow_1024.gguf", "shape_dec.gguf", "tex_flow_512.gguf", "tex_flow_1024.gguf", "tex_dec.gguf" };

    private const string TrellisResult = "result.glb";

    // Ohne --require-gpu rechnete es bei einem Fehler der Karte stundenlang auf dem Prozessor
    internal static string[] TrellisArgs(MediaModel m, MediaRequest q, string dir) => new[]
    {
        Path.Combine(dir, q.Image), Path.Combine(dir, TrellisResult), "--models", m.ModelPath,
        "--seed", q.Seed.ToString(CultureInfo.InvariantCulture), "--res", q.Detail.ToString(CultureInfo.InvariantCulture), "--require-gpu",
    };

    [GeneratedRegex(@"^\s*\[(\d+)/(\d+)\]")] private static partial Regex TrellisStage();
    [GeneratedRegex(@"^\s*\[flow\].*?\]\s*(\d+)/(\d+)\s")] private static partial Regex TrellisStep();

    // Übersetzt die Ausgabe („[3/6] …“, „[flow] [###…] 7/12 …“) in Prozent. Die Zahl der Abschnitte wechselt mitten im Lauf,
    // darum läuft die Anzeige nie zurück. null = nichts Neues.
    internal sealed class TrellisProgress
    {
        private int _stage, _stages = 1, _percent = -1;

        public int? Read(string line)
        {
            double part = 0;
            if (TrellisStage().Match(line) is { Success: true } s) (_stage, _stages) = (Number(s, 1), Math.Max(1, Number(s, 2)));
            else if (_stage > 0 && TrellisStep().Match(line) is { Success: true } f) part = (double)Number(f, 1) / Math.Max(1, Number(f, 2));
            else return null;
            int now = Math.Clamp((int)(100 * (_stage - 1 + part) / _stages), 0, 99);
            if (now <= _percent) return null;
            return _percent = now;
        }

        private static int Number(Match m, int group) => int.TryParse(m.Groups[group].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    private static async Task<AgentProcessOutcome> RunTrellisAsync(MediaModel m, string dir, TimeSpan timeout, Action<string> onLine, CancellationToken ct)
    {
        MediaRequest q;
        using (var job = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "job.json"), CancellationToken.None).ConfigureAwait(false)))
            q = job.RootElement.GetProperty("request").Deserialize<MediaRequest>(MediaJson.Options)!;
        var progress = new TrellisProgress();
        onLine("{\"stage\":\"generating\"}");
        var outcome = await AgentProcess.RunAsync(m.Program, TrellisArgs(m, q, dir), dir, Path.Combine(dir, "output.log"), Path.Combine(dir, "error.log"), timeout,
            line => { if (progress.Read(line) is int p) onLine($"{{\"percent\":{p}}}"); }, ct).ConfigureAwait(false);
        // Erst nach dem Ende melden: vorher kann die Datei halb geschrieben sein
        if (outcome is { ExitCode: 0, TimedOut: false } && !ct.IsCancellationRequested) onLine($"{{\"file\":\"{TrellisResult}\"}}");
        return outcome;
    }

    // Neben der GLB lässt das Programm das Netz als .ply (bis über 200 MB) und die Grundfarbe als Bild liegen
    private static void Tidy(string family, string dir)
    {
        if (!MediaFamily.UsesProgram(family)) return;
        TryDelete(Path.Combine(dir, Path.ChangeExtension(TrellisResult, ".ply")));
        TryDelete(Path.Combine(dir, Path.GetFileNameWithoutExtension(TrellisResult) + "_base.png"));
    }
}
