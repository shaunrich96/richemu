using Avalonia.Controls;
using Avalonia.Platform.Storage;
using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Native;

namespace RichEmu.App;

/// <summary>Widescreen, 60 fps and HD textures, in the settings for one game and for all.</summary>
public sealed partial class LibraryWindow
{
    private static readonly (string Name, bool Value)[] OnOff = [("Off, as on the console", false), ("On", true)];

    private PatchCollection? _patchCollection;
    private Task<bool>? _gettingPatches;
    private CancellationTokenSource? _addingPack;
    private Game? _settingsGame; // the game whose settings are on screen

    /// <summary>One download at a time. It is tried again the next time someone asks.</summary>
    private Task<bool> GetPatches()
    {
        if (_gettingPatches is { IsCompleted: false }) return _gettingPatches;
        return _gettingPatches = (_patchCollection ??= new PatchCollection(_paths.Ps2Patches)).UpdateAsync(_closing.Token);
    }

    private IEnumerable<Control> GeneralEnhancements(AppSettings settings, Action<Func<AppSettings, AppSettings>> keep) =>
    [
        Choice("Widescreen in PlayStation 2, GameCube and Dreamcast games", OnOff, settings.Widescreen, v => keep(s => s with { Widescreen = v })),
        Choice("60 fps in PlayStation 2 and GameCube games", OnOff, settings.SixtyFps, v => keep(s => s with { SixtyFps = v })),
        Note("60 fps, and widescreen on the PlayStation 2, only work in games that someone made a patch for. Other GameCube and Dreamcast games show more at the sides when widescreen is on. Each game's own settings say what there is for it, and take HD texture packs."),
    ];

    /// <summary>Fills itself in when the game has been looked at.</summary>
    private Control GameEnhancements(Game game, Func<string, bool, bool?, Func<GameSettings, bool?, GameSettings>, Control> own, AppSettings general, GameSettings current, Action<Func<GameSettings, GameSettings>> change)
    {
        var panel = new StackPanel { Spacing = 14 };
        if (GamePatches.CanWiden(game.System)) _ = Fill();
        if (TexturePacks.Supports(game.System)) panel.Children.Add(TexturePanel(game, current, change));
        return panel;

        async Task Fill()
        {
            var part = new StackPanel { Spacing = 14, Children = { Head("Widescreen and 60 fps"), Note("Looking for patches for this game.") } };
            panel.Children.Add(part);
            bool listed = game.System != SystemId.Ps2 || await GetPatches();
            var found = await Task.Run(() => GamePatches.For(game, _paths, CoreFactory.ResourceFolder));
            part.Children.RemoveAt(1);
            if (!listed)
            {
                part.Children.Add(Note("The list of PlayStation 2 patches could not be downloaded. Open this page again when you are online."));
                return;
            }
            if (found.Packed)
            {
                part.Children.Add(Note("This game is packed. Once you have played it, this page can say which patches there are for it. Until then it follows the settings for all games."));
                return;
            }
            bool anyway = GamePatches.WidensAnyGame(game.System);
            if (found.Widescreen is not null || anyway) part.Children.Add(own("Widescreen", general.Widescreen, current.Widescreen, (s, v) => s with { Widescreen = v }));
            if (found.SixtyFps is not null) part.Children.Add(own("60 fps", general.SixtyFps, current.SixtyFps, (s, v) => s with { SixtyFps = v }));
            List<string> notes = [];
            if (found.Widescreen is null) notes.Add(game.System == SystemId.Dreamcast ? "Some games draw a true wide picture. The others show more at the sides, where things may appear or vanish."
                : anyway ? "Nobody has made a widescreen patch for this game, so it shows more at the sides, where things may appear or vanish." : "There is no widescreen patch for this version of the game.");
            if (GamePatches.CanSmooth(game.System)) notes.Add(found.SixtyFps is null ? "There is no 60 fps patch for this version of the game."
                : found.SixtyFps.Speed > 1 ? "60 fps needs a faster computer, and a few scenes may run at the wrong speed." : "With 60 fps, a few scenes may run at the wrong speed.");
            if (notes.Count > 0) part.Children.Add(Note(string.Join(" ", notes)));
        }
    }

    private Control TexturePanel(Game game, GameSettings current, Action<Func<GameSettings, GameSettings>> change)
    {
        var panel = new StackPanel { Spacing = 14, Children = { Head("HD textures") } };
        if (TexturePacks.FolderFor(game, _paths) is not { } folder)
        {
            panel.Children.Add(Note("This game doesn't say which one it is, so texture packs can't be matched to it."));
            return panel;
        }
        bool has = false;
        try { has = TexturePacks.Has(folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (has) panel.Children.Add(Choice("Texture pack", [("On", true), ("Off", false)], current.HdTextures ?? true, v => change(s => s with { HdTextures = v ? null : false })));
        else panel.Children.Add(Note("A texture pack replaces a game's surfaces with sharper ones. Download one that was made for this game, then add it here as a .zip file or a folder."));
        if (_addingPack is not null) panel.Children.Add(Flat("plain", "Stop adding the pack", () => _addingPack?.Cancel()));
        else
        {
            panel.Children.Add(Flat("plain", "Add a texture pack from a .zip file", () => AddPack(game, folder, zip: true)));
            panel.Children.Add(Flat("plain", "Add a texture pack from a folder", () => AddPack(game, folder, zip: false)));
            if (has) panel.Children.Add(Flat("plain", "Delete this game's texture pack", () => DeletePack(game, folder)));
        }
        return panel;
    }

    private async void AddPack(Game game, string folder, bool zip)
    {
        string? pack = zip
            ? (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = $"Texture pack for {game.Title}", FileTypeFilter = [new("Texture packs") { Patterns = ["*.zip"] }] })).FirstOrDefault()?.TryGetLocalPath()
            : (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"Texture pack for {game.Title}" })).FirstOrDefault()?.TryGetLocalPath();
        if (pack is null || _addingPack is not null) return;
        using var stop = _addingPack = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        string result;
        Again(game);
        try
        {
            var progress = new Progress<int>(n => { if (_addingPack == stop && n % 50 == 1) Say($"Adding textures: {n}"); });
            int added = await Task.Run(() => TexturePacks.Add(game, folder, pack, progress, stop.Token));
            result = added == 0 ? "There are no textures in there." : $"{added} textures added to {game.Title}";
        }
        catch (OperationCanceledException) { result = "Stopped. The textures added so far are kept."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException) { result = "The texture pack could not be added. " + e.Message; }
        _addingPack = null;
        if (_closing.IsCancellationRequested) return;
        SayBriefly(result);
        Again(game);
    }

    private async void DeletePack(Game game, string folder)
    {
        try { await Task.Run(() => TexturePacks.Remove(folder)); SayBriefly("The texture pack was deleted"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SayBriefly("The texture pack could not be deleted. " + e.Message); }
        Again(game);
    }

    /// <summary>Shows the page again if it is still open.</summary>
    private void Again(Game game) { if (_overlay.IsVisible && _settingsGame?.Id == game.Id) ShowGameSettings(game); }
}
