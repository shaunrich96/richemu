using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace RichEmu.App;

public sealed class LibraryApp : Application
{
    public static readonly FontFamily Condensed = new("avares://RichEMU/Assets#Roboto Condensed");

    public override void Initialize()
    {
        var fluent = new FluentTheme();
        fluent.Palettes[ThemeVariant.Dark] = new ColorPaletteResources { Accent = Look.Accent, RegionColor = Look.Room };
        Styles.Add(fluent);
        Styles.Add(new Style(s => s.OfType<Window>()) { Setters = { new Setter(Window.FontFamilyProperty, Condensed), new Setter(Window.FontSizeProperty, 17.0) } });
        void Flat(string name, Thickness padding, double corner)
        {
            Styles.Add(new Style(s => s.OfType<Button>().Class(name))
            {
                Setters =
                {
                    new Setter(Button.PaddingProperty, padding), new Setter(Button.CornerRadiusProperty, new CornerRadius(corner)),
                    new Setter(Button.BackgroundProperty, Brushes.Transparent), new Setter(Button.BorderThicknessProperty, new Thickness(0)),
                },
            });
        }
        Flat("tile", new Thickness(5), 6);
        Styles.Add(new Style(s => s.OfType<Button>().Class("tile")) { Setters = { new Setter(Button.BorderThicknessProperty, new Thickness(3)), new Setter(Button.BorderBrushProperty, Brushes.Transparent) } });
        Flat("rail", new Thickness(20, 9), 0);
        Flat("plain", new Thickness(16, 10), 4);
        Flat("play", new Thickness(16, 14), 4);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new LibraryWindow();
        base.OnFrameworkInitializationCompleted();
    }

    public static AppBuilder Build() => AppBuilder.Configure<LibraryApp>().UsePlatformDetect();
}
