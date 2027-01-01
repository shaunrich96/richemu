using System.Buffers.Binary;
using RichEmu.Core;
using RichEmu.Core.Input;
using RichEmu.Core.Storage;
using static SDL.SDL3;

namespace RichEmu.Player;

public sealed unsafe partial class PlayerHost
{
    private readonly Dictionary<(string Guid, int Player), MappingProfile> _profiles = [];
    private RemapSession? _remap;
    private EmuControl _remapControl;
    private TimeSpan _remapEnds;
    private int _editPlayer;
    private bool _editKeyboard;
    private int _editScope = 1; // this game, this system, every system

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
        _navigator.Restart();
        _menu.Open(MainPage);
    }

    private void Resume()
    {
        _pausedByUnplug = false;
        _menu.Close();
        ResumeTiming();
    }

    private void UpdateMenu(TimeSpan now)
    {
        _achievements?.Idle();
        if (_remap is not null)
        {
            var pads = AllPads();
            var source = _editKeyboard ? _pads.Keyboard : _script?.Pad ?? _pads.Pads.FirstOrDefault(p => p.Player == _editPlayer)?.Raw ?? pads[0];
            var result = _remap.Poll(source);
            if (result is null && now < _remapEnds) return;
            var session = _remap;
            _remap = null;
            _navigator.Restart();
            if (result?.Status == CaptureStatus.Conflict) _menu.Open(() => ConflictPage(session, result)); else _menu.Refresh();
            return;
        }
        foreach (var command in _navigator.Update(AllPads(), now))
        {
            _menu.Handle(command);
            if (_menu.IsOpen && _remap is null) continue;
            if (!_menu.IsOpen) Resume();
            break;
        }
    }

    private MenuPage MainPage() => new("Paused",
    [
        new("Resume") { Select = Resume },
        new("Save state") { Select = () => _menu.Open(() => SlotsPage(saving: true)) },
        new("Load state") { Select = () => _menu.Open(() => SlotsPage(saving: false)) },
        new("Controls") { Select = () => _menu.Open(ControlsPage) },
        new("Trophies") { Select = () => _menu.Open(TrophiesPage) },
        new("Display and sound") { Select = () => _menu.Open(DisplayPage) },
        new("Restart game") { Select = () => _menu.Open(() => ConfirmPage("Restart the game?", "Anything since your last save is lost.", "Restart", () => { _core.Reset(); _achievements?.Reset(); Resume(); })) },
        new("Quit") { Select = () => { _menu.Close(); _quit = true; } },
    ]);

    private MenuPage ConfirmPage(string title, string warning, string action, Action confirmed) => new(title,
    [
        new("Cancel") { Select = _menu.Back },
        new(action) { Select = confirmed },
    ]) { Hint = warning };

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
        byte[] game = _core.SaveState(), progress = _achievements?.SaveProgress() ?? [];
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
        void Change(AppSettings settings) { _settings = settings; settings.Save(_request.Paths.Settings); _shownFrame = ulong.MaxValue; if (_audio != null) SDL_SetAudioStreamGain(_audio, settings.Volume / 100f); }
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
        ]) { Hint = "Left and right to change     B Back" };
    }

    private string EditGuid => _editKeyboard ? MappingStore.Keyboard : PadGuid(_editPlayer);
    private MappingKey EditKey => new(EditGuid, _editPlayer, _editScope switch { 0 => MappingScope.ForGame(_game.Id), 1 => MappingScope.ForSystem(_game.System), _ => MappingScope.Default });

    private MenuPage ControlsPage()
    {
        void Change(Func<PadSettings, PadSettings> change) { _mappings.Change(EditKey, change); _menu.Refresh(); }
        PadSettings Now() => Profile(EditGuid, _editPlayer).Settings;
        static string Percent(float v) => $"{v * 100:0}%";
        static float Step(float v, int d, float min, float max) => MathF.Round(Math.Clamp(v + d * 0.05f, min, max), 2);

        var items = new List<MenuItem>
        {
            new("Player") { Value = () => $"{_editPlayer + 1}", Adjust = d => { _editPlayer = (_editPlayer + d + 4) % 4; _menu.Refresh(); } },
            new("Device") { Value = () => _editKeyboard ? "Keyboard" : _pads.Pads.FirstOrDefault(p => p.Player == _editPlayer)?.Name ?? "Controller", Adjust = _ => { _editKeyboard = !_editKeyboard; _menu.Refresh(); } },
            new("Save changes for") { Value = () => _editScope switch { 0 => "This game", 1 => $"All {ControlNames.Of(_game.System)} games", _ => "Every system" }, Adjust = d => { _editScope = (_editScope + d + 3) % 3; _menu.Refresh(); } },
        };
        var profile = Profile(EditGuid, _editPlayer);
        foreach (var control in profile.Controls.Order())
        {
            bool turbo = Now().Turbo.Contains(control);
            items.Add(new(ControlNames.Of(control))
            {
                Value = () => ControlNames.Of(Profile(EditGuid, _editPlayer)[control]) + (turbo ? ", turbo" : ""),
                Select = () => BeginRemap(control, add: false),
                Alternate = () => BeginRemap(control, add: true),
            });
        }
        items.Add(new("Turbo buttons") { Select = () => _menu.Open(TurboPage) });
        if (!_editKeyboard)
        {
            items.AddRange(
            [
                new("Left stick dead zone") { Value = () => Percent(Now().LeftDeadZone), Adjust = d => Change(s => s with { LeftDeadZone = Step(Now().LeftDeadZone, d, 0, 0.9f) }) },
                new("Right stick dead zone") { Value = () => Percent(Now().RightDeadZone), Adjust = d => Change(s => s with { RightDeadZone = Step(Now().RightDeadZone, d, 0, 0.9f) }) },
                new("Left stick sensitivity") { Value = () => Percent(Now().LeftSensitivity), Adjust = d => Change(s => s with { LeftSensitivity = Step(Now().LeftSensitivity, d, 0.25f, 2) }) },
                new("Right stick sensitivity") { Value = () => Percent(Now().RightSensitivity), Adjust = d => Change(s => s with { RightSensitivity = Step(Now().RightSensitivity, d, 0.25f, 2) }) },
                new("Flip left stick up and down") { Value = () => Now().InvertLeftY ? "On" : "Off", Adjust = _ => Change(s => s with { InvertLeftY = !Now().InvertLeftY }) },
                new("Flip right stick up and down") { Value = () => Now().InvertRightY ? "On" : "Off", Adjust = _ => Change(s => s with { InvertRightY = !Now().InvertRightY }) },
                new("Flip left stick left and right") { Value = () => Now().InvertLeftX ? "On" : "Off", Adjust = _ => Change(s => s with { InvertLeftX = !Now().InvertLeftX }) },
                new("Flip right stick left and right") { Value = () => Now().InvertRightX ? "On" : "Off", Adjust = _ => Change(s => s with { InvertRightX = !Now().InvertRightX }) },
                new("Trigger press point") { Value = () => Percent(Now().TriggerThreshold), Adjust = d => Change(s => s with { TriggerThreshold = Step(Now().TriggerThreshold, d, 0.05f, 0.95f) }) },
                new("Rumble") { Value = () => Percent(Now().RumbleStrength), Adjust = d => Change(s => s with { RumbleStrength = Step(Now().RumbleStrength, d, 0, 1) }) },
            ]);
        }
        items.Add(new("Reset these controls") { Select = () => { _mappings.ResetScope(EditKey); _menu.Refresh(); } });
        items.Add(new("Reset all controls for everything") { Select = () => _menu.Open(() => ConfirmPage("Reset all controls?", "Every game, system and player goes back to the original layout.", "Reset", () => { _mappings.ResetAll(); _menu.Back(); })) });
        return new("Controls", items) { ShowInputs = true, Hint = "A Change     X Add another button     B Back" };
    }

    private MenuPage TurboPage() => new("Turbo buttons", [.. Profile(EditGuid, _editPlayer).Controls.Order().Select(control => new MenuItem(ControlNames.Of(control))
    {
        Value = () => Profile(EditGuid, _editPlayer).Settings.Turbo.Contains(control) ? "On" : "Off",
        Adjust = _ =>
        {
            var turbo = Profile(EditGuid, _editPlayer).Settings.Turbo;
            _mappings.Change(EditKey, s => s with { Turbo = turbo.Contains(control) ? [.. turbo.Where(c => c != control)] : [.. turbo, control] });
            _menu.Refresh();
        },
    })]) { Hint = "Held turbo buttons press themselves repeatedly     B Back" };

    private void BeginRemap(EmuControl control, bool add)
    {
        var current = _editKeyboard ? _pads.Keyboard : _script?.Pad ?? _pads.Pads.FirstOrDefault(p => p.Player == _editPlayer)?.Raw;
        if (current is null) { Show("No controller for this player", "Connect one, or switch the device to Keyboard.", null); return; }
        _remapControl = control;
        _remap = new RemapSession(_mappings, EditKey, _game.System, _game.Id, control, add, current);
        _remapEnds = _clock.Elapsed + TimeSpan.FromSeconds(5);
    }

    private MenuPage ConflictPage(RemapSession session, CaptureResult result)
    {
        string button = ControlNames.Of(result.Input), others = string.Join(" and ", result.UsedBy.Select(ControlNames.Of));
        void Choose(ConflictChoice choice) { session.Resolve(choice); _menu.Back(); }
        return new($"{button} is already used for {others}",
        [
            new("Swap them") { Select = () => Choose(ConflictChoice.Swap) },
            new("Use it for both") { Select = () => Choose(ConflictChoice.Both) },
            new("Cancel") { Select = () => Choose(ConflictChoice.Cancel) },
        ]);
    }
}
