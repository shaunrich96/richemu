using Avalonia.Controls;

namespace RichEmu.App;

/// <summary>The library's window on a computer.</summary>
public sealed class LibraryWindow : Window
{
    public LibraryWindow()
    {
        Title = "RichEMU";
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://RichEMU/Assets/RichEMU.ico")));
        (Width, Height, MinWidth, MinHeight) = (1360, 800, 900, 560);
        if (Player.TestScript.WindowSize is { } size) (Width, Height, MinWidth, MinHeight) = (size.Width, size.Height, 0, 0);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var library = new LibraryView();
        Content = library;
        Closed += (_, _) => library.Shut();
    }
}
