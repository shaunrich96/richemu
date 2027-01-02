using RichEmu.Core;
using RichEmu.Core.Input;

namespace RichEmu.Player;

/// <summary>The remapping screens, used both in a paused game and from the library.</summary>
public sealed class ControlsMenu(MappingStore mappings, PadManager pads, Menu menu, MenuNavigator navigator, TestScript? script, Action<string, string> tell)
{
    private readonly MappingStore _mappings = mappings;
    private readonly PadManager _pads = pads;
    private readonly Menu _menu = menu;
    private readonly TestScript? _script = script;
    private readonly Action<string, string> _tell = tell;
    private RemapSession? _remap;
    private ChordCapture? _chord;
    private TimeSpan _remapEnds, _now;
    private int _editPlayer;
    private bool _editKeyboard;
    private int _editScope = 1; // this game, this system, every system

    public SystemId System { get; set; }
    /// <summary>Null when opened from the library, where changes are for a whole system.</summary>
    public string? GameId { get; init; }

    /// <summary>True while waiting for the new button.</summary>
    public bool Waiting => _remap is not null || _chord is not null;
    public string Prompt { get; private set; } = "";

    /// <summary>How many controllers each console takes.</summary>
    private int Players => System switch
    {
        SystemId.N64 or SystemId.Dreamcast or SystemId.GameCube or SystemId.Xbox or SystemId.Ps3 => 4,
        SystemId.Psp or SystemId.GameBoy or SystemId.GameBoyColor or SystemId.Gba or SystemId.Ds or SystemId.Vita => 1, _ => 2,
     };

    private string EditGuid => _editKeyboard ? MappingStore.Keyboard : _pads.Pads.FirstOrDefault(p => p.Player == _editPlayer)?.Guid ?? "default";
    private MappingKey EditKey => new(EditGuid, _editPlayer, _editScope switch { 0 => MappingScope.ForGame(GameId!), 1 => MappingScope.ForSystem(System), _ => MappingScope.Default });
    private MappingProfile Profile() => _mappings.Resolve(EditGuid, _editPlayer, System, GameId);
    private RawPad? Source() => _editKeyboard ? _pads.Keyboard : _script?.Pad ?? _pads.Pads.FirstOrDefault(p => p.Player == _editPlayer)?.Raw;
    private int NextScope(int step)
    {
        int next = (_editScope + step + 3) % 3;
        return next == 0 && GameId is null ? (next + step + 3) % 3 : next;
    }

    /// <summary>Returns true if a remap is using the input, so the menu shouldn't.</summary>
    public bool Update(IReadOnlyList<RawPad> all, TimeSpan now)
    {
        _now = now;
        if (_chord is not null)
        {
            var held = _chord.Poll(Source() ?? all[0]);
            if (held is null && now < _remapEnds) return true;
            _chord = null;
            navigator.Restart();
            if (held is not null) _mappings.Change(EditKey, s => s with { PauseChord = held }, Profile().Settings);
            _menu.Refresh();
            return true;
        }
        if (_remap is null) return false;
        var result = _remap.Poll(Source() ?? all[0]);
        if (result is null && now < _remapEnds) return true;
        var session = _remap;
        _remap = null;
        navigator.Restart();
        if (result?.Status == CaptureStatus.Conflict) _menu.Open(() => ConflictPage(session, result)); else _menu.Refresh();
        return true;
    }

    public MenuPage Page()
    {
        void Change(Func<PadSettings, PadSettings> change) { _mappings.Change(EditKey, change, Now()); _menu.Refresh(); }
        PadSettings Now() => Profile().Settings;
        static string Percent(float v) => $"{v * 100:0}%";
        static float Step(float v, int d, float min, float max) => MathF.Round(Math.Clamp(v + d * 0.05f, min, max), 2);

        var items = new List<MenuItem>
        {
            new("Player") { Value = () => $"{_editPlayer + 1}", Adjust = d => { _editPlayer = (_editPlayer + d + Players) % Players; if (_editPlayer > 0) _editKeyboard = false; _menu.Refresh(); } },
            new("Device") { Value = () => _editKeyboard ? "Keyboard" : _pads.Pads.FirstOrDefault(p => p.Player == _editPlayer)?.Name ?? "Controller", Adjust = _ => { _editKeyboard = !_editKeyboard; if (_editKeyboard) _editPlayer = 0; _menu.Refresh(); } },
            new("Save changes for") { Value = () => _editScope switch { 0 => "This game", 1 => $"All {ControlNames.Of(System)} games", _ => "Every system" }, Adjust = d => { _editScope = NextScope(d); _menu.Refresh(); } },
        };
        var profile = Profile();
        foreach (var control in profile.Controls.Order())
        {
            bool turbo = Now().Turbo.Contains(control);
            items.Add(new(ControlNames.Of(control, System))
            {
                Value = () => ControlNames.Of(Profile()[control]) + (turbo ? ", turbo" : ""),
                Select = () => BeginRemap(control, add: false),
                Alternate = () => BeginRemap(control, add: true),
                Reset = () => { _mappings.ResetControl(EditKey, control); _menu.Refresh(); },
            });
        }
        items.Add(new("Pause shortcut")
        {
            Value = () => string.Join(" and ", Now().PauseChord.Select(ControlNames.Of)),
            Select = () =>
            {
                if (Source() is not { } source) return;
                (_chord, _remapEnds, Prompt) = (new ChordCapture(source), _now + TimeSpan.FromSeconds(5), "Hold the new pause buttons together");
            },
        });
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
        items.Add(new("Reset all controls for everything") { Select = () => _menu.Open(() => Menus.Confirm(_menu, "Reset all controls?", "Every game, system and player goes back to the original layout.", "Reset", () => { _mappings.ResetAll(); _menu.Back(); })) });
        return new("Controls", items) { ShowInputs = true, Hint = "A Change     X Add another     Y Original     B Back" };
    }

    private MenuPage TurboPage() => new("Turbo buttons", [.. Profile().Controls.Order().Select(control => new MenuItem(ControlNames.Of(control, System))
    {
        Value = () => Profile().Settings.Turbo.Contains(control) ? "On" : "Off",
        Adjust = _ =>
        {
            var turbo = Profile().Settings.Turbo;
            _mappings.Change(EditKey, s => s with { Turbo = turbo.Contains(control) ? [.. turbo.Where(c => c != control)] : [.. turbo, control] }, Profile().Settings);
            _menu.Refresh();
        },
    })]) { Hint = "Held turbo buttons press themselves repeatedly     B Back" };

    private void BeginRemap(EmuControl control, bool add)
    {
        var current = Source();
        if (current is null) { _tell("No controller for this player", "Connect one, or switch the device to Keyboard."); return; }
        Prompt = $"Press a button for {ControlNames.Of(control, System)}";
        _remap = new RemapSession(_mappings, EditKey, System, GameId, control, add, current);
        _remapEnds = _now + TimeSpan.FromSeconds(5);
    }

    private MenuPage ConflictPage(RemapSession session, CaptureResult result)
    {
        string button = ControlNames.Of(result.Input), others = string.Join(" and ", result.UsedBy.Select(c => ControlNames.Of(c, System)));
        void Choose(ConflictChoice choice) { session.Resolve(choice); _menu.Back(); }
        return new($"Your {button} already does {ControlNames.Of(System)} {others}",
        [
            new("Swap them") { Select = () => Choose(ConflictChoice.Swap) },
            new("Use it for both") { Select = () => Choose(ConflictChoice.Both) },
            new("Cancel") { Select = () => Choose(ConflictChoice.Cancel) },
        ]);
    }
}

public static class Menus
{
    public static MenuPage Confirm(Menu menu, string title, string warning, string action, Action confirmed) => new(title,
    [
        new("Cancel") { Select = menu.Back },
        new(action) { Select = confirmed },
    ]) { Hint = warning };
}
