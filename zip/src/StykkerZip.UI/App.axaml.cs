using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using StykkerZip.UI.Theming;

namespace StykkerZip.UI;

public partial class App : Application
{
    // Aktives Thema der Stykker-Familie; legt die Farben als Ressourcen unter den Token-Namen ab.
    public ThemeService Themes { get; private set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var design = DesignTokens.LoadEmbedded();
            Resources["SansFont"] = FontStack.Pick(design.SansFamilies, FontManager.Current.SystemFonts);
            Resources["MonoFont"] = FontStack.Pick(design.MonoFamilies, FontManager.Current.SystemFonts);
            Themes = new ThemeService(this, design.Themes);
            if (Program.ThemeId is { } id) Themes.Select(id);
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
