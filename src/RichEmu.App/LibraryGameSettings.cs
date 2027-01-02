using Avalonia.Controls;
using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;

namespace RichEmu.App;

/// <summary>Settings for one game, which win over the ones for every game.</summary>
public sealed partial class LibraryWindow
{
    private static readonly (string Name, ScaleMode Value)[] SizeChoices = [("Fit the screen", ScaleMode.Fit), ("Whole pixels", ScaleMode.WholePixels), ("Stretch", ScaleMode.Stretch)];
    private static readonly (string Name, bool Value)[] LookChoices = [("Sharp", false), ("Smooth", true)];
    private static readonly (string Name, ScreenFilter Value)[] FilterChoices = [("Off", ScreenFilter.Off), ("Scanlines", ScreenFilter.Scanlines), ("CRT television", ScreenFilter.Crt), ("Curved CRT television", ScreenFilter.CurvedCrt)];
    private static readonly (string Name, bool Value)[] SnesChoices = [("Standard", false), ("Extra accurate, needs a fast computer", true)];
    private static readonly (string Name, SystemId System)[] DetailSystems =
    [
        ("Nintendo 64", SystemId.N64), ("PSP", SystemId.Psp), ("Dreamcast", SystemId.Dreamcast), ("GameCube", SystemId.GameCube),
        ("Xbox", SystemId.Xbox), ("PS Vita", SystemId.Vita), ("PlayStation 2", SystemId.Ps2), ("PlayStation 3", SystemId.Ps3),
    ];

    private static (string Name, int Value)[] DetailChoices(SystemId system) => system switch
    {
        SystemId.N64 => [("Original", 1), ("2x", 2), ("4x, needs a strong graphics card", 4)],
        SystemId.Psp => [("Original", 1), ("2x", 2), ("3x", 3), ("4x", 4)],
        SystemId.Ps3 => [("Original", 1), ("2x, needs a strong graphics card", 2), ("3x, needs a very strong graphics card", 3)],
        _ => [("Original", 1), ("2x", 2), ("3x", 3), ("4x, needs a strong graphics card", 4)],
    };

    private void ShowGameSettings(Game game)
    {
        var store = new GameSettingsStore(_paths.GameSettings);
        var general = AppSettings.Load(_paths.Settings);
        var own = store.Load(game.Id);
        // The first choice follows the general setting and says what that currently is.
        Control Own<T>(string label, (string Name, T Value)[] options, T usual, T? current, Func<GameSettings, T?, GameSettings> set) where T : struct =>
            Choice<T?>(label, [($"Same as other games ({options.FirstOrDefault(o => Equals(o.Value, usual)).Name ?? "Original"})", null), .. options.Select(o => (o.Name, (T?)o.Value))], current,
                v => { if (!store.Change(game.Id, s => set(s, v))) SayBriefly("Your settings could not be saved"); });

        List<Control> content = [Note(game.Title), Head("Picture"),
            Own("Picture size", SizeChoices, general.Scale, own.Scale, (s, v) => s with { Scale = v }),
            Own("Look", LookChoices, general.Smooth, own.Smooth, (s, v) => s with { Smooth = v })];
        if (game.System.UsedTelevision()) content.Add(Own("TV filter", FilterChoices, general.Filter, own.Filter, (s, v) => s with { Filter = v }));
        if (general.DetailFor(game.System) is { } detail) content.Add(Own("Detail", DetailChoices(game.System), detail, own.Detail, (s, v) => s with { Detail = v }));
        if (game.System == SystemId.Snes)
            content.AddRange([Own("SNES picture", SnesChoices, general.SnesAccurate, own.SnesAccurate, (s, v) => s with { SnesAccurate = v }),
                Note("Save states made with one SNES setting can't be loaded with the other. Normal in-game saves always work.")]);
        content.Add(GameEnhancements(game, (label, usual, current, set) => Own(label, OnOff, usual, current, set), general, own, change => { if (!store.Change(game.Id, change)) SayBriefly("Your settings could not be saved"); }));
        content.AddRange([Note("Changes count from the next time you start the game."),
            Flat("plain", "Use the same settings as other games", () => { if (!store.Change(game.Id, _ => new())) SayBriefly("Your settings could not be saved"); ShowGameSettings(game); }),
            Flat("plain", "Close", CloseOverlay)]);
        OpenOverlay("Settings for this game", [.. content]);
        _settingsGame = game;
    }
}
