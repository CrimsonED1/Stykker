using System.Globalization;

namespace StykkerLlm.Core;

// Texte der Modelltests für Web und TUI (Bereich 9 aus docs/ui.md). Die Seiten und Befehle zeigen an und
// rufen auf; was hier steht, steht in Fenster, Web und TUI gleich.
public static partial class Strings
{
    // Spalten und Bereiche
    public const string EvalQueueTitle = "Queue", EvalSuite = "Suite", EvalSuites = "Suites", EvalProgress = "Progress", EvalScore = "Score";
    public const string EvalTasksTitle = "Tasks";
    public const string EvalTotal = "Total", EvalRunsSaved = "runs saved", EvalTime = "Time", EvalSize = "Size", EvalSource = "Source";
    // Rechner, auf dem das Modell lief – damit dieselbe Modelldatei auf zwei Rechnern zwei Zeilen ergibt
    public const string EvalMachine = "Machine";
    public const string EvalTest = "Test", EvalTask = "Task", EvalAnswer = "Answer", EvalTaskMatrix = "Tasks · latest run per model";
    public const string EvalRanking = "Ranking", EvalReload = "↻ Reload", EvalModelsForTests = "Models for tests", EvalAddManual = "+ Add manually";
    public const string EvalPort = "Port", EvalProgram = "Program";

    // Lauf und Warteschlange
    public const string EvalNoModelsRuns = "No models yet – open Models and press “Find models”.";
    public const string EvalNoPython = "No Python found – coding tasks will be skipped.";
    public const string EvalNoResults = "No results yet.";
    public const string EvalNoAnswer = "(no answer text)";
    public const string EvalLive = "Live";
    // Laufende Aufgabe: seit wann, und wie schnell der Server gerade schreibt (bei langsamen Modellen sieht man sonst minutenlang nichts)
    public static string EvalRunningFor(double sec, double? tps) =>
        $"{sec.ToString("0", CultureInfo.InvariantCulture)} s" + (tps is > 0 ? $" · {tps.Value.ToString("0.0", CultureInfo.InvariantCulture)} t/s" : "");
    public static string EvalJobs(int n) => $"{n} jobs";
    public static string EvalJobsLeft(int left, int all) => $"{left} of {all} left";
    public static string EvalModelsTimesSuites(int models, int suites) => $"{models} models × {suites} suites";
    public static string EvalTasksCount(int n) => $"{n} tasks";
    public static string EvalSuiteBuiltIn => " · built-in";
    public static string EvalRounds(int n) => $"{n} rounds";

    // Modelle
    public const string EvalLlamaServer = "llama-server used for found GGUF files";
    public const string EvalModelRoots = "Folders searched for GGUF files (one per line)";
    public const string EvalArgsHint = "Arguments (the port in the arguments must match the port column)";
    public static string EvalModelFile(string file) => $"Model file: {file}";
    public const string EvalSearching = "searching …", EvalNoNewModels = "no new models found";
    public static string EvalNewModels(int n) => $"{n} new models (found GGUF files start unchecked)";

    // Katalog: eigene Suiten bearbeiten
    public const string EvalNewSuiteName = "new-suite-name";
    public const string EvalCatalogHint =
        "Pick a suite and a test, or create your own suite. Built-in suites are read-only; your suites are saved as JSON in the data folder (";
    public const string EvalReadOnlyTest = "Test (read-only)", EvalEditTest = "Edit test";
    public const string EvalTitle2 = "Title", EvalCategory = "Category", EvalMaxTokens = "Max tokens", EvalPrompt = "Prompt", EvalCheck = "Check";
    public const string EvalExpectedContains = "Must contain (comma-separated)", EvalExpectedExact = "Exact answer (alternatives comma-separated)";
    public const string EvalExpectedNumber = "Expected number", EvalExpectedJson = "Required JSON keys (comma-separated)";
    public const string EvalExpectedOther = "Expected (not used for this check)";
    public const string EvalPattern = "Pattern (.NET regex, case-insensitive)";
    public const string EvalPythonChecks = "Python checks – the answer is in the variable answer, use assert";
    public const string EvalPythonTests = "Python tests run after the model's code, use assert";
    public const string EvalHarnessTests = "Test script with named cases (@@ANZAHL / @@PRUEFUNG / @@ENDE) – each passed case is a partial point";
    public const string EvalChooseName = "Choose a new, unused name.", EvalOwnSuiteDescription = "My own tests", EvalNewTaskTitle = "New test";
    public const string EvalSaved = "Saved.", EvalDeleted = "Deleted.";
    public static string EvalSuiteFolder(string dir) => EvalCatalogHint + dir + ")";

    // Karten und Markierungen der Ergebnismatrix (Muster der Tabelle)
    public const string EvalMarkSkip = "skip", EvalMarkErr = "err", EvalMarkPass = "✓", EvalMarkHalf = "½", EvalMarkFail = "✗", EvalMarkNone = "–";
    public static string EvalSeconds(double sec) => $"{sec.ToString("0", CultureInfo.InvariantCulture)} s";
    public static string EvalSeconds1(double sec) => $"{sec.ToString("0.0", CultureInfo.InvariantCulture)} s";

    public static string EvalQueued(string msg) => $"{msg} model(s) with the built-in suite";

    // Rangliste: Reiter je Rolle der Suite, Statistik, Diagramme
    public const string EvalRoleAll = "All";
    public static string EvalRoleName(string role) => role.ToLowerInvariant() switch
    {
        "" => "Other", "coding" => "Coding", "engineering" => "Engineering", "vision" => "Vision", "agent" => "Agent",
        var r => char.ToUpperInvariant(r[0]) + r[1..],
    };
    public const string EvalColCi = "± 95 %", EvalColFull = "Full pass", EvalColMinTask = "min / task", EvalColCut = "Cut off";
    // Sortierbare Rangliste: Pfeil am sortierten Spaltenkopf, Tooltip, neue Spalte „letzter Lauf“
    public const string EvalSortAsc = "▲", EvalSortDesc = "▼", EvalSortTip = "Sort by this column · click again to reverse";
    public const string EvalColLast = "Last run";
    public const string EvalColEngine = "Engine", EvalColOptions = "Options";
    public const string EvalCiTip = "95 % range of the score from the repeats (1.96 × standard error). Empty: only one run.";
    public const string EvalCutTip = "Answers that hit the token limit (finish_reason = length) – mostly endless thinking, 0 points";
    public static string EvalReliable(double points) =>
        $"Differences below {points.ToString("0.0", CultureInfo.InvariantCulture)} points are not reliable (95 %). Models that share a rank are a tie.";
    public const string EvalOneRunOnly = "Each model ran once: repeat the runs (2–3 times) to see which differences are real.";
    public const string EvalChartBars = "Score per model · line = 95 % range";
    public const string EvalChartScatter = "Score against minutes per task · top left is best";
    public const string EvalChartHint = "The numbers in the score-vs-time chart are the bars from the top. Hover a bar or point for model, rank and values.";
    public const string EvalMarkCut = "CUT";

    // Neuer Lauf: Felder je Anfrage
    public const string EvalOptions = "Request options", EvalOptMaxTokens = "Max tokens (0 = task)", EvalOptThinking = "Thinking", EvalOptEffort = "Reasoning effort";
    public const string EvalOptServer = "server", EvalOptOn = "on", EvalOptOff = "off";
    public const string EvalOptExtra = "Extra request fields (JSON object, optional)";
    public const string EvalOptHint = "Engines set their own thinking budgets (e.g. effort low or a budget from max tokens). Set them here so runs on different engines are comparable; the options are saved with each run and get their own row.";

    // Katalog: Angaben der Suite und Selbsttest
    public static string EvalSuiteInfo(string role, bool byTasks, int tasks, int images) =>
        $"{tasks} tasks" + (images > 0 ? $" · {images} with images" : "") + (role.Length > 0 ? $" · role {role}" : "") +
        (byTasks ? " · every task counts the same" : " · every category counts the same");
    public const string EvalSelfCheck = "Self-check";
    public const string EvalSelfCheckHint = "Grades the reference answers without a model: they must get 100 %, the deliberately wrong ones less. Run it after adding or changing a task.";
    public static string EvalSelfCheckNone(string file) => $"No self-check for this suite. Put the reference answers in {file} (\"<task id>\": {{\"referenz\": …, \"fehl\": […]}}).";
    public static string EvalSelfCheckRunning(int done, int all) => $"checking {done} of {all} …";
    public static string EvalSelfCheckResult(int ok, int all, int missing) =>
        $"{ok} of {all} tasks correct" + (missing > 0 ? $" · {missing} tasks have no reference answer" : "");
    public const string EvalSelfRef = "Reference", EvalSelfWrong = "Best wrong";


}