using System.Globalization;

namespace StykkerLlm.Core;

// Texte der Agent-Läufe (externe Agenten wie Pi) für Web und Fenster. Die Seite AgentRuns.razor zeigt an und ruft auf.
public static partial class Strings
{
    // Meldungen aus dem Ablauf (kommen auch in gespeicherten Läufen vor)
    public const string AgentRunEvalBusy = "Model tests are running – an agent run starts after them.";
    public const string AgentRunNoProfile = "agent profile not found";
    public const string AgentRunProfileIncomplete = "agent profile is disabled or has no program";
    public const string AgentRunNoTask = "task folder of the profile not found";
    public const string AgentRunNoServer = "target server not found";
    public const string AgentRunBusy = "an agent run is already running";
    public const string AgentRunSkippedOffline = "skipped: target server is not online";

    // Seite und Menü
    public const string AgentRunsNav = "Agent runs", AgentRunsTitle = "Agent runs";
    public const string AgentRunsHint = "An external agent (for example Pi) works on a task in its own folder. The result stays here: the scene, the events, the final image and the figures.";
    public const string AgentRunsEmpty = "No agent runs yet.";
    public const string AgentRunsNoProfiles = "No agent profile yet. Profiles are in agent-settings.json in the data folder.";
    public const string AgentRunsProfile = "Profile", AgentRunsTarget = "Target server", AgentRunsStart = "Start run";
    public const string AgentRunsTargetOffline = "not online";
    public const string AgentRunsImport = "Import runs…", AgentRunsImportFolder = "Folder with runs (Pi format)";
    public const string AgentRunsImportHint = "Copies the runs; the source folder is not changed.";
    public const string AgentRunsCompare = "Compare", AgentRunsCompareHint = "Select 2 to 4 runs.";
    public const string AgentRunsOpenScene = "Open scene", AgentRunsRecording = "Recording", AgentRunsEvents = "events.jsonl";
    public const string AgentRunsFiles = "Files", AgentRunsNoImage = "no image";
    public const string AgentRunsDelete = "Delete", AgentRunsDeleteConfirm = "Really delete? Folder and work files are removed.";
    public const string AgentRunsSave = "Save rating", AgentRunsNote = "Note";
    public const string AgentRunsFilterModel = "Model", AgentRunsFilterEngine = "Engine", AgentRunsFilterTask = "Task", AgentRunsAll = "all";
    public const string AgentRunsLive = "Running", AgentRunsRounds = "Rounds", AgentRunsTools = "Tools", AgentRunsErrors = "Tool errors";
    public const string AgentRunsMinutes = "Minutes", AgentRunsContext = "Largest context", AgentRunsOutputTokens = "Output tokens";
    public const string AgentRunsCompactions = "Compactions", AgentRunsImages = "Images viewed", AgentRunsExpected = "Expected files";
    public const string AgentRunsOutside = "Writes outside the work folder", AgentRunsFinalMessage = "Final message";
    public const string AgentRunsOrigin = "Origin", AgentRunsOriginRun = "run", AgentRunsOriginImport = "imported";
    public const string AgentRunsNoStats = "no figures (plain output)";
    public const string AgentRunsSceneHint = "The scene runs sandboxed: no access to this page.";
    public const string AgentRunsStatusRunning = "running", AgentRunsStatusDone = "done", AgentRunsStatusTimeout = "time limit",
        AgentRunsStatusError = "error", AgentRunsStatusSkipped = "skipped", AgentRunsStatusUnknown = "unknown";
    public const string AgentRunsSelected = "selected", AgentRunsStatus = "Status";
    public static string AgentRunsCompareCount(int n) => $"{n} of 4 selected";
    public static string AgentRunsRoundsOf(int n) => $"{n} rounds";
    public static string AgentRunsMinutesOf(double m) => m.ToString("0.0", CultureInfo.InvariantCulture) + " min";
    public static string AgentRunsImported(int imported, int skipped) => $"Imported {imported}, skipped {skipped} (already there).";
    public static string AgentRunsStatusText(string status) => status switch
    {
        "running" => AgentRunsStatusRunning, "done" => AgentRunsStatusDone, "timeout" => AgentRunsStatusTimeout,
        "error" => AgentRunsStatusError, "skipped" => AgentRunsStatusSkipped, _ => AgentRunsStatusUnknown,
    };
}
