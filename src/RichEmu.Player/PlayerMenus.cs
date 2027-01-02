using RichEmu.Core;
using RichEmu.Core.Input;
using RichEmu.Core.Storage;
using static SDL.SDL3;

namespace RichEmu.Player;

public sealed unsafe partial class PlayerHost
{
    private readonly Dictionary<(string Guid, int Player), MappingProfile> _profiles = [];

    private MappingProfile Profile(string guid, int player)
    {
        if (!_profiles.TryGetValue((guid, player), out var profile))
            _profiles[(guid, player)] = profile = _mappings.Resolve(guid, player, _game.System, _game.Id);
        return profile;
    }

    private string PadGuid(int player) => _pads.Pads.FirstOrDefault(p => p.Player == player)?.Guid ?? "default";

    private IReadOnlyList<RawPad> AllPads() => [.. _pads.Pads.Select(p => p.Raw), _pads.Keyboard, .. _script is null ? [] : new[] { _script.Pad }];

    private void Pause()
    {
        if (_audio != null) SDL_ClearAudioStream(_audio);
        _autoSaver.Flush();
        _pads.Rumble(0, 0, 0, 0);
        _touch.Release();
        _touchPad?.Release();
        _menuTouch.Release();
        _navigator.Restart();
        _menu.Open(MainPage);
    }

    private void Resume()
    {
        _unplugged = null;
        _menu.Close();
        _padInput.Resume();
        _keyInput.Resume();
        ResumeTiming();
    }

    private void UpdateMenu(TimeSpan now)
    {
        _achievements?.Idle();
        if (_controls.Update(AllPads(), now)) return;
        foreach (var command in _navigator.Update(AllPads(), now))
        {
            _menu.Handle(command);
            if (_menu.IsOpen && !_controls.Waiting) continue;
            if (!_menu.IsOpen) Resume();
            break;
        }
    }

    private MenuPage MainPage() => _coop is { IsHost: false } ? VisitorPage() : new("Paused",
    [
        new("Resume") { Select = Resume },
        .. _game.System.HasStates() ? (MenuItem[])[
            new("Save state") { Select = () => _menu.Open(() => SlotsPage(saving: true)) },
            new("Load state") { Select = () => _menu.Open(() => SlotsPage(saving: false)) }] : [],
        .. _tray.CanChange ? (MenuItem[])[new("Change disc") { Value = () => $"Disc {_tray.Current.Number}", Select = () => _menu.Open(DiscsPage) }] : [],
        new("Controls") { Select = () => _menu.Open(_controls.Page) },
        new("Trophies") { Select = () => _menu.Open(TrophiesPage) },
        new("Display and sound") { Select = () => _menu.Open(DisplayPage) },
        .. RecordItems(),
        new("Restart game") { Select = () => _menu.Open(() => Menus.Confirm(_menu, "Restart the game?", "Anything since your last save is lost.", "Restart", () => { _core.Reset(); _coop?.Jumped(); _achievements?.Reset(); Resume(); })) },
        new("Quit") { Select = () => { RequestQuit(); } },
    ]);

    private MenuPage DiscsPage() => new("Change disc", [.. _tray.Discs.Select(disc => new MenuItem($"Disc {disc.Number}")
    {
        Value = () => disc == _tray.Current ? "In the console" : "",
        Enabled = disc != _tray.Current,
        Select = () =>
        {
            try { _tray.Insert(disc); }
            catch (OperationCanceledException) { return; } // the player didn't want to wait for it to unpack
            catch (EmulationException e) { Show($"Disc {disc.Number} could not be put in", e.Message, null); return; }
            Show($"Disc {disc.Number} is in the console", "", null);
            Resume();
        },
    })]) { Hint = "Change it when the game asks for another disc" };

    private MenuPage SlotsPage(bool saving)
    {
        var states = _saves.States(_game.Id);
        return new(saving ? "Save state" : "Load state", [.. Enumerable.Range(0, SaveStore.Slots).Select(slot =>
        {
            var state = states[slot];
            return new MenuItem($"Slot {slot + 1}")
            {
                Detail = state is null ? "Empty" : state.Saved.ToString("d MMM yyyy, HH:mm"),
                PicturePath = state?.PicturePath,
                Enabled = saving || state is not null,
                Select = () => { if (saving) SaveState(slot); else LoadState(slot); },
            };
        })]);
    }

    private void SaveState(int slot)
    {
        byte[] file;
        try { file = _tray.SaveState(_achievements?.SaveProgress() ?? []); _coop?.Jumped(); }
        catch (EmulationException e) { Show("The state could not be saved", e.Message, null); return; }
        var video = _core.Video;
        string title = $"Saved to slot {slot + 1}";
        try { _saves.WriteState(_game.Id, slot, file, Overlay.Png(video.Pixels, video.Width, video.Height, video.Aspect, 320)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Show("The state could not be saved", e.Message, null); return; }
        if (_saves.States(_game.Id)[slot] is { } state) _overlay.ForgetPicture(state.PicturePath);
        Show(title, "", null);
        Resume();
    }

    private void LoadState(int slot)
    {
        try
        {
            byte[] progress = _tray.LoadState(_saves.ReadState(_game.Id, slot));
            _coop?.Jumped();
            _achievements?.LoadProgress(progress);
            Show($"Loaded slot {slot + 1}", "", null);
            Resume();
        }
        catch (OperationCanceledException) { } // the state's disc was not unpacked
        catch (EmulationException e) { Show("Could not load this state", e.Message, null); }
    }

    private MenuPage TrophiesPage()
    {
        if (_achievementsProblem is not null || _achievements is not { GameLoaded: true })
            return new("Trophies", [new("Back") { Select = _menu.Back }]) { Hint = _achievementsProblem ?? "Still connecting to RetroAchievements." };
        var trophies = _achievements.Trophies();
        if (trophies.Count == 0) return new("Trophies", [new("Back") { Select = _menu.Back }]) { Hint = "This game has no trophies yet." };
        return new($"Trophies: {trophies.Count(t => t.Unlocked)} of {trophies.Count}", [.. trophies.Select(t => new MenuItem(t.Title)
        {
            Detail = t.Description, Dim = !t.Unlocked, PicturePath = Badge(t.PictureUrl),
            Value = () => t.Unlocked ? "Earned" : t.Progress.Length > 0 ? t.Progress : $"{t.Points} points",
        })]) { Hint = "B Back" };
    }

    private MenuPage DisplayPage()
    {
        var own = _ownSettings.Load(_game.Id);
        void Apply(bool saved)
        {
            if (!saved) Show("Your settings could not be saved", "", null);
            _settings = AppSettings.Load(_request.Paths.Settings).For(_game.System, _ownSettings.Load(_game.Id));
            _shownFrame = ulong.MaxValue;
            ApplyResponse();
            if (_audio != null) SDL_SetAudioStreamGain(_audio, _settings.Volume / 100f);
            _menu.Refresh();
        }
        void ChangeAll(Func<AppSettings, AppSettings> change) => Apply(change(AppSettings.Load(_request.Paths.Settings)).Save(_request.Paths.Settings));
        void ChangeOwn(Func<GameSettings, GameSettings> change) => Apply(_ownSettings.Change(_game.Id, change));
        void Scale(ScaleMode v) { if (own.HasPicture) ChangeOwn(s => s with { Scale = v }); else ChangeAll(s => s with { Scale = v }); }
        void Smooth(bool v) { if (own.HasPicture) ChangeOwn(s => s with { Smooth = v }); else ChangeAll(s => s with { Smooth = v }); }
        void Filter(ScreenFilter v) { if (own.HasPicture) ChangeOwn(s => s with { Filter = v }); else ChangeAll(s => s with { Filter = v }); }
        static T Next<T>(T now, int step) where T : struct, Enum { var all = Enum.GetValues<T>(); return all[(Array.IndexOf(all, now) + step + all.Length) % all.Length]; }

        bool television = _game.System.UsedTelevision();
        return new("Display and sound",
        [
            new("Picture settings for")
            {
                Value = () => own.HasPicture ? "This game only" : "All games",
                Adjust = _ =>
                {
                    if (own.HasPicture) { _setAside = own; ChangeOwn(s => s.WithPicture(new())); }
                    // Starts from what was last chosen for this game, or else from what is on screen now.
                    else ChangeOwn(s => s.WithPicture(_setAside ?? new() { Scale = _settings.Scale, Smooth = _settings.Smooth, Filter = television ? _settings.Filter : null }));
                },
            },
            new("Picture size")
            {
                Value = () => _settings.Scale switch { ScaleMode.Fit => "Fit the screen", ScaleMode.WholePixels => "Whole pixels", _ => "Stretch" },
                Adjust = d => Scale(Next(_settings.Scale, d)),
            },
            .. television ? (MenuItem[])[new("TV filter")
            {
                Value = () => _settings.Filter switch { ScreenFilter.Scanlines => "Scanlines", ScreenFilter.Crt => "CRT television", ScreenFilter.CurvedCrt => "Curved CRT television", _ => "Off" },
                Adjust = d => Filter(Next(_settings.Filter, d)),
            }] : [],
            // A CRT has a softness of its own, so there this makes no difference.
            new("Look") { Enabled = !television || _settings.Filter < ScreenFilter.Crt, Value = () => _settings.Smooth ? "Smooth" : "Sharp", Adjust = _ => Smooth(!_settings.Smooth) },
            .. TouchControls ? (MenuItem[])[new("Buttons on the screen")
            {
                Value = () => _settings.TouchButtons == 0 ? "Hidden" : $"{_settings.TouchButtons}%",
                Adjust = d => ChangeAll(s => s with { TouchButtons = Math.Clamp(s.TouchButtons + d * 10, 0, 100) }),
            }] : [],
            new("Volume") { Value = () => $"{_settings.Volume}%", Adjust = d => ChangeAll(s => s with { Volume = Math.Clamp(s.Volume + d * 5, 0, 100) }) },
            .. _game.System.CanRespondFaster() && _coop is null ? (MenuItem[])[new("Button response")
            {
                Value = () => _settings.RunAhead switch { <= 0 => "Same as the console", 1 => "Faster", _ => "Fastest" },
                Adjust = d => { _response.Restart(); ChangeAll(s => s with { RunAhead = Math.Clamp(s.RunAhead + d, 0, ResponseLimit.Most) }); },
            }] : [],
        ]) { Hint = "Left and right to change     B Back" };
    }

    /// <summary>This game's own picture settings, kept while the player tries the general ones.</summary>
    private GameSettings? _setAside;
}
