namespace StykkerLlm.Core;

// Vorabprüfung als sichtbare Checkliste im Start-Dialog (UI-Top-10, Platz 1): Datei, Port, VRAM, RAM, je mit Zustand in
// Wort und Symbol und, wo es einen gibt, dem Reparaturknopf. Die Regeln sind die von ServerLauncher.Check, die Liste ordnet
// nur ihre Meldungen den vier Zeilen zu. Fix: "port" = nächsten freien Port setzen, "ctx" = größten passenden Kontext setzen.
public enum CheckState { Ok, Warn, Fail, Unknown }

public sealed record PreflightRow(string Name, CheckState State, string Text, string? Fix = null, string? FixLabel = null)
{
    public string Icon => State switch { CheckState.Ok => "r-ok", CheckState.Warn => "r-full", CheckState.Fail => "r-err", _ => "s-off" };
    public string Word => State switch
    {
        CheckState.Ok => Strings.PfcOk, CheckState.Warn => Strings.PfcWarn, CheckState.Fail => Strings.PfcFail, _ => Strings.PfcUnknown,
    };
}

public static class Preflight
{
    // issues: Ergebnis von ServerLauncher.Check für die Argumente mit den Reglerwerten; fit: der Passt-Rechner (null ohne GGUF);
    // nextPort: der nächste freie Port, falls der eingestellte belegt ist
    public static IReadOnlyList<PreflightRow> Rows(IReadOnlyList<LaunchIssue> issues, FitResult? fit, int? nextPort, int? maxCtx)
    {
        LaunchIssue? By(params string[] codes) => issues.FirstOrDefault(i => codes.Contains(i.Code));
        var rows = new List<PreflightRow>();

        var file = By("program", "cwd", "model", "mode");
        rows.Add(file == null ? new(Strings.PfcFile, CheckState.Ok, Strings.PfcFileOk) : new(Strings.PfcFile, CheckState.Fail, file.Message));

        var port = By("port");
        rows.Add(port == null ? new(Strings.PfcPort, CheckState.Ok, Strings.PfcPortOk)
            : new(Strings.PfcPort, CheckState.Fail, port.Message, nextPort != null ? "port" : null, nextPort is int np ? Strings.PfcUsePort(np) : null));

        string? ctxFix = maxCtx is >= ContextFit.Step ? "ctx" : null;
        string? ctxLabel = ctxFix != null ? Strings.FitMaxCtxBtn : null;
        if (fit?.Fits is bool fits)
            rows.Add(fits ? new(Strings.PfcVram, CheckState.Ok, fit.Verdict) : new(Strings.PfcVram, CheckState.Warn, fit.Verdict, ctxFix, ctxLabel));
        else if (By("vram") is { } v)
            rows.Add(new(Strings.PfcVram, CheckState.Warn, v.Message, ctxFix, ctxLabel));
        else
            rows.Add(new(Strings.PfcVram, CheckState.Unknown, Strings.PfcVramUnknown));

        var ram = By("ram", "ram-measured");
        if (ram != null) rows.Add(new(Strings.PfcRam, CheckState.Warn, ram.Message));
        else if (fit?.RamFits is false) rows.Add(new(Strings.PfcRam, CheckState.Warn, Strings.PfcRamTight(fit.CpuRamGb, fit.FreeRamGb ?? 0)));
        else if (fit?.FreeRamGb is double fr) rows.Add(new(Strings.PfcRam, CheckState.Ok, Strings.PfcRamOk(fit.CpuRamGb, fr)));
        else rows.Add(new(Strings.PfcRam, CheckState.Unknown, Strings.PfcRamUnknown));
        return rows;
    }

    // Der nächste Port ab start, den niemand belegt (höchstens 50 weiter); null = keiner gefunden
    public static int? NextFreePort(int start, IEnumerable<int> used)
    {
        var set = used.ToHashSet();
        for (int p = start; p < start + 50 && p <= 65535; p++) if (!set.Contains(p)) return p;
        return null;
    }
}
