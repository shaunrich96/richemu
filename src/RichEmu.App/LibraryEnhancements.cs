using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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
    private TexturePackFinder? _packs;
    private TexturePackFinder Packs => _packs ??= new TexturePackFinder(_paths);
    private CancellationTokenSource? _addingPack;
    private bool _gettingTextures;
    private Task _textureWork = Task.CompletedTask;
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
        Choice("HD textures in PlayStation 2, GameCube, Dreamcast, PSP and PS Vita games", OnOff, settings.HdTextures, v => { keep(s => s with { HdTextures = v }); HdTexturesChanged(v); }),
        Note("With HD textures on, RichEMU looks on GitHub for a texture pack for each of these games and installs what it finds from its author's page. Packs can be large; it leaves 20 GB of your disk free and skips packs over 8 GB. PSP and Dreamcast games without a pack get their textures sharpened on your computer."),
        Note("60 fps, and widescreen on the PlayStation 2, only work in games that someone made a patch for. Other GameCube and Dreamcast games show more at the sides when widescreen is on. Each game's own settings say what there is for it."),
    ];

    /// <summary>Fills itself in when the game has been looked at.</summary>
    private Control GameEnhancements(Game game, Func<string, bool, bool?, Func<GameSettings, bool?, GameSettings>, Control> own, AppSettings general, GameSettings current, Action<Func<GameSettings, GameSettings>> change)
    {
        var panel = new StackPanel { Spacing = 14 };
        if (GamePatches.CanWiden(game.System)) _ = Fill();
        if (TexturePacks.Supports(game.System)) panel.Children.Add(TexturePanel(game, own, general, current, change));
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

    private Control TexturePanel(Game game, Func<string, bool, bool?, Func<GameSettings, bool?, GameSettings>, Control> own, AppSettings general, GameSettings current, Action<Func<GameSettings, GameSettings>> change)
    {
        var panel = new StackPanel { Spacing = 14, Children = { Head("HD textures") } };
        if (TexturePacks.FolderFor(game, _paths) is not { } folder)
        {
            panel.Children.Add(Note("This game doesn't say which one it is, so texture packs can't be matched to it."));
            return panel;
        }
        bool has = false;
        try { has = TexturePacks.Has(folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        panel.Children.Add(own("HD textures", general.HdTextures, current.HdTextures, (s, v) =>
        {
            bool on = v ?? general.HdTextures;
            Dispatcher.UIThread.Post(() => { if (on) _ = GetTexturesAsync(game); else _addingPack?.Cancel(); }); // once the choice is saved
            return s with { HdTextures = v };
        }));
        var source = Packs.Source(game);
        bool sharpens = game.System is SystemId.Psp or SystemId.Dreamcast;
        panel.Children.Add(Note(has ? source is { Page: { } page } ? $"Texture pack by {source.Author}, from {page}" : "This game has the texture pack that you added."
            : source is not null ? "RichEMU found no texture pack for this game and will look again in two weeks." + (sharpens ? " Its own textures are sharpened instead." : " You can add one yourself.")
            : "When this is on, RichEMU looks for a texture pack made for this game and installs it by itself."));
        if (_addingPack is not null) panel.Children.Add(Flat("plain", "Stop getting textures", () => _addingPack?.Cancel()));
        else
        {
            panel.Children.Add(Flat("plain", "Add a texture pack from a .zip or .7z file", () => AddPack(game, folder, zip: true)));
            panel.Children.Add(Flat("plain", "Add a texture pack from a folder", () => AddPack(game, folder, zip: false)));
            if (has) panel.Children.Add(Flat("plain", "Delete this game's texture pack", () => DeletePack(game, folder)));
        }
        return panel;
    }

    private async void AddPack(Game game, string folder, bool zip)
    {
        string? pack = zip
            ? (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = $"Texture pack for {game.Title}", FileTypeFilter = [new("Texture packs") { Patterns = ["*.zip", "*.7z"] }] })).FirstOrDefault()?.TryGetLocalPath()
            : (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"Texture pack for {game.Title}" })).FirstOrDefault()?.TryGetLocalPath();
        if (pack is null || _addingPack is not null) return;
        using var stop = _addingPack = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        string result;
        Again(game);
        try
        {
            var progress = new Progress<int>(n => { if (_addingPack == stop && n % 50 == 1) Say($"Adding textures: {n}"); });
            int added = await Task.Run(() => TexturePacks.Add(game, folder, pack, progress, stop.Token));
            if (added > 0)
            {
                Packs.Forget(game);
                new GameSettingsStore(_paths.GameSettings).Change(game.Id, s => s with { HdTextures = true });
            }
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
        try
        {
            await Task.Run(() => TexturePacks.Remove(folder));
            Packs.Forget(game);
            new GameSettingsStore(_paths.GameSettings).Change(game.Id, s => s with { HdTextures = false }); // or it would be downloaded again
            SayBriefly("The texture pack was deleted, and HD textures are off for this game");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SayBriefly("The texture pack could not be deleted. " + e.Message); }
        Again(game);
    }

    private void HdTexturesChanged(bool on)
    {
        if (on) _ = GetTexturesAsync();
        else if (_gettingTextures) _addingPack?.Cancel();
    }

    /// <summary>Finds and installs the packs of one game, or of all games that want them and have none. Does nothing if it is already at work.</summary>
    private async Task GetTexturesAsync(Game? only = null)
    {
        if (only is not null && _gettingTextures)
        {
            // The game that was asked for goes first; the others continue after it.
            _addingPack?.Cancel();
            await _textureWork;
        }
        if (_addingPack is not null || _closing.IsCancellationRequested) return;
        await (_textureWork = FetchTexturesAsync(only));
        if (only is not null && AppSettings.Load(_paths.Settings).HdTextures) _ = GetTexturesAsync();
    }

    private async Task FetchTexturesAsync(Game? only)
    {
        var store = new GameSettingsStore(_paths.GameSettings);
        bool Wants(Game g) => TexturePacks.Supports(g.System) && (store.Load(g.Id).HdTextures ?? AppSettings.Load(_paths.Settings).HdTextures);
        using var stop = _addingPack = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _gettingTextures = true;
        string? result = null;
        int added = 0;
        try
        {
            var games = only is null ? await Task.Run(() => _all.Where(g => Wants(g) && Packs.ShouldLook(g)).ToList(), stop.Token) : Packs.ShouldLook(only) ? [only] : [];
            for (int i = 0; i < games.Count; i++)
            {
                var game = games[i];
                if (!Wants(game)) continue; // changed meanwhile
                Say($"Looking for HD textures: {game.Title}");
                Again(game);
                var progress = new Progress<int>(n => { if (_addingPack == stop) Say($"Downloading HD textures for {game.Title}: {n} MB"); });
                // One game was asked for by name. For a whole library nobody has looked at the sizes.
                var found = await Packs.GetAsync(game, only is null ? 8L << 30 : long.MaxValue, only is null ? 20L << 30 : 2L << 30, progress, stop.Token);
                if (found == PackSearch.Added) added++;
                if (found == PackSearch.Busy && only is null)
                {
                    Say(null);
                    var wait = Packs.Free - DateTime.UtcNow + TimeSpan.FromSeconds(2);
                    await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromMinutes(1), stop.Token);
                    i--; // the same game again
                    continue;
                }
                result = found switch
                {
                    PackSearch.Added => $"HD textures added to {game.Title}",
                    PackSearch.None => $"Nobody has put HD textures for {game.Title} on GitHub yet",
                    PackSearch.TooLarge => $"The HD textures for {game.Title} are too large for the free space on your disk",
                    PackSearch.Offline => "HD textures could not be downloaded. Check your internet connection.",
                    PackSearch.Busy => "GitHub wants a break. Turn HD textures on again in a few minutes.",
                    _ => $"The HD textures for {game.Title} could not be installed",
                };
                if (found == PackSearch.Offline) break;
            }
            if (only is null && added != 1 && games.Count > 0 && !(result ?? "").StartsWith("HD textures could not")) result = added == 0 ? null : $"HD textures added to {added} games";
        }
        catch (OperationCanceledException) { result = "Stopped getting HD textures"; }
        finally { _addingPack = null; _gettingTextures = false; }
        if (_closing.IsCancellationRequested) return;
        if (result is null) Say(null); else SayBriefly(result);
        if (_settingsGame is { } open) Again(open);
    }

    /// <summary>Shows the page again if it is still open.</summary>
    private void Again(Game game) { if (_overlay.IsVisible && _settingsGame?.Id == game.Id) ShowGameSettings(game); }
}
