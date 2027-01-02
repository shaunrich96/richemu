using System.Text.Json;
using System.Text.Json.Serialization;
using RichEmu.Core.Storage;

namespace RichEmu.Core.Input;

/// <summary>Everything on a console's pad that can be mapped. The first values match <see cref="EmuButton"/>.</summary>
public enum EmuControl
{
    Up, Down, Left, Right, A, B, C, X, Y, Z, L, R, Select, Start, Mode,
    CUp, CDown, CLeft, CRight, Cross, Circle, Square, Triangle,
    L2, R2, L3, R3,
    StickUp, StickDown, StickLeft, StickRight,
    RightStickUp, RightStickDown, RightStickLeft, RightStickRight,
}

public sealed record PadSettings
{
    public float LeftDeadZone { get; init; } = 0.15f;
    public float RightDeadZone { get; init; } = 0.15f;
    public float LeftSensitivity { get; init; } = 1f;
    public float RightSensitivity { get; init; } = 1f;
    public bool InvertLeftX { get; init; }
    public bool InvertLeftY { get; init; }
    public bool InvertRightX { get; init; }
    public bool InvertRightY { get; init; }
    public float TriggerThreshold { get; init; } = 0.3f;
    public float RumbleStrength { get; init; } = 1f;
    public IReadOnlyList<EmuControl> Turbo { get; init; } = [];
    /// <summary>Held together for half a second, these open the pause menu.</summary>
    public IReadOnlyList<PadInput> PauseChord { get; init; } = [PadInput.Of(PadButton.Back), PadInput.Of(PadButton.Start)];
}

public readonly record struct MappingScope(string Name)
{
    public static MappingScope Default => new("default");
    public static MappingScope ForSystem(SystemId system) => new("system:" + system);
    public static MappingScope ForGame(string gameId) => new("game:" + gameId);
}

public readonly record struct MappingKey(string PadGuid, int Player, MappingScope Scope)
{
    public override string ToString() => $"{PadGuid}|{Player}|{Scope.Name}";
}

/// <summary>The finished layout for one player after all layers are combined.</summary>
public sealed class MappingProfile(IReadOnlyDictionary<EmuControl, IReadOnlyList<PadInput>> bindings, PadSettings settings)
{
    public PadSettings Settings { get; } = settings;
    public IEnumerable<EmuControl> Controls => bindings.Keys;
    public IReadOnlyList<PadInput> this[EmuControl control] => bindings.TryGetValue(control, out var inputs) ? inputs : [];
}

public static class DefaultLayouts
{
    private static readonly (EmuControl, PadInput[])[] DPad =
    [
        (EmuControl.Up, [PadInput.Of(PadButton.DPadUp)]), (EmuControl.Down, [PadInput.Of(PadButton.DPadDown)]),
        (EmuControl.Left, [PadInput.Of(PadButton.DPadLeft)]), (EmuControl.Right, [PadInput.Of(PadButton.DPadRight)]),
    ];
    private static readonly (EmuControl, PadInput[])[] DPadAndStick =
    [
        (EmuControl.Up, [PadInput.Of(PadButton.DPadUp), PadInput.Of(PadAxis.LeftY, -1)]),
        (EmuControl.Down, [PadInput.Of(PadButton.DPadDown), PadInput.Of(PadAxis.LeftY, 1)]),
        (EmuControl.Left, [PadInput.Of(PadButton.DPadLeft), PadInput.Of(PadAxis.LeftX, -1)]),
        (EmuControl.Right, [PadInput.Of(PadButton.DPadRight), PadInput.Of(PadAxis.LeftX, 1)]),
    ];
    private static readonly (EmuControl, PadInput[])[] Stick =
    [
        (EmuControl.StickUp, [PadInput.Of(PadAxis.LeftY, -1)]), (EmuControl.StickDown, [PadInput.Of(PadAxis.LeftY, 1)]),
        (EmuControl.StickLeft, [PadInput.Of(PadAxis.LeftX, -1)]), (EmuControl.StickRight, [PadInput.Of(PadAxis.LeftX, 1)]),
    ];

    private static readonly (EmuControl, PadInput[])[] BothSticks =
    [
        .. Stick,
        (EmuControl.RightStickUp, [PadInput.Of(PadAxis.RightY, -1)]), (EmuControl.RightStickDown, [PadInput.Of(PadAxis.RightY, 1)]),
        (EmuControl.RightStickLeft, [PadInput.Of(PadAxis.RightX, -1)]), (EmuControl.RightStickRight, [PadInput.Of(PadAxis.RightX, 1)]),
    ];

    private static (EmuControl, PadInput[]) On(EmuControl control, PadButton button) => (control, [PadInput.Of(button)]);
    private static (EmuControl, PadInput[]) On(EmuControl control, PadAxis axis, int direction) => (control, [PadInput.Of(axis, direction)]);

    /// <summary>The same layout for a keyboard, with a key standing in for each pad button.</summary>
    public static IReadOnlyDictionary<EmuControl, IReadOnlyList<PadInput>> Keyboard(SystemId system)
    {
        bool hasStick = system is SystemId.N64 or SystemId.Psp or SystemId.Ps1 or SystemId.Dreamcast or SystemId.GameCube or SystemId.Xbox or SystemId.Vita or SystemId.Ps2 or SystemId.Ps3;
        string? KeyFor(PadInput input) => input.Button switch
        {
            PadButton.South => "X", PadButton.East => "C", PadButton.West => "Z", PadButton.North => "V",
            PadButton.LeftShoulder => "A", PadButton.RightShoulder => "S", PadButton.Back => "Right Shift", PadButton.Start => "Return",
            PadButton.LeftStick => "D", PadButton.RightStick => "F",
            PadButton.DPadUp => hasStick ? "I" : "Up", PadButton.DPadDown => hasStick ? "K" : "Down",
            PadButton.DPadLeft => hasStick ? "J" : "Left", PadButton.DPadRight => hasStick ? "L" : "Right",
            _ => (input.Axis, input.Direction) switch
            {
                (PadAxis.LeftTrigger, _) => "Q", (PadAxis.RightTrigger, _) => "W",
                (PadAxis.LeftY, -1) when hasStick => "Up", (PadAxis.LeftY, 1) when hasStick => "Down",
                (PadAxis.LeftX, -1) when hasStick => "Left", (PadAxis.LeftX, 1) when hasStick => "Right",
                (PadAxis.RightY, -1) => "Keypad 8", (PadAxis.RightY, 1) => "Keypad 2",
                (PadAxis.RightX, -1) => "Keypad 4", (PadAxis.RightX, 1) => "Keypad 6",
                _ => null,
            },
        };
        return For(system).ToDictionary(e => e.Key, e => (IReadOnlyList<PadInput>)[.. e.Value.Select(KeyFor).OfType<string>().Select(PadInput.Key)]);
    }

    public static IReadOnlyDictionary<EmuControl, IReadOnlyList<PadInput>> For(SystemId system)
    {
        (EmuControl, PadInput[])[] layout = system switch
        {
            SystemId.Nes or SystemId.GameBoy or SystemId.GameBoyColor =>
            [
                .. DPadAndStick, On(EmuControl.A, PadButton.South), On(EmuControl.B, PadButton.West),
                On(EmuControl.Select, PadButton.Back), On(EmuControl.Start, PadButton.Start),
            ],
            SystemId.Snes =>
            [
                .. DPadAndStick, On(EmuControl.A, PadButton.East), On(EmuControl.B, PadButton.South),
                On(EmuControl.X, PadButton.North), On(EmuControl.Y, PadButton.West),
                On(EmuControl.L, PadButton.LeftShoulder), On(EmuControl.R, PadButton.RightShoulder),
                On(EmuControl.Select, PadButton.Back), On(EmuControl.Start, PadButton.Start),
            ],
            SystemId.Genesis =>
            [
                .. DPadAndStick, On(EmuControl.A, PadButton.West), On(EmuControl.B, PadButton.South), On(EmuControl.C, PadButton.East),
                On(EmuControl.X, PadButton.LeftShoulder), On(EmuControl.Y, PadButton.North), On(EmuControl.Z, PadButton.RightShoulder),
                On(EmuControl.Mode, PadButton.Back), On(EmuControl.Start, PadButton.Start),
            ],
            SystemId.N64 =>
            [
                .. DPad, .. Stick, On(EmuControl.A, PadButton.South), On(EmuControl.B, PadButton.West),
                On(EmuControl.Z, PadAxis.LeftTrigger, 1), On(EmuControl.L, PadButton.LeftShoulder), On(EmuControl.R, PadButton.RightShoulder),
                On(EmuControl.CUp, PadAxis.RightY, -1), On(EmuControl.CDown, PadAxis.RightY, 1),
                On(EmuControl.CLeft, PadAxis.RightX, -1), On(EmuControl.CRight, PadAxis.RightX, 1),
                On(EmuControl.Start, PadButton.Start),
            ],
            SystemId.Psp =>
            [
                .. DPad, .. Stick, On(EmuControl.Cross, PadButton.South), On(EmuControl.Circle, PadButton.East),
                On(EmuControl.Square, PadButton.West), On(EmuControl.Triangle, PadButton.North),
                On(EmuControl.L, PadButton.LeftShoulder), On(EmuControl.R, PadButton.RightShoulder),
                On(EmuControl.Select, PadButton.Back), On(EmuControl.Start, PadButton.Start),
            ],
            SystemId.Gba =>
            [
                .. DPadAndStick, On(EmuControl.A, PadButton.South), On(EmuControl.B, PadButton.West),
                On(EmuControl.L, PadButton.LeftShoulder), On(EmuControl.R, PadButton.RightShoulder),
                On(EmuControl.Select, PadButton.Back), On(EmuControl.Start, PadButton.Start),
            ],
            SystemId.Ds =>
            [
                .. DPadAndStick, On(EmuControl.A, PadButton.East), On(EmuControl.B, PadButton.South),
                On(EmuControl.X, PadButton.North), On(EmuControl.Y, PadButton.West),
                On(EmuControl.L, PadButton.LeftShoulder), On(EmuControl.R, PadButton.RightShoulder),
                On(EmuControl.Select, PadButton.Back), On(EmuControl.Start, PadButton.Start),
                On(EmuControl.L3, PadButton.LeftStick), On(EmuControl.R3, PadButton.RightStick),
            ],
            SystemId.Ps1 or SystemId.Ps2 or SystemId.Ps3 or SystemId.Vita =>
            [
                .. DPad, .. BothSticks, On(EmuControl.Cross, PadButton.South), On(EmuControl.Circle, PadButton.East),
                On(EmuControl.Square, PadButton.West), On(EmuControl.Triangle, PadButton.North),
                On(EmuControl.L, PadButton.LeftShoulder), On(EmuControl.R, PadButton.RightShoulder),
                On(EmuControl.L2, PadAxis.LeftTrigger, 1), On(EmuControl.R2, PadAxis.RightTrigger, 1),
                On(EmuControl.L3, PadButton.LeftStick), On(EmuControl.R3, PadButton.RightStick),
                On(EmuControl.Select, PadButton.Back), On(EmuControl.Start, PadButton.Start),
            ],
            SystemId.Saturn =>
            [
                .. DPadAndStick, On(EmuControl.A, PadButton.West), On(EmuControl.B, PadButton.South), On(EmuControl.C, PadButton.East),
                On(EmuControl.X, PadButton.LeftShoulder), On(EmuControl.Y, PadButton.North), On(EmuControl.Z, PadButton.RightShoulder),
                On(EmuControl.L, PadAxis.LeftTrigger, 1), On(EmuControl.R, PadAxis.RightTrigger, 1),
                On(EmuControl.Start, PadButton.Start),
            ],
            SystemId.Dreamcast =>
            [
                .. DPad, .. Stick, On(EmuControl.A, PadButton.South), On(EmuControl.B, PadButton.East),
                On(EmuControl.X, PadButton.West), On(EmuControl.Y, PadButton.North),
                On(EmuControl.L, PadAxis.LeftTrigger, 1), On(EmuControl.R, PadAxis.RightTrigger, 1),
                On(EmuControl.Start, PadButton.Start),
            ],
            SystemId.GameCube =>
            [
                .. DPad, .. BothSticks, On(EmuControl.A, PadButton.South), On(EmuControl.B, PadButton.West),
                On(EmuControl.X, PadButton.East), On(EmuControl.Y, PadButton.North), On(EmuControl.Z, PadButton.RightShoulder),
                On(EmuControl.L, PadAxis.LeftTrigger, 1), On(EmuControl.R, PadAxis.RightTrigger, 1),
                On(EmuControl.Start, PadButton.Start),
            ],
            SystemId.Xbox =>
            [
                .. DPad, .. BothSticks, On(EmuControl.A, PadButton.South), On(EmuControl.B, PadButton.East),
                On(EmuControl.X, PadButton.West), On(EmuControl.Y, PadButton.North),
                On(EmuControl.L, PadAxis.LeftTrigger, 1), On(EmuControl.R, PadAxis.RightTrigger, 1),
                On(EmuControl.L2, PadButton.LeftShoulder), On(EmuControl.R2, PadButton.RightShoulder),
                On(EmuControl.L3, PadButton.LeftStick), On(EmuControl.R3, PadButton.RightStick),
                On(EmuControl.Select, PadButton.Back), On(EmuControl.Start, PadButton.Start),
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(system)),
        };
        return layout.ToDictionary(e => e.Item1, e => (IReadOnlyList<PadInput>)e.Item2);
    }
}

/// <summary>Saved control changes. Each layer holds only what differs from the layer below it.</summary>
public sealed class MappingStore
{
    private sealed class Layer
    {
        public Dictionary<EmuControl, List<PadInput>> Bindings { get; set; } = [];
        /// <summary>Only the settings changed in this layer, by property name.</summary>
        public Dictionary<string, JsonElement> Settings { get; set; } = [];
    }

    /// <summary>Stands in for a controller's id when the input is the keyboard.</summary>
    public const string Keyboard = "keyboard";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string _path;
    private Dictionary<string, Layer> _layers = [];

    /// <summary>Raised after any change, so a running game can pick it up at once.</summary>
    public event Action? Changed;

    public MappingStore(string path)
    {
        _path = path;
        if (!File.Exists(path)) return;
        try
        {
            _layers = JsonSerializer.Deserialize<Dictionary<string, Layer>>(File.ReadAllText(path), Json) ?? [];
            foreach (var layer in _layers.Values) Apply(new PadSettings(), layer);
        }
        catch (JsonException)
        {
            _layers = [];
            File.Move(path, path + ".damaged", overwrite: true);
        }
    }

    public MappingProfile Resolve(string padGuid, int player, SystemId system, string? gameId)
    {
        var bindings = new Dictionary<EmuControl, IReadOnlyList<PadInput>>(
            padGuid == Keyboard ? DefaultLayouts.Keyboard(system) : DefaultLayouts.For(system));
        var settings = BaseSettings(padGuid);
        foreach (var scope in Scopes(system, gameId))
        {
            if (!_layers.TryGetValue(new MappingKey(padGuid, player, scope).ToString(), out var layer)) continue;
            foreach (var (control, inputs) in layer.Bindings) if (bindings.ContainsKey(control)) bindings[control] = inputs;
            settings = Apply(settings, layer);
        }
        return new MappingProfile(bindings, settings);
    }

    public void SetBinding(MappingKey key, EmuControl control, IReadOnlyList<PadInput> inputs)
    {
        LayerFor(key).Bindings[control] = [.. inputs.Distinct()];
        Save();
    }

    /// <param name="current">The settings in effect now, with every layer applied. What the change alters is stored in this layer,
    /// even when that is the original value, so a game can undo what its system sets.</param>
    public void Change(MappingKey key, Func<PadSettings, PadSettings> change, PadSettings? current = null)
    {
        var layer = LayerFor(key);
        var before = current ?? Apply(BaseSettings(key.PadGuid), layer);
        var after = change(before);
        if (after.PauseChord.Count == 0) throw new ArgumentException("The pause shortcut can't be empty.");
        var (old, updated) = (ToElements(before), ToElements(after));
        foreach (var (name, value) in updated)
            if (value.GetRawText() != old[name].GetRawText()) layer.Settings[name] = value;
        Save();
    }

    public void ResetControl(MappingKey key, EmuControl control)
    {
        LayerFor(key).Bindings.Remove(control);
        Save();
    }

    public void ResetScope(MappingKey key)
    {
        _layers.Remove(key.ToString());
        Save();
    }

    public void ResetAll()
    {
        _layers.Clear();
        Save();
    }

    private static PadSettings BaseSettings(string padGuid) =>
        padGuid == Keyboard ? new PadSettings { PauseChord = [PadInput.Key("Escape")] } : new PadSettings();

    private static IEnumerable<MappingScope> Scopes(SystemId system, string? gameId)
    {
        yield return MappingScope.Default;
        yield return MappingScope.ForSystem(system);
        if (gameId is not null) yield return MappingScope.ForGame(gameId);
    }

    private Layer LayerFor(MappingKey key)
    {
        if (!_layers.TryGetValue(key.ToString(), out var layer)) _layers[key.ToString()] = layer = new Layer();
        return layer;
    }

    private static Dictionary<string, JsonElement> ToElements(PadSettings settings) =>
        JsonSerializer.SerializeToElement(settings, Json).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    private static PadSettings Apply(PadSettings settings, Layer layer)
    {
        if (layer.Settings.Count == 0) return settings;
        var merged = ToElements(settings);
        foreach (var (name, value) in layer.Settings) if (merged.ContainsKey(name)) merged[name] = value;
        return JsonSerializer.SerializeToElement(merged, Json).Deserialize<PadSettings>(Json)!;
    }

    private void Save()
    {
        AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(_layers, Json));
        Changed?.Invoke();
    }
}
