using System.Globalization;

namespace StykkerLlm.Core;

// Texte zu Modellen, die ohne Server-API auf der Karte rechnen (GpuModels.cs)
public static partial class Strings
{
    public const string SectionGpuModels = "ALSO ON THE GPU", TuiGpuModels = "Also on the GPU";
    public const string GpuModelsHint = "Python programs that hold a model on the graphics card without a server StykkerLLM can talk to: no tokens/s, no stop button.";
    public const string GpuModelVram = "Graphics memory now", GpuModelLoad = "GPU load of this program", GpuModelSince = "Running for";
    public static string GpuModelVramTip(double maxGb) => $"{GpuModelVram} · highest seen {maxGb.ToString("0.0", CultureInfo.InvariantCulture)} GB";
    public static string GpuModelPid(int pid) => $"Process {pid}";
    public static string GpuModelKindText(GpuModelKind kind) => kind switch
    {
        GpuModelKind.Speech => "Speech output", GpuModelKind.Transcription => "Speech recognition", GpuModelKind.Image => "Images",
        GpuModelKind.Training => "Training", GpuModelKind.Sound => "Sounds", GpuModelKind.Video => "Video", _ => "Model",
    };
    public static string GpuModelAge(TimeSpan t) =>
        t.TotalMinutes < 1 ? "<1 min" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min" : t.TotalDays < 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{(int)t.TotalDays} d {t.Hours} h";
}
