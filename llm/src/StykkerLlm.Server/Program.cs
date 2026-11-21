// StykkerLLM-Server: der Server als eigenes Programm. Der Rumpf steht in LlmServer.cs, damit die Zentrale ihn auch in
// ihrem Prozess starten kann (docs/plan-hub-module.md, M5).
return await StykkerLlm.Server.LlmServer.RunAsync(args);
