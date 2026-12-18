// StykkerLLM-Server: der Server als eigenes Programm. Der Rumpf steht in LlmServer.cs, damit die Zentrale ihn auch in
// ihrem Prozess starten kann (docs/plan-hub-module.md, M5).
// Die Zentrale löst die App ab (StandaloneApps.Close in Stykker.Shared): auf das Ereignis Local\Stykker.Quit.llm hin
// sauber beenden. Nur hier, nicht in LlmServer.RunAsync – dort läuft auch das Modul der Zentrale.
using var stop = new CancellationTokenSource();
using var quit = OperatingSystem.IsWindows() ? new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\Stykker.Quit.llm") : null;
var quitWait = quit == null ? null : ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => stop.Cancel(), null, Timeout.Infinite, executeOnlyOnce: true);
try { return await StykkerLlm.Server.LlmServer.RunAsync(args, ct: stop.Token); }
finally { quitWait?.Unregister(null); }
