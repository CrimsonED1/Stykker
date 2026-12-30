using System.Text.Json;
using System.Text.Json.Serialization;

namespace StykkerLlm.Core;

[JsonConverter(typeof(JsonStringEnumConverter<MediaKind>))]
public enum MediaKind { Image, Sound, Speech, Video, Model }   // Model = ein 3D-Modell (GLB)

// Wie ein Modell gerechnet wird (Media/media_run.py kennt genau diese Wege)
public static class MediaFamily
{
    public const string MossSound = "moss-sound", QwenDesign = "qwen-voice-design", QwenClone = "qwen-voice-clone", WanImage = "wan-i2v",
        ZImage = "z-image", Ming = "ming-image", QwenImage = "qwen-image", Trellis = "trellis2";

    public static MediaKind KindOf(string family) => family switch
    {
        MossSound => MediaKind.Sound, WanImage => MediaKind.Video, ZImage or Ming or QwenImage => MediaKind.Image, Trellis => MediaKind.Model, _ => MediaKind.Speech,
    };

    // Freier Grafikspeicher (GB), unter dem der Treiber auslagert und das Rechnen quälend langsam wird
    public static double NeedGb(string family) => family switch { MossSound or WanImage => 11.5, ZImage or Ming => 13, QwenImage => 10.5, _ => 6 };

    // Rechnet über ComfyUI statt mit einem eigenen Paket
    public static bool UsesComfy(string family) => family is WanImage or Ming or QwenImage;

    // Rechnet mit einem fertigen Programm statt mit Python (MediaStudio.Program.cs)
    public static bool UsesProgram(string family) => family == Trellis;

    // Freier Arbeitsspeicher (GB): bei Wan, Ming und Qwen-Image liegen die Teile, die gerade nicht rechnen, dort. Bei Z-Image geht jede
    // Modelldatei (bis 10 GB) auf dem Weg zur Karte hindurch.
    public static double NeedRamGb(string family) => family switch { WanImage or Ming => 20, ZImage or QwenImage => 14, Trellis => 6, _ => 0 };

    // Kann zwischen den Aufträgen geladen bleiben. Wan nicht: es füllt schon für einen Film fast den ganzen Arbeitsspeicher.
    // TRELLIS.2 nicht: sein Programm rechnet genau einen Auftrag und lädt die Teile ohnehin nacheinander.
    public static bool CanKeep(string family) => family is not (WanImage or Trellis);

    // Arbeitsspeicher und Auslagerungsdatei zusammen (GB, „Commit“). Geht er aus, stürzen auch andere Programme ab.
    // Gemessen: Wan braucht 38, Ming 32, Z-Image 22, TRELLIS.2 8, Qwen-Image bis 34 (beim Ändern eines Bildes, mit 5 Reserve).
    public static double NeedCommitGb(string family) => family switch { WanImage => 38, Ming => 32, ZImage => 22, QwenImage => 39, Trellis => 10, _ => 0 };
}

// Ein gespeichertes Bild-, Ton- oder Videomodell (media-models.json). Es hat keinen Server: für jeden Auftrag startet StykkerLLM
// das Python des Modells, danach ist die Karte wieder frei.
public sealed class MediaModel
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Family { get; set; } = "";
    public string Python { get; set; } = "";
    // Nur TRELLIS.2: das Programm, das rechnet (statt Python)
    public string Program { get; set; } = "";
    // Ordner des Modells; bei Wan die Datei des „high noise“-Teils, bei Ming und Qwen-Image die Modelldatei
    public string ModelPath { get; set; } = "";
    // Ordner, in denen Python zusätzlich nach Paketen sucht (mit ; getrennt), wenn das Paket nicht installiert ist
    public string ImportPaths { get; set; } = "";
    // Nur Wan, Ming und Qwen-Image: der ComfyUI-Ordner und die übrigen Dateien
    public string ComfyDir { get; set; } = "";
    public string LowNoise { get; set; } = "";
    public string LoraHigh { get; set; } = "";
    public string LoraLow { get; set; } = "";
    public string TextEncoder { get; set; } = "";
    public string Vae { get; set; } = "";
    // Optional, mit ; getrennt: solange eine dieser Dateien da ist, rechnet ein anderes Programm. Die erste legt StykkerLLM
    // während eines Auftrags selbst an.
    public string BusyFile { get; set; } = "";
    public double NeedGb { get; set; }

    internal string[] BusyFiles() => BusyFile.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [JsonIgnore] public MediaKind Kind => MediaFamily.KindOf(Family);
    [JsonIgnore] public bool NeedsImage => Family is MediaFamily.WanImage or MediaFamily.Trellis;
    [JsonIgnore] public bool NeedsText => Kind != MediaKind.Model;
    [JsonIgnore] public bool TakesTemplate => Family is MediaFamily.ZImage or MediaFamily.QwenImage;   // ein Bild als Vorlage, freiwillig
    // Mit Vorlage sagt der Text, was sich ändern soll („make the sky red“); eine zweite kann etwas beisteuern. Kann auch durchsichtige Bilder.
    [JsonIgnore] public bool EditsImages => Family == MediaFamily.QwenImage;
    [JsonIgnore] public bool NeedsVoice => Family == MediaFamily.QwenClone;

    public MediaModel Copy() => (MediaModel)MemberwiseClone();

    // Dieser Eintrag, leere Felder aus einem neuen Fund ergänzt; null, wenn nichts dazukommt. Was der Nutzer eingetragen hat, bleibt.
    internal MediaModel? FilledFrom(MediaModel found)
    {
        var m = Copy();
        if (m.Python.Length == 0) { m.Python = found.Python; if (m.ImportPaths.Length == 0) m.ImportPaths = found.ImportPaths; }
        if (m.Program.Length == 0) m.Program = found.Program;
        if (m.ComfyDir.Length == 0) m.ComfyDir = found.ComfyDir;
        if (m.LowNoise.Length == 0) m.LowNoise = found.LowNoise;
        if (m.TextEncoder.Length == 0) m.TextEncoder = found.TextEncoder;
        if (m.Vae.Length == 0) m.Vae = found.Vae;
        if (m.LoraHigh.Length == 0 && m.LoraLow.Length == 0) (m.LoraHigh, m.LoraLow) = (found.LoraHigh, found.LoraLow);
        return JsonSerializer.Serialize(m) == JsonSerializer.Serialize(this) ? null : m;
    }

    // Was zum Rechnen fehlt; null = startklar
    public string? Problem()
    {
        if (MediaFamily.UsesProgram(Family))
        {
            if (!File.Exists(Program)) return Strings.MediaMissing(Strings.MediaProgram, Program);
            return MediaStudio.TrellisFiles.FirstOrDefault(f => !File.Exists(Path.Combine(ModelPath, f))) is { } file
                ? Strings.MediaMissing(Strings.MediaModelPath, ModelPath.Length == 0 ? "" : Path.Combine(ModelPath, file)) : null;
        }
        if (!File.Exists(Python)) return Strings.MediaMissing(Strings.MediaPython, Python);
        if (!MediaFamily.UsesComfy(Family))
            return Directory.Exists(ModelPath) ? null : Strings.MediaMissing(Strings.MediaModelPath, ModelPath);
        if (!File.Exists(Path.Combine(ComfyDir, "main.py"))) return Strings.MediaMissing(Strings.MediaComfy, ComfyDir);
        bool wan = Family == MediaFamily.WanImage;
        foreach (var (label, file) in new[] { (wan ? Strings.MediaHighNoise : Strings.MediaModelPath, ModelPath), (Strings.MediaLowNoise, wan ? LowNoise : ModelPath), (Strings.MediaTextEncoder, TextEncoder), (Strings.MediaVae, Vae) })
            if (!File.Exists(file)) return Strings.MediaMissing(label, file);
        // Die beiden LoRAs machen es schneller und sind freiwillig, aber nur als Paar brauchbar
        if (LoraHigh.Trim().Length + LoraLow.Trim().Length > 0)
            foreach (var (label, file) in new[] { (Strings.MediaLoraHigh, LoraHigh), (Strings.MediaLoraLow, LoraLow) })
                if (!File.Exists(file)) return Strings.MediaMissing(label, file);
        return null;
    }
}

// Ein Auftrag aus der Prompt-Seite. Dateien (Bilder, Stimmprobe) sind Namen aus MediaStudio.SaveUploadAsync.
public sealed class MediaRequest
{
    public string ModelId { get; set; } = "";
    public string Text { get; set; } = "";
    public double Seconds { get; set; } = 4;
    public int Steps { get; set; } = 100;
    public double Cfg { get; set; } = 2.5;
    public long Seed { get; set; } = -1;          // -1 = zufällig
    public string Language { get; set; } = "German";
    public string Voice { get; set; } = "";       // Beschreibung der Stimme
    public string RefText { get; set; } = "";     // was in der Stimmprobe gesagt wird
    public int Width { get; set; } = 832;
    public int Height { get; set; } = 480;
    public string Image { get; set; } = "";
    public string EndImage { get; set; } = "";
    public string RefAudio { get; set; } = "";
    public string VoiceId { get; set; } = "";     // gespeicherte Stimme statt RefAudio und RefText
    public bool Loop { get; set; }                // Video: das Startbild ist auch das Endbild
    public double Strength { get; set; } = 0.6;   // Vorlage: wie viel sich ändern darf, 0.1 bis 0.95
    public bool Transparent { get; set; }         // Bild mit durchsichtigem Hintergrund
    public int Count { get; set; } = 1;           // Bilder und Geräusche: so viele Fassungen, das Modell lädt nur einmal
    public int Detail { get; set; } = 1024;       // 3D: 512 (Vorschau) oder 1024
    public bool IgnoreMemory { get; set; }

    public MediaRequest Copy() => (MediaRequest)MemberwiseClone();
}

public sealed record MediaVersion(string File, long Seed, long Bytes);

// Ein Ergebnis im Datenordner: media\<Id>\result.json und daneben die Datei
public sealed class MediaResult
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";        // vom Nutzer, sonst leer
    public string ModelName { get; set; } = "";
    public string Family { get; set; } = "";
    public MediaRequest Request { get; set; } = new();
    public DateTime Created { get; set; }
    public double TookSeconds { get; set; }
    public bool Kept { get; set; }                // das Modell war schon geladen, die Zeit ist ohne Laden
    public string Status { get; set; } = "running";   // running | done | error | stopped
    public string Error { get; set; } = "";
    public string File { get; set; } = "";
    public long Bytes { get; set; }
    // Nur bei mehreren Fassungen; File ist dann die erste
    public List<MediaVersion> Versions { get; set; } = new();
    // Die Hinweisdatei, die dieser Auftrag angelegt hat: nach einem Absturz räumt der nächste Start sie weg
    public string BusyFile { get; set; } = "";

    [JsonIgnore] public MediaKind Kind => MediaFamily.KindOf(Family);
    [JsonIgnore] public IReadOnlyList<MediaVersion> Files =>
        Versions.Count > 0 ? Versions : File.Length > 0 ? new[] { new MediaVersion(File, Request.Seed, Bytes) } : Array.Empty<MediaVersion>();
    public string UrlOf(MediaVersion v) => $"/media/{Id}/{v.File}";
    public string ThumbUrlOf(MediaVersion v) => UrlOf(v) + "?thumb=1";
}

internal static class MediaJson
{
    public static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // Erst daneben schreiben, dann tauschen: ein Absturz hinterlässt nie eine halbe Datei
    public static void Write<T>(string file, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        File.Move(tmp, file, overwrite: true);
    }
}
