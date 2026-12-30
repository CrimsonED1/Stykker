using System.Diagnostics;

namespace StykkerLlm.Core;

// Findet Bild-, Ton- und Videomodelle auf der Platte: Z-Image-Turbo, Ming-Image, Qwen-Image 2.1 Turbo, MOSS-SoundEffect, Qwen3-TTS, Wan 2.2 (Bild zu Video) und TRELLIS.2 (Bild zu 3D), dazu das
// Python oder Programm, das sie rechnen kann. Liest nur Ordner- und Dateinamen. Was nicht eindeutig ist, bleibt leer und lässt sich eintragen.
public static class MediaDiscovery
{
    private const int MaxDepth = 7;

    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "System Volume Information", "Recovery", "AppData",
        "node_modules", ".git", "site-packages", "__pycache__", "steamapps", "WindowsApps", "Users", "blobs",
    };

    private sealed class Found
    {
        public readonly List<string> Moss = new(), ZImage = new(), Qwen = new(), Comfy = new(), Envs = new(), Weights = new(), MossCode = new(), Trellis = new(), TrellisCli = new();
    }

    // Feste Laufwerke, der Benutzerordner (dort liegt der Cache von Hugging Face) und die Modellordner aus den Einstellungen
    public static IReadOnlyList<string> DefaultRoots(IEnumerable<string> extra)
    {
        var roots = new List<string>(extra.Where(r => r.Trim().Length > 0));
        roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (OperatingSystem.IsWindows())
            try { roots.AddRange(DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true }).Select(d => d.Name)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return roots;
    }

    public static IReadOnlyList<MediaModel> Find(IEnumerable<string> roots, TimeSpan budget, CancellationToken ct = default) => Find(roots, budget, out _, ct);

    // timedOut: die Zeit reichte nicht für alle Ordner, es kann also noch mehr geben
    public static IReadOnlyList<MediaModel> Find(IEnumerable<string> roots, TimeSpan budget, out bool timedOut, CancellationToken ct = default)
    {
        var f = new Found();
        var watch = Stopwatch.StartNew();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Breitensuche über alle Wurzeln: läuft die Zeit ab, fehlt die Tiefe und nicht ein ganzes Laufwerk
        var queue = new Queue<(string Dir, int Depth)>(roots.Where(Directory.Exists).Select(r => (Path.GetFullPath(r), 0)));
        while (queue.Count > 0 && watch.Elapsed < budget && !ct.IsCancellationRequested)
        {
            var (dir, depth) = queue.Dequeue();
            if (!seen.Add(dir.TrimEnd('\\', '/'))) continue;
            List<string> dirs, files;
            try
            {
                dirs = Directory.EnumerateDirectories(dir).ToList();
                files = Directory.EnumerateFiles(dir).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }

            if (PythonOf(dir) != null) { f.Envs.Add(dir); continue; }
            if (files.Any(p => Is(p, "main.py")) && files.Any(p => Is(p, "nodes.py")) && dirs.Any(p => Is(p, "comfy"))) f.Comfy.Add(dir);
            f.TrellisCli.AddRange(files.Where(p => Is(p, "trellis-cli.exe") || Is(p, "trellis-cli")));
            if (MediaStudio.TrellisFiles.All(n => files.Any(p => Is(p, n)))) { f.Trellis.Add(dir); continue; }
            f.Weights.AddRange(files.Where(p => p.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)));
            if (dirs.Any(p => Is(p, "moss_soundeffect_v2") && File.Exists(Path.Combine(p, "__init__.py")))) f.MossCode.Add(dir);
            // Der Ordner des Geräuschmodells heißt oft irgendwie: seine Decoder-Datei ist eindeutig
            if (dirs.FirstOrDefault(p => Is(p, "vae")) is { } vae && dirs.Any(p => Is(p, "transformer")) && File.Exists(Path.Combine(vae, "vae_128d_48k.pth"))) { f.Moss.Add(dir); continue; }
            // Bei Hugging Face heißt der Ordner snapshots\<Hash>; der Name steht zwei Ebenen darüber
            var name = ModelFolderName(dir);
            // Nur mit config.json: ein Projektordner heißt oft genauso, und die Modelle liegen erst darunter
            if (files.Any(p => Is(p, "config.json"))
                && name.Contains("Qwen3-TTS", StringComparison.OrdinalIgnoreCase) && !name.Contains("Tokenizer", StringComparison.OrdinalIgnoreCase)) { f.Qwen.Add(dir); continue; }
            // Z-Image: der Ordner heißt irgendwie, model_index.json nennt die Art. Ohne „Turbo“ im Namen ist es das große
            // Modell, das andere Einstellungen braucht.
            if (files.FirstOrDefault(p => Is(p, "model_index.json")) is { } index && Mentions(index, "ZImage"))
            {
                if (!name.Contains("Z-Image", StringComparison.OrdinalIgnoreCase) || name.Contains("Turbo", StringComparison.OrdinalIgnoreCase)) f.ZImage.Add(dir);
                continue;
            }
            if (depth >= MaxDepth) continue;
            foreach (var d in dirs)
            {
                if (Skip.Contains(Path.GetFileName(d))) continue;
                // Verknüpfte Ordner nicht verfolgen, sonst läuft die Suche im Kreis
                try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                queue.Enqueue((d, depth + 1));
            }
        }
        timedOut = queue.Count > 0;
        return Build(f);
    }

    private static bool Is(string path, string name) => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase);

    private static bool Mentions(string file, string word)
    {
        try { return new FileInfo(file).Length < 100_000 && File.ReadAllText(file).Contains(word, StringComparison.Ordinal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static string ModelFolderName(string dir)
    {
        var name = Path.GetFileName(dir);
        if (Path.GetDirectoryName(dir) is { } up && Is(up, "snapshots") && Path.GetDirectoryName(up) is { } repo)
            name = Path.GetFileName(repo).Split("--")[^1];
        return name;
    }

    // Das Python einer Umgebung (venv oder die mitgelieferte von ComfyUI); null, wenn der Ordner keine ist
    internal static string? PythonOf(string env)
    {
        foreach (var rel in new[] { @"Scripts\python.exe", "bin/python" })
        {
            var p = Path.Combine(env, rel.Replace('\\', Path.DirectorySeparatorChar));
            if (File.Exists(p) && File.Exists(Path.Combine(env, "pyvenv.cfg"))) return p;
        }
        var own = Path.Combine(env, "python.exe");
        return File.Exists(own) && Directory.Exists(Path.Combine(env, "Lib", "site-packages")) ? own : null;
    }

    private static bool HasPackage(string env, string package)
    {
        var dirs = new List<string> { Path.Combine(env, "Lib", "site-packages") };
        try
        {
            var lib = Path.Combine(env, "lib");
            if (!OperatingSystem.IsWindows() && Directory.Exists(lib)) dirs.AddRange(Directory.GetDirectories(lib).Select(d => Path.Combine(d, "site-packages")));
            return dirs.Where(Directory.Exists).SelectMany(Directory.EnumerateFileSystemEntries)
                .Any(p => Path.GetFileName(p).Replace('-', '_').Contains(package, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // Gemeinsame Ordner zweier Pfade: je mehr, desto eher gehören sie zusammen
    private static int Near(string a, string b) =>
        a.Split('\\', '/').Zip(b.Split('\\', '/')).TakeWhile(p => string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase)).Count();

    private static string EnvFor(Found f, string model, string package) =>
        f.Envs.Where(e => HasPackage(e, package)).OrderByDescending(e => Near(e, model)).Select(PythonOf).FirstOrDefault()
        // Paket nicht eingetragen (Quellordner im Suchpfad): die Umgebung im selben Projektordner, sonst lieber leer lassen
        ?? f.Envs.Where(e => Near(e, model) > 1 && HasPackage(e, "torch")).OrderByDescending(e => Near(e, model)).Select(PythonOf).FirstOrDefault()
        ?? "";

    private static List<MediaModel> Build(Found f)
    {
        var list = new List<MediaModel>();
        void Add(MediaModel m) { m.NeedGb = MediaFamily.NeedGb(m.Family); list.Add(m); }

        foreach (var dir in f.Moss)
        {
            // Quellordner des Pakets im selben Projekt; „stub“ daneben ersetzt Pakete, die das Rechnen nicht braucht
            var code = f.MossCode.Where(c => Near(c, dir) > 1).OrderByDescending(c => Near(c, dir)).FirstOrDefault();
            var stub = code == null ? null : Path.Combine(Path.GetDirectoryName(code) ?? code, "stub");
            Add(new MediaModel
            {
                Name = ModelFolderName(dir) is var n && n.Contains("MOSS", StringComparison.OrdinalIgnoreCase) ? n : "MOSS-SoundEffect v2",
                Family = MediaFamily.MossSound, ModelPath = dir, Python = EnvFor(f, dir, "moss_soundeffect"),
                ImportPaths = string.Join(';', new[] { Directory.Exists(stub) ? stub : null, code }.OfType<string>()),
            });
        }
        foreach (var dir in f.Qwen)
        {
            var name = ModelFolderName(dir);
            var family = name.Contains("VoiceDesign", StringComparison.OrdinalIgnoreCase) ? MediaFamily.QwenDesign
                : name.EndsWith("Base", StringComparison.OrdinalIgnoreCase) ? MediaFamily.QwenClone : null;
            if (family != null) Add(new MediaModel { Name = name, Family = family, ModelPath = dir, Python = EnvFor(f, dir, "qwen_tts") });
        }

        foreach (var dir in f.ZImage)
            Add(new MediaModel { Name = ModelFolderName(dir) is var n && n.Contains("Z-Image", StringComparison.OrdinalIgnoreCase) ? n : "Z-Image-Turbo", Family = MediaFamily.ZImage, ModelPath = dir, Python = EnvFor(f, dir, "diffusers") });

        foreach (var dir in f.Trellis)
            Add(new MediaModel
            {
                Name = "TRELLIS.2" + (f.Trellis.Count > 1 ? $" ({ModelFolderName(dir)})" : ""), Family = MediaFamily.Trellis, ModelPath = dir,
                Program = f.TrellisCli.OrderByDescending(p => Near(p, dir)).FirstOrDefault() ?? "",
            });

        // ComfyUI in der Nähe der Dateien und das Python, das es rechnen kann
        (string Dir, string Python) Comfy(string near)
        {
            var comfy = f.Comfy.OrderByDescending(c => Near(c, near)).FirstOrDefault() ?? "";
            var env = f.Envs.Where(e => comfy.Length > 0 && Near(e, comfy) > 1 && HasPackage(e, "torch"))
                .OrderByDescending(e => AppPaths.IsUnder(e, comfy)).ThenByDescending(e => Path.GetFileName(e).Contains("comfy", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(e => Near(e, comfy)).FirstOrDefault();
            return (comfy, env == null ? "" : PythonOf(env)!);
        }
        string Weight(string near, params string[] parts) =>
            f.Weights.Where(w => parts.All(p => Path.GetFileName(w).Contains(p, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(w => Near(w, near)).FirstOrDefault() ?? "";
        foreach (var high in f.Weights.Where(w => Path.GetFileName(w) is var n && n.Contains("wan2.2_i2v_high_noise", StringComparison.OrdinalIgnoreCase)))
        {
            var low = Path.Combine(Path.GetDirectoryName(high)!, Path.GetFileName(high).Replace("high_noise", "low_noise", StringComparison.OrdinalIgnoreCase));
            var (comfy, python) = Comfy(high);
            string loraHigh = Weight(high, "wan2.2_i2v", "lightx2v", "high_noise"), loraLow = Weight(high, "wan2.2_i2v", "lightx2v", "low_noise");
            if (loraHigh.Length == 0 || loraLow.Length == 0) loraHigh = loraLow = "";   // nur als Paar brauchbar
            Add(new MediaModel
            {
                Name = "Wan 2.2 image to video", Family = MediaFamily.WanImage, ModelPath = high, LowNoise = File.Exists(low) ? low : "",
                LoraHigh = loraHigh, LoraLow = loraLow, TextEncoder = Weight(high, "umt5"), Vae = Weight(high, "wan_2.1_vae"),
                ComfyDir = comfy, Python = python,
            });
        }
        var ming = f.Weights.Where(w => Path.GetFileName(w) is var n && n.Contains("ming_image", StringComparison.OrdinalIgnoreCase) && n.Contains("design", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var file in ming)
        {
            var (comfy, python) = Comfy(file);
            Add(new MediaModel
            {
                Name = "Ming-Image Design" + (ming.Count > 1 ? $" ({Path.GetFileNameWithoutExtension(file)})" : ""), Family = MediaFamily.Ming, ModelPath = file,
                TextEncoder = Weight(file, "ming_image", "ling"), Vae = Weight(file, "ming_image", "vae"), ComfyDir = comfy, Python = python,
            });
        }
        // Nur die Turbo-Fassung: die große braucht andere Einstellungen. LoRA und ControlNet heißen ähnlich.
        var qwen = f.Weights.Where(w => Path.GetFileName(w) is var n && n.StartsWith("qwen_image_2.1_turbo", StringComparison.OrdinalIgnoreCase) && !n.Contains("lora", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var file in qwen)
        {
            var (comfy, python) = Comfy(file);
            Add(new MediaModel
            {
                Name = "Qwen-Image 2.1 Turbo" + (qwen.Count > 1 ? $" ({Path.GetFileNameWithoutExtension(file)})" : ""), Family = MediaFamily.QwenImage, ModelPath = file,
                TextEncoder = Weight(file, "qwen3vl_8b"), Vae = Weight(file, "qwen_image_2.1_vae"), ComfyDir = comfy, Python = python,
            });
        }
        return list;
    }
}
