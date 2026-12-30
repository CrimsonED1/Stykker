namespace StykkerLlm.Core;

// Texte des Mini-Harness (Prompt an ein geladenes Modell). Fenster, Web und TUI zeigen dieselben Sätze.
public static partial class Strings
{
    public const string BtnPrompt = "Prompt", PromptTitle = "Prompt the model";
    public const string PromptHint = "Talk to the loaded model directly (OpenAI API, streamed). Follow-up questions keep the conversation; Clear starts over.";
    public const string PromptSystem = "System prompt (optional)";
    public const string PromptTemperature = "Temperature", PromptMaxTokens = "Max tokens", PromptModel = "Model", PromptApiKey = "API key (only if the server needs one)";
    public const string PromptInput = "Your message … (Ctrl+Enter sends)";
    public const string BtnSend = "Send", BtnStopAnswer = "Stop", BtnClear = "Clear";
    public const string PromptThinking = "thinking";
    public const string PromptYou = "You", PromptModelSays = "Model";
    public const string PromptBusy = "An answer is still coming.";
    public const string PromptNeedsKey = "The server wants an API key (started with --api-key). Enter it under Advanced.";
    public const string PromptNoServer = "No server with a loaded model.";
    // Einträge „Via Stykker-Proxy“ (Cloud-Modelle und das aktuelle Ziel des Proxys)
    public const string PromptViaGroup = "Via Stykker-Proxy", PromptViaCurrent = "Stykker-Proxy · current target";
    public const string PromptViaHint = "Sent through the Stykker-Proxy, which adds the provider's key. This page never sees the key.";
    public const string PromptViaGone = "This model is no longer offered by the proxy. Choose another one.";
    public static string PromptHttpError(int code, string text) => $"HTTP {code}: {text}";
    public static string PromptNotReachable(string why) => $"Server not reachable: {why}";
    // Werkzeuge
    public const string PromptToolsOn = "Tools: read, list, write, edit, cmd/PowerShell";
    public const string PromptWorkdir = "Working folder (tools stay inside)";
    public const string PromptAutoApprove = "write, edit and commands without asking";
    public const string PromptToolsHint = "The model may read and list files in the working folder. Writing, editing and commands ask first – a command can reach beyond the folder, so read it before you allow it. llama.cpp needs --jinja for tools.";
    public const string ToolApproveTitle = "The model wants to run a tool";
    public const string BtnAllow = "Allow", BtnRefuse = "Refuse";
    public const string ToolDenied = "Refused by the user.";
    public const string ToolOutside = "Path is outside the working folder.";
    public const string ToolBadArguments = "Arguments are not valid JSON or a value is missing.";
    public const string ToolTimeout = "Stopped after 60 s.";
    public const string ToolTruncated = "… (output cut)";
    public const string PromptNoWorkdir = "Pick a working folder that exists.";
    // Ordner-Wähler und erweiterte Optionen der Prompt-Seite
    public const string PromptChooseFolder = "Choose folder…", PromptUseFolder = "Use this folder", PromptFolderCancel = "Cancel";
    public const string PromptFolderUp = "Up one level", PromptFolderDrives = "Drives", PromptFolderEmpty = "No subfolders here.";
    public const string PromptFolderFailed = "This folder can't be opened.", PromptAdvanced = "Advanced";
    // Frühere Prompts (PromptHistory)
    public const string RecentBtn = "Recent", RecentPrompts = "Recent prompts", RecentTip = "Earlier prompts with their model and settings. Kept on this PC, also after a restart.";
    public const string RecentEmpty = "Nothing yet. Every prompt you send is kept here with its model and settings.";
    public const string RecentSearch = "Search text or model", RecentNoMatch = "No prompt matches.", RecentClear = "Clear all";
    public const string RecentClearAsk = "Forget all recent prompts? Images, sounds and videos stay.";
    public const string RecentWhere = "Kept on this PC, the newest 60.";
    public static string RecentRemove(string text) => "Remove from the list: " + (text.Length > 40 ? text[..40] + "…" : text);
    public static string RecentText(double temperature, int maxTokens) => FormattableString.Invariant($"temperature {temperature:0.##} · {maxTokens} tokens");
    public static string RecentGone(string name) => $"{name} is not available right now. Text and settings are filled in for the chosen model.";
    public static string RecentNoModel(string name) => $"{name} is no longer saved under Models, and no other model of this kind is.";
    public static string ToolNotFound(string path) => $"Not found: {path}";
    public static string ToolTooBig(int bytes) => $"File is larger than {bytes / 1000} KB – read it with offset and limit.";
    public static string ToolWritten(string path, int chars) => $"Wrote {path} ({chars} chars).";
    public static string ToolEdited(string path) => $"Edited {path}.";
    public static string ToolEditCount(int n) => n == 0 ? "old_text was not found." : $"old_text occurs {n} times – make it unique.";
    public static string ToolUnknown(string name) => $"Unknown tool '{name}'.";
    public static string ToolTooManySteps(int n) => $"Stopped after {n} tool rounds.";

}
