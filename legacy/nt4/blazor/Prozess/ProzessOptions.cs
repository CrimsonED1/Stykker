namespace Nt4Blazor.Prozess;

// Section "Prozess" in appsettings. Access uses the machine keys from "Dnc:Machines",
// so one key per machine is enough for programs and process data.
public sealed class ProzessOptions
{
    // Process data per machine and day: <DataRoot>/<MACHINE>/YYYYMMDD.csv. Relative paths start at the app folder.
    public string DataRoot { get; set; } = "prozess-daten";

    // Largest accepted request body. NT4PROZ.EXE sends at most 32 KB per request.
    public int MaxBodyBytes { get; set; } = 64 * 1024;
}
