using System.Globalization;

namespace StykkerLlm.Core;

// Texte zu Bild-, Ton- und Videomodellen (Media/)
public static partial class Strings
{
    public const string SectionMedia = "IMAGE, SOUND AND VIDEO MODELS";
    public const string MediaGroup = "Images, sound and video", MediaTitle = "Image, sound and video models", MediaFind = "Find image, sound and video models";
    public const string MediaIntro = "Models that make images, sounds, speech, videos or 3D models. They have no server: StykkerLLM starts one for each job and frees the graphics card afterwards. Saved models can be picked on the Prompt page.";
    public const string MediaNoModels = "None saved yet. The search looks for Z-Image-Turbo, Ming-Image, Qwen-Image 2.1 Turbo, MOSS-SoundEffect, Qwen3-TTS, Wan 2.2 and TRELLIS.2 on the drives of this PC and saves what it finds.";
    public const string MediaSearching = "Searching the drives, up to two minutes …", MediaNothingNew = "No new image, sound, video or 3D models found.";
    public static string MediaFoundNew(int n) => n == 1 ? "1 model found and saved." : $"{n} models found and saved.";
    public static string MediaFindResult(int added, int completed, bool timedOut)
    {
        var parts = new List<string>();
        if (added > 0) parts.Add(MediaFoundNew(added));
        if (completed > 0) parts.Add(completed == 1 ? "1 saved model completed." : $"{completed} saved models completed.");
        if (parts.Count == 0) parts.Add(MediaNothingNew);
        if (timedOut) parts.Add("Not all folders could be searched in time.");
        return string.Join(" ", parts);
    }
    public const string MediaInUse = "The file is still being played or downloaded. Try again in a moment.";
    public const string MediaHighNoise = "High noise", MediaLowNoise = "Low noise", MediaLoraHigh = "LoRA high noise", MediaLoraLow = "LoRA low noise";
    public const string MediaTextEncoder = "Text encoder", MediaVae = "VAE", MediaComfy = "ComfyUI";
    public const string MediaReady = "Ready", MediaPython = "Python", MediaProgram = "Program", MediaModelPath = "Model", MediaImportPaths = "Extra Python folders", MediaState = "State", MediaKindCol = "Makes";
    public const string MediaBusyFile = "Busy files (optional)";
    public const string MediaBusyFileHint = "Paths separated by ; – while one of them exists, another program is using the card and jobs don't start. StykkerLLM creates the first one during its own jobs.";
    public const string MediaNeed = "Free graphics memory needed (GB)", MediaOpenPrompt = "Use in Prompt";
    public static string MediaRemoveAsk(string name) => $"Remove “{name}” from the list? The model's files stay on the disk.";
    public static string MediaKindText(MediaKind k) => k switch { MediaKind.Image => "Images", MediaKind.Sound => "Sounds", MediaKind.Speech => "Speech", MediaKind.Model => "3D", _ => "Video" };

    public static string MediaMissing(string what, string path) => path.Trim().Length == 0 ? $"{what} is not set." : $"{what} not found: {path}";
    public const string MediaNoText = "Write what the model should make.", MediaNoImage = "This model needs a start image.";
    public const string MediaNoVoice = "Describe the voice.", MediaNoRef = "This model needs a voice sample and the words spoken in it.";
    public static string MediaTextTooLong(int max) => $"The text is too long (at most {max} characters).";
    public static string MediaOtherProgram(string file) => $"Another program is using the graphics card ({file}).";
    public static string MediaNoMemory(double need, double free) =>
        $"This model needs about {need.ToString("0.#", CultureInfo.InvariantCulture)} GB of free graphics memory, {free.ToString("0.0", CultureInfo.InvariantCulture)} GB are free. Stop a model server first, or start anyway (slow).";
    public static string MediaNoRam(double need, double free) =>
        $"This model needs about {need.ToString("0", CultureInfo.InvariantCulture)} GB of free RAM, {free.ToString("0.0", CultureInfo.InvariantCulture)} GB are free. Close other programs first, or start anyway (slow).";
    public static string MediaNoCommit(double need, double free) =>
        $"This model needs about {need.ToString("0", CultureInfo.InvariantCulture)} GB of free RAM and page file together, {free.ToString("0.0", CultureInfo.InvariantCulture)} GB are free. Close other programs first. If you start anyway, other programs may crash.";
    public const string MediaBusy = "Another job is still running.", MediaGone = "This model is no longer saved.";
    public const string MediaInterrupted = "The server ended before this was finished.";
    public static string MediaFailed(int? code) => $"The model's program ended with an error (code {code?.ToString(CultureInfo.InvariantCulture) ?? "?"}). Details are in error.log next to the result.";

    public const string MediaCountTip = "Makes several versions to choose from. The model loads only once.", MediaKeep = "Keep only this";
    public static string MediaCountOf(MediaKind kind) => kind == MediaKind.Image ? "Images" : "Versions";
    public const string MediaKeepAsk = "Keep only this version? The other ones are deleted.";
    public const string MediaLoop = "End on the start image (loops smoothly)";
    public const string MediaVoicePick = "Saved voice", MediaVoiceUpload = "Upload a sample", MediaVoiceSave = "Save voice", MediaVoiceGone = "This voice is no longer saved.";
    public const string MediaVoiceSaveTip = "Save this voice under a name. A model that copies voices then speaks any text with it.";
    public static string MediaVoiceSaved(string name) => $"Voice “{name}” saved. Pick it with a model that copies voices (Qwen3-TTS Base).";
    public static string MediaVoiceExists(string name) => $"There is already a voice called “{name}”.";
    public static string MediaVoiceRemoveAsk(string name) => $"Delete the voice “{name}”? Results made with it stay.";
    public const string MediaName = "Name", MediaNameMissing = "Enter a name.", MediaRename = "Rename", MediaRenameTip = "The name is also used for the downloaded file";
    public const string MediaAll = "All", MediaSearch = "Search results", MediaNoMatch = "No result matches.";
    public static string MediaVersion(int n) => $"Version {n}";
    // Am Handy: die Einstellungen in einer Zeile
    public const string MediaOptsShow = "Change";

    // Geladen lassen
    public const string MediaLoad = "Load", MediaUnload = "Unload", MediaLoadedShort = "Loaded";
    public const string MediaLoadTip = "Keeps the model on the graphics card, so the next jobs start right away. Without it, the model loads and unloads for every job.";
    public static string MediaLoadedHint(int minutes) => $"Stays on the graphics card until you unload it or {minutes} minutes have passed without a job.";
    public const string MediaLoadedQueue = "Loaded for the queue. Leaves the graphics card after the last job that needs it.";
    public static string MediaOtherLoaded(string name) => $"{name} is still loaded. Unload it first.";
    public const string MediaUnloading = "The model is being unloaded. Try again in a moment.", MediaNotLoaded = "No model is loaded.";
    public const string MediaCannotKeep = "This model needs too much memory to stay loaded.";
    public static string MediaKeepEnded(int? code) => $"The loaded model ended unexpectedly (code {code?.ToString(CultureInfo.InvariantCulture) ?? "?"}).";
    public static string FreeVramMediaLine(string name) => $"• unload {name}";

    public const string MediaCreate = "Create", MediaStop = "Stop", MediaAnyway = "Start anyway", MediaDownload = "Download", MediaReuse = "Reuse prompt";
    // Warteschlange
    public const string MediaQueueAdd = "Add to queue", MediaQueueTitle = "Queue", MediaQueueClear = "Remove all", MediaQueueGone = "This job is no longer waiting.";
    public const string MediaQueueTip = "Runs when the jobs before it are done. The queue goes on after a restart.", MediaQueueClearAsk = "Remove all waiting jobs? The running one goes on.";
    public static string MediaQueueFull(int max) => $"The queue is full ({max} jobs).";
    public static string MediaQueuedAt(int n) => n == 1 ? "Added to the queue, it runs next." : $"Added to the queue as number {n}.";
    public static string MediaQueueRemove(string text) => "Remove from the queue: " + (text.Length > 40 ? text[..40] + "…" : text);
    public const string MediaReuseLost = "Text and settings are back. The image or voice sample is gone with its result, add it again.";
    public static string MediaTimes(int n) => n + " versions";
    public const string MediaReuseNote = "Text, model and settings are back. The next result will be a new one.", MediaReuseSub = "Text, model, settings", MediaUndo = "Undo";
    public const string MediaTemplateNote = "This image is the template now. Text and size are back.", MediaTemplateNoteEdit = "This image is the template now. Say what should change.", MediaToTemplateSub = "As template for the next one";
    public const string MediaTemplateShortName = "Template", MediaChange = "Change", MediaEndShort = "End image", MediaSecondShort = "2nd image", MediaSecondRemove = "Remove the second image";
    public const string MediaBack = "Results", MediaPrev = "Previous", MediaNext = "Next", MediaWaiting = "Waiting", MediaDrawn = "Almost done", MediaInputShort = "Write a prompt …";
    public static string MediaDeleteOneAsk(int rest) => $"Delete only this one? {(rest == 1 ? "The other one stays." : $"The other {rest} stay.")}";
    public static string MediaDeleteAllAsk(int n) => $"Delete this result with all {n} files?";
    public static string MediaDeleteAll(int n) => $"Remove all {n}";
    public static string MediaCreateCount(int n) => $"Create {n}";
    public static string MediaPosition(int n, int of) => $"{n} of {of}";
    public static string MediaOpen(string name) => $"Open: {name}";
    public static string MediaPercent(double s) => $"{(s * 100).ToString("0", CultureInfo.InvariantCulture)} %";
    public static string MediaFromImage(int n, string when) => $"Image {n} from {when}";
    public static string MediaFromResult(string when) => $"From {when}";
    public static string MediaTypical(double? typical) => typical is double s ? $"last ones took about {MediaTime(s)}" : "";
    public const string MediaReuseTip = "Put the text, the settings and the model back into the form", MediaDeleteAsk = "Delete this result and its file?";
    public const string MediaEmpty = "Describe an image, a sound, a sentence or a scene. Results appear here and stay saved.";
    public const string MediaEmpty3D = "Drop a picture or choose one. The 3D model appears here and stays saved.";
    public const string MediaInputImage = "Describe the image, in English works best … (Ctrl+Enter starts)";
    public const string MediaTemplate = "Template image (optional)", MediaTemplateRemove = "Without a template";
    public const string MediaEditImage = "Image to change (optional)", MediaEditImage2 = "Second image (optional)";
    public const string MediaEditHint = "Say what should change, for example: \"Change the background to a beach\". The result keeps the shape of the image.";
    public const string MediaEditHint2 = "In the text, the images are <image1> and <image2>.";
    public const string MediaTransparent = "Transparent background";
    public const string MediaQwenHint = "Good at text in the image and at changing images.";
    public const string MediaStrengthTip = "Low keeps the shapes of the template, high only its rough layout";
    public const string MediaToVideo = "Make a video", MediaToVideoTip = "Take this image as the start image of a video", MediaToTemplate = "Use this image";
    // Bild zu 3D
    public const string MediaChat = "Chat", MediaModelName = "3D model", MediaPicture = "Picture", MediaPictureRemove = "Remove the picture", MediaNoPicture = "Add a picture first.", MediaNoWebp = "This model can't read WebP. Remove the picture and add it again.";
    public const string MediaDrop = "Drop a picture here or click to choose", MediaPictureHint = "One object, bright, plain background, no text", MediaDropHint = MediaPictureHint + " · PNG, JPG or WebP";
    public const string MediaDetail = "Detail", MediaPreview = "Preview", MediaFull = "Full";
    public static string MediaDetailSub(int detail, double? typical) => detail.ToString(CultureInfo.InvariantCulture) + " · " + (typical is double s ? "about " + MediaTime(s) : detail == 512 ? "about 1 min" : "2 to 5 min");
    public const string MediaTo3D = "Make 3D", MediaTo3DTip = "Turn the object in this image into a 3D model";
    public const string MediaTo3DNote = "This image becomes a 3D model. It works best with one object on a plain background.";
    public const string MediaUseAgain = "Use again", MediaUseAgainSub = "Picture and settings", MediaDownloadGlb = "Download GLB";
    public const string MediaTurnHint = "Drag to turn · scroll or pinch to zoom · double-click to reset";
    public const string Media3DLoading = "Loading the 3D model …", Media3DFailed = "This browser can't show the 3D model. Download it to open it in another program.";
    public const string MediaMotionHint = "Now describe the motion, for example: “The spaceship flies past the camera with glowing engines, the camera follows it.”";
    public const string MediaMingHint = "Best at interfaces, icons and text in the image. Put text in quotation marks. Smaller sizes look worse.", MediaZHint = "Best at photo-like scenes. 2048 × 2048 fills a 16 GB card and takes more than ten minutes.";
    public const string MediaInputSound = "Describe the sound, in English works best … (Ctrl+Enter starts)";
    public const string MediaInputSpeech = "The text to speak … (Ctrl+Enter starts)", MediaInputVideo = "What happens in the video … (Ctrl+Enter starts)";
    public const string MediaSeconds = "Length (seconds)", MediaSteps = "Steps", MediaCfg = "Guidance", MediaSeed = "Seed (−1 = random)";
    public const string MediaLanguage = "Language", MediaVoice = "Describe the voice", MediaVoiceExample = "Adult woman, warm and calm, medium pitch, clear pronunciation";
    public const string MediaRefAudio = "Voice sample", MediaRefText = "Words spoken in the sample", MediaRefHint = "Only use voices you are allowed to copy.";
    public const string MediaImage = "Start image", MediaEndImage = "End image (optional)", MediaSize = "Size";
    public const string MediaUploading = "Uploading …", MediaWrongFile = "This file type doesn't work here.", MediaStopped = "Stopped";
    public static string MediaMore(int n) => $"Show older ({n})";
    public static string MediaUploadFailed(string why) => $"The upload failed: {why}";
    public static string MediaStage(string stage) => stage switch { "loading" => "Loading the model", "generating" => "Generating", _ => "Starting" };
    public static string MediaElapsed(TimeSpan t, double? typical) =>
        MediaTime(t.TotalSeconds) + (typical is double s ? $" · last ones took about {MediaTime(s)}" : "");
    public static string MediaTime(double seconds) => seconds < 90
        ? $"{seconds.ToString("0", CultureInfo.InvariantCulture)} s" : $"{(int)(seconds / 60)} min {(int)(seconds % 60)} s";
    public static string MediaStats(MediaResult r) =>
        $"{r.ModelName} · {r.Created.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} · made in {MediaTime(r.TookSeconds)} · {(r.Files.Sum(v => v.Bytes) / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture)} MB" + (r.Files.Count > 1 ? "" : $" · seed {r.Request.Seed}");
}
