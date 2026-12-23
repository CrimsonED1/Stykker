namespace StykkerLlm.Core;

// Hinweis auf einer stehengebliebenen Seite (App.razor, stale.js)
public static partial class Strings
{
    public const string StaleReload = "Display is out of date. Reloading …";
    public const string StaleInput = "Display is out of date. Not reloaded, because it would discard your input on this page.";
    public const string StaleLimit = "Display is out of date. Reloading did not help so far.";
    public const string StaleGone = "Display is out of date. StykkerLLM does not answer; the page reloads when it is back.";
    public const string StaleEngine = "Values are out of date: no new measurement for more than 10 seconds.";
    public const string StaleBtn = "Reload now";
}
