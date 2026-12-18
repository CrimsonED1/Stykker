namespace Stykker.Pairing;

// Die festen Ports der Suite (AGENTS.md, Abschnitt „Ports and files“; docs/plan-stykkernode.md). Jeder Wert steht hier
// genau einmal. Hub, SYS, LLM und die Zentrale lesen ihn von dort. Die Datei liegt in Stykker.Pairing, weil alle drei
// Werkzeuge sie ohnehin brauchen und StykkerLLM nicht gegen Stykker.Shared gebaut wird.
// Feste Ports seit 2026-10-14: die Zentrale 17400, StykkerLLM 17401, StykkerSYS 17402; StykkerCMD ist nur reserviert
// (17403, noch nicht gebaut). StykkerMeshShare hat 17404 (seit 2026-11-19). Fremde Dienste (Weiterleitung) beginnen ab 17450; ihre Beispiele stehen in den Docs.
public static class StykkerPorts
{
    public const int Hub = 17400;   // die Zentrale (StykkerHub-Server)
    public const int Llm = 17401;   // StykkerLLM: Web und API
    public const int Sys = 17402;   // StykkerSYS
    public const int MeshShare = 17404;   // StykkerMeshShare: Web, API und der Abgleich zwischen den PCs (TCP), Suche im LAN (UDP)
    public const int MeshShareHttps = 17444;   // StykkerMeshShare über HTTPS (tailscale serve, für die Web-App am Handy)

    // Über HTTPS (tailscale serve auf diesem PC) liegt jedes Werkzeug 40 Ports höher: die Zentrale 17440, LLM 17441,
    // MeshShare 17444. Der eigene Port ist schon belegt, weil das Werkzeug dort selbst im Netz lauscht.
    public const int HttpsOffset = 40;
    public static int OverHttps(int port) => port + HttpsOffset;
    // Der Port, unter dem der Browser ein Werkzeug erreicht: über HTTPS der verschobene, sonst der eigene
    public static int ForScheme(string scheme, int port) => scheme == "https" ? OverHttps(port) : port;
}
