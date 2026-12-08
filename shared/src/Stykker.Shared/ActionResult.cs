using System.Text.Json.Serialization;

namespace Stykker.Shared;

// Das Ergebnis einer Aktion. Jede Antwort sagt in Worten, was passiert ist – die Oberfläche zeigt den Text
// unverändert an (englisch, wie die ganze Oberfläche). Fehler sind Ergebnisse, keine Ausnahmen.
public sealed record ActionResult(bool Ok, string Message)
{
    // Die Eingabe selbst taugt nicht (fehlt, außerhalb des Bereichs): 400 statt 409. Nicht im JSON.
    [JsonIgnore] public bool BadInput { get; init; }

    public static ActionResult Invalid(string message) => new(false, message) { BadInput = true };
}
