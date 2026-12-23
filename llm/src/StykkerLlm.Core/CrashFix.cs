using System.Globalization;
using System.Text.RegularExpressions;

namespace StykkerLlm.Core;

// Lösungsknöpfe für einen Fehlstart oder Absturz (UI-Top-10, Platz 3): aus der erkannten Ursache (CrashAnalysis) und den
// Argumenten des Profils je ein Vorschlag mit fertigen Argumenten – „Retry with 16k context“, „Retry with experts on CPU“,
// „Retry with fewer GPU layers“, „Retry on port 8083“. Die Oberfläche startet damit über „start.with“ (ein Mal, das Profil
// bleibt, wie es ist). Kein Vorschlag, wo die Ursache keinen nahelegt (z. B. kaputte Datei, falsche Architektur).
public sealed record CrashFixOption(string Label, IReadOnlyList<string> Args, string Icon);

public enum CrashKind { Unknown, Memory, Port, Other }

public static partial class CrashFix
{
    [GeneratedRegex(@"allocate\s+(\S+)\s+buffer of size\s+(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex AllocLine();

    public static CrashKind KindOf(IEnumerable<string> lines)
    {
        foreach (var line in lines.Reverse())
        {
            var l = line.ToLowerInvariant();
            if (l.Contains("out of memory") || l.Contains("cudamalloc failed") || l.Contains("failed to allocate")) return CrashKind.Memory;
            if (l.Contains("address already in use") || l.Contains("couldn't bind")) return CrashKind.Port;
        }
        return CrashAnalysis.Guess(lines) != null ? CrashKind.Other : CrashKind.Unknown;
    }

    // Die Größe, die llama.cpp zuletzt nicht bekam („failed to allocate CUDA0 buffer of size 2147483648“), in GB; sonst null
    public static double? FailedAllocGb(IEnumerable<string> lines)
    {
        foreach (var line in lines.Reverse())
            if (AllocLine().Match(line) is { Success: true } m && long.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
                return b / 1073741824.0;
        return null;
    }

    // Ein Satz zur Ursache: die erkannte Ursache, bei Speichermangel ergänzt um die fehlende Puffergröße
    public static string? Sentence(IReadOnlyList<string> lines, string? cause)
    {
        if (cause == null) return null;
        return FailedAllocGb(lines) is double gb ? Strings.CrashAllocFailed(gb, cause) : cause;
    }

    // g: GGUF-Kopf (null = unbekannt); freeVramGb: jetzt frei; usedPorts: belegte Ports (für „Retry on port …“)
    public static IReadOnlyList<CrashFixOption> Options(IReadOnlyList<string> lines, IReadOnlyList<string> args, GgufInfo? g,
        double? freeVramGb, IEnumerable<int> usedPorts, double expertShare = 0)
    {
        var list = new List<CrashFixOption>();
        var a = LlamaServerArgs.Parse(args);
        switch (KindOf(lines))
        {
            case CrashKind.Memory:
            {
                int layers = g?.BlockCount ?? 0;
                int ctxNow = a.Ctx is > 0 ? a.Ctx.Value : g != null ? FitCalc.From(a, g).Ctx : 0;
                // Kleinerer Kontext: was laut Rechnung passt, sonst die Hälfte (mindestens 2k)
                int smaller = ctxNow / 2;
                if (g != null && freeVramGb is double free && FitCalc.MaxCtx(g, FitCalc.From(a, g), free, expertShare) is int fit && fit >= ContextFit.Step && fit < ctxNow)
                    smaller = fit;
                smaller = smaller / 1024 * 1024;
                if (ctxNow > 2048 && smaller >= 2048)
                    list.Add(new(Strings.CrashRetryCtx(FitCalc.CtxText(smaller)),
                        LlamaServerArgs.WithValue(args, "ctx", smaller.ToString(CultureInfo.InvariantCulture), "-c"), "ctx"));
                // Mixture of Experts: Experten auf die CPU; dicht: weniger GPU-Schichten
                // Schichten, die ohnehin auf der CPU liegen, zählen als schon verschoben; liegen alle dort, bleibt nur -ngl
                int onCpu = Math.Max(a.NCpuMoe ?? 0, a.Ngl is int set ? layers + 1 - Math.Clamp(set, 0, layers + 1) : 0);
                if (expertShare > 0 && !a.CpuMoe && layers > 0 && onCpu < layers)
                {
                    int n = Math.Clamp(onCpu + Math.Max(4, layers / 4), 1, layers);
                    list.Add(new(Strings.CrashRetryMoe(n), LlamaServerArgs.WithValue(args, "n-cpu-moe", n.ToString(CultureInfo.InvariantCulture), "--n-cpu-moe"), "layers"));
                }
                else if (layers > 0)
                {
                    int ngl = Math.Min(a.Ngl ?? layers + 1, layers + 1);
                    int fewer = Math.Max(0, ngl * 3 / 4);
                    if (fewer < ngl)
                        list.Add(new(Strings.CrashRetryNgl(fewer), LlamaServerArgs.WithValue(args, "ngl", fewer.ToString(CultureInfo.InvariantCulture), "-ngl"), "layers"));
                }
                break;
            }
            case CrashKind.Port:
            {
                int port = a.Port ?? ServerLauncher.DefaultPort;
                if (Preflight.NextFreePort(port + 1, usedPorts) is int next)
                    list.Add(new(Strings.CrashRetryPort(next), LlamaServerArgs.WithValue(args, "port", next.ToString(CultureInfo.InvariantCulture), "--port"), "port"));
                break;
            }
        }
        return list;
    }

    // Dasselbe für ein gespeichertes Profil mit dem Zustand der Engine (GGUF-Kopf, freier VRAM, belegte Ports)
    public static IReadOnlyList<CrashFixOption> ForProfile(Profile p, IReadOnlyList<string> lines, MonitorEngine e)
    {
        var a = LlamaServerArgs.Parse(p.Args, p.Env);
        GgufInfo? g = null;
        try { g = Gguf.TryRead(ServerLauncher.ResolveModel(a.Model ?? p.ModelPath, p.WorkingDir)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        double share = 0;
        if (g != null && ModelAnatomyBuilder.Build(g, a) is { IsMoe: true, Parameters: > 0 } anat) share = (double)anat.ExpertParameters / anat.Parameters;
        double? free = e.Gpu is { MemTotalGb: > 0 } gpu ? Math.Max(0, gpu.MemTotalGb - gpu.MemUsedGb) : null;
        var used = e.Platform.ReadListeners().Select(l => l.Port).Concat(e.Servers.Select(s => s.Info.Port));
        return Options(lines, p.Args, g, free, used, share);
    }
}
