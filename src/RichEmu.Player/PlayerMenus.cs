using System.Buffers.Binary;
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
        new("Controls") { Select = () => _menu.Open(_controls.Page) },
        new("Trophies") { Select = () => _menu.Open(TrophiesPage) },
        new("Display and sound") { Select = () => _menu.Open(DisplayPage) },
        .. RecordItems(),
        new("Restart game") { Select = () => _menu.Open(() => Menus.Confirm(_menu, "Restart the game?", "Anything since your last save is lost.", "Restart", () => { _core.Reset(); _coop?.Jumped(); _achievements?.Reset(); Resume(); })) },
        new("Quit") { Select = () => { RequestQuit(); } },
    ]);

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
        byte[] game;
        try { game = _core.SaveState(); _coop?.Jumped(); }
        catch (EmulationException e) { Show("The state could not be saved", e.Message, null); return; }
        byte[] progress = _achievements?.SaveProgress() ?? [];
        var file = new byte[8 + game.Length + progress.Length];
        "RST1"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), game.Length);
        game.CopyTo(file, 8);
        progress.CopyTo(file, 8 + game.Length);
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
        byte[]? file = _saves.ReadState(_game.Id, slot);
        try
        {
            if (file is null || file.Length < 8 || !file.AsSpan(0, 4).SequenceEqual("RST1"u8)) throw new EmulationException("This save state is damaged.");
            int length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
            if (length < 0 || length > file.Length - 8) throw new EmulationException("This save state is damaged.");
            _core.LoadState(file.AsSpan(8, length));
            _coop?.Jumped();
            _achievements?.LoadProgress(file.AsSpan(8 + length));
            Show($"Loaded slot {slot + 1}", "", null);
            Resume();
        }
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
        void Change(AppSettings settings) { _settings = settings; if (!settings.Save(_request.Paths.Settings)) Show("Your settings could not be saved", "", null); _shownFrame = ulong.MaxValue; ApplyResponse(); if (_audio != null) SDL_SetAudioStreamGain(_audio, settings.Volume / 100f); }
        ScaleMode[] modes = Enum.GetValues<ScaleMode>();
        return new("Display and sound",
        [
            new("Picture size")
            {
                Value = () => _settings.Scale switch { ScaleMode.Fit => "Fit the screen", ScaleMode.WholePixels => "Whole pixels", _ => "Stretch" },
                Adjust = d => Change(_settings with { Scale = modes[((int)_settings.Scale + d + modes.Length) % modes.Length] }),
            },
            new("Look") { Value = () => _settings.Smooth ? "Smooth" : "Sharp", Adjust = _ => Change(_settings with { Smooth = !_settings.Smooth }) },
            new("Volume") { Value = () => $"{_settings.Volume}%", Adjust = d => Change(_settings with { Volume = Math.Clamp(_settings.Volume + d * 5, 0, 100) }) },
            .. _game.System.CanRespondFaster() && _coop is null ? (MenuItem[])[new("Button response")
            {
                Value = () => _settings.RunAhead switch { <= 0 => "Same as the console", 1 => "Faster", _ => "Fastest" },
                Adjust = d => { _response.Restart(); Change(_settings with { RunAhead = Math.Clamp(_settings.RunAhead + d, 0, ResponseLimit.Most) }); },
            }] : [],
        ]) { Hint = "Left and right to change     B Back" };
    }
}
