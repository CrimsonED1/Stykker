using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using StykkerZip.Core;

namespace StykkerZip.UI;

public sealed record PartRow(string Name, string Size, string Broken, string Verdict, IBrush Brush, FontWeight Weight);
public sealed record FileRow(string Path, string Error, string Parts);

public partial class MainWindow : Window
{
    Report? _last;

    static App TheApp => (App)Application.Current!;
    static IBrush Token(string name) => (IBrush)Application.Current!.Resources[name]!;

    // Gewähltes Thema bleibt über Neustarts (nur diese eine Zeile, pro Benutzer).
    static readonly string ThemeFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stykker", "StykkerZip", "theme.txt");

    void Theme_Click(object? sender, RoutedEventArgs e)
    {
        TheApp.Themes.Next();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ThemeFile)!);
            File.WriteAllText(ThemeFile, TheApp.Themes.Current.Id);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        UpdateThemeButton();
        if (_last != null) Show(_last);
    }

    void LogToggle_Changed(object? sender, RoutedEventArgs e) =>
        LogToggle.Content = LogToggle.IsChecked == true ? "Hide 7-Zip output" : "Show 7-Zip output";

    void UpdateThemeButton() => ThemeButton.Content = "Theme: " + TheApp.Themes.Current.Name;

    public MainWindow()
    {
        if (Program.ThemeId == null)
            try { if (File.Exists(ThemeFile)) TheApp.Themes.Select(File.ReadAllText(ThemeFile).Trim()); }
            catch (IOException) { }
        InitializeComponent();
        UpdateThemeButton();
        if (SevenZip.Find() == null)
            StatusText.Text = OperatingSystem.IsWindows()
                ? "7-Zip not found. Install it from 7-zip.org."
                : "7-Zip not found. Install the package 7zip (or p7zip-full).";
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Program.CheckPath is not { } path) return;
        await Check(Path.GetFullPath(path));
        if (Program.SnapshotPath is { } png)
        {
            await Task.Delay(300);
            var size = new PixelSize((int)Bounds.Width, (int)Bounds.Height);
            using var bmp = new RenderTargetBitmap(size);
            bmp.Render(this);
#pragma warning disable CS0618 // Avalonia 12: Save(Stream) ist als veraltet markiert, schreibt aber weiter PNG
            using (var fs = File.Create(png)) bmp.Save(fs);
#pragma warning restore CS0618
            Close();
        }
    }

    async void Open_Click(object? sender, RoutedEventArgs e)
    {
        if (SevenZip.Find() == null) return;

        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose any part of the archive",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("ZIP parts") { Patterns = ["*.zip", "*.z??", "*.Z??", "*.ZIP"] }, FilePickerFileTypes.All]
        });
        var path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        if (path != null) await Check(path);
    }

    async Task Check(string path)
    {
        var sevenZip = SevenZip.Find();
        if (sevenZip == null) return;

        OpenButton.IsEnabled = false;
        StatusText.Text = "Checking … (large archives take a while)";
        StatusText.Foreground = Token("muted");
        _last = null;
        ArchiveText.Text = path;
        PartsList.ItemsSource = null;
        FilesList.ItemsSource = null;
        LogBox.Text = "";
        try
        {
            var r = await Task.Run(() => Analyzer.AnalyzeAsync(path, sevenZip));
            Show(r);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Check failed: " + ex.Message;
            StatusText.Foreground = Token("bad");
        }
        finally { OpenButton.IsEnabled = true; }
    }

    void Show(Report r)
    {
        _last = r;
        StatusText.Text = r.Summary;
        StatusText.Foreground = Token(r.AllOk ? "good" : "bad");
        PartsList.ItemsSource = r.Parts.Select(p => new PartRow(
            p.Name, $"{p.Size:N0}", p.BrokenFiles > 0 ? p.BrokenFiles.ToString() : "",
            p.State switch { PartState.Suspect => "SUSPECT – " + p.Note, PartState.Affected => p.Note, _ => "ok" },
            Token(p.State switch { PartState.Suspect => "bad", PartState.Affected => "warn", _ => "good" }),
            p.State == PartState.Suspect ? FontWeight.Bold : FontWeight.Normal)).ToList();
        FilesList.ItemsSource = r.Files.Select(f => new FileRow(
            f.Path, f.Error, f.Parts.Count > 0 ? string.Join(", ", f.Parts) : "unknown")).ToList();
        LogBox.Text = r.Log;
    }
}
