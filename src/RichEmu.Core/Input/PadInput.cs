using System.Text.Json;
using System.Text.Json.Serialization;

namespace RichEmu.Core.Input;

/// <summary>Buttons by position, in SDL's gamepad order. On the 8BitDo Ultimate 2C: South = A, East = B, West = X, North = Y.</summary>
public enum PadButton
{
    South, East, West, North, Back, Guide, Start, LeftStick, RightStick, LeftShoulder, RightShoulder,
    DPadUp, DPadDown, DPadLeft, DPadRight, Misc1, RightPaddle1, LeftPaddle1, RightPaddle2, LeftPaddle2, Touchpad,
    Misc2, Misc3, Misc4, Misc5, Misc6,
}

/// <summary>Axes in SDL's order. Sticks are -1..1 with right and down positive; triggers are 0..1.</summary>
public enum PadAxis { LeftX, LeftY, RightX, RightY, LeftTrigger, RightTrigger }

/// <summary>One thing a person can press: a button, an axis pushed one way, or a keyboard key.</summary>
[JsonConverter(typeof(PadInputConverter))]
public readonly record struct PadInput
{
    public PadButton? Button { get; private init; }
    public PadAxis? Axis { get; private init; }
    public int Direction { get; private init; }
    public string? KeyName { get; private init; }

    public static PadInput Of(PadButton button) => new() { Button = button };
    public static PadInput Of(PadAxis axis, int direction) => new() { Axis = axis, Direction = Math.Sign(direction) };
    public static PadInput Key(string name) => new() { KeyName = name };

    public override string ToString() =>
        Button is { } b ? $"button:{b}" : Axis is { } a ? $"axis:{a}{(Direction < 0 ? '-' : '+')}" : $"key:{KeyName}";

    public static bool TryParse(string text, out PadInput input)
    {
        input = default;
        int colon = text.IndexOf(':');
        if (colon < 0 || colon == text.Length - 1) return false;
        string kind = text[..colon], value = text[(colon + 1)..];
        if (kind == "key") { input = Key(value); return true; }
        if (kind == "button" && Enum.TryParse(value, out PadButton button) && Enum.IsDefined(button)) { input = Of(button); return true; }
        if (kind == "axis" && value[^1] is '+' or '-' && Enum.TryParse(value[..^1], out PadAxis axis) && Enum.IsDefined(axis))
        {
            input = Of(axis, value[^1] == '-' ? -1 : 1);
            return true;
        }
        return false;
    }
}

internal sealed class PadInputConverter : JsonConverter<PadInput>
{
    public override PadInput Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        PadInput.TryParse(reader.GetString() ?? "", out var input) ? input : throw new JsonException("Unknown input");
    public override void Write(Utf8JsonWriter writer, PadInput value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>What is physically pressed right now on one controller, plus the keyboard.</summary>
public sealed class RawPad
{
    private readonly bool[] _buttons = new bool[Enum.GetValues<PadButton>().Length];
    private readonly float[] _axes = new float[Enum.GetValues<PadAxis>().Length];
    private readonly HashSet<string> _keys = [];

    public void Set(PadButton button, bool pressed) => _buttons[(int)button] = pressed;
    public void Set(PadAxis axis, float value) => _axes[(int)axis] = Math.Clamp(value, -1f, 1f);
    public void SetKey(string name, bool pressed) { if (pressed) _keys.Add(name); else _keys.Remove(name); }
    public bool this[PadButton button] => _buttons[(int)button];
    public float this[PadAxis axis] => _axes[(int)axis];

    /// <summary>0..1: how far this input is pressed, before dead zones.</summary>
    public float Amount(PadInput input) =>
        input.Button is { } b ? (this[b] ? 1 : 0)
        : input.Axis is { } a ? Math.Max(0, this[a] * input.Direction)
        : input.KeyName is { } k && _keys.Contains(k) ? 1 : 0;

    /// <summary>Everything pressed firmly enough to be meant, for the remap and test screens.</summary>
    public IEnumerable<PadInput> Pressed()
    {
        foreach (var button in Enum.GetValues<PadButton>()) if (this[button]) yield return PadInput.Of(button);
        foreach (var axis in Enum.GetValues<PadAxis>()) if (Math.Abs(this[axis]) >= 0.6f) yield return PadInput.Of(axis, Math.Sign(this[axis]));
        foreach (var key in _keys) yield return PadInput.Key(key);
    }
}
