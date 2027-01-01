using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RichEmu.Library;
using RichEmu.Player;

namespace RichEmu.App;

/// <summary>One game on the shelf: its box, or a plain cartridge label if there is no picture.</summary>
public sealed class GameTile : Button
{
    public const double ArtWidth = 156, ArtHeight = 200, Pitch = 180;
    protected override Type StyleKeyOverride => typeof(Button);
    public Game Game { get; }

    public GameTile(Game game, MetadataService art, Pictures pictures)
    {
        Game = game;
        Classes.Add("tile");
        var picture = new Image { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Bottom };
        var label = Label(game, ArtWidth, ArtWidth * 0.86);
        label.VerticalAlignment = VerticalAlignment.Bottom;
        FocusAdorner = null; // the whole tile changes color instead
        // A label already says the title, so it isn't repeated underneath.
        var title = new TextBlock { Text = game.Title, FontSize = 15, MaxLines = 2, Height = 38, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0 };
        Content = new StackPanel
        {
            Width = ArtWidth, Spacing = 8,
            Children =
            {
                new Panel { Height = ArtHeight, Children = { label, picture } },
                title,
            },
        };
        if (game.Missing) Opacity = 0.45;
        Avalonia.Automation.AutomationProperties.SetName(this, $"{game.Title}, {ControlNames.Of(game.System)}{(game.Missing ? ", file missing" : "")}");
        if (art.BestArt(game.Id) is not { } path) return;
        if (pictures.Ready(path, 312) is { } ready) Use(ready); else _ = LoadAsync();

        void Use(Avalonia.Media.Imaging.Bitmap image) { picture.Source = image; label.IsVisible = false; title.Opacity = 1; }
        async Task LoadAsync() { if (await pictures.LoadAsync(path, 312) is { } image) Use(image); }
    }

    public static Border Label(Game game, double width, double height)
    {
        var theme = ConsoleTheme.For(game.System);
        return new Border
        {
            Width = width, Height = height, Background = new SolidColorBrush(theme.Accent), CornerRadius = new CornerRadius(3), Padding = new Thickness(12),
            Child = new TextBlock
            {
                Text = game.Title, FontSize = 22, LineHeight = 24, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, MaxLines = 5, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(theme.OnAccent), VerticalAlignment = VerticalAlignment.Bottom,
            },
        };
    }
}
