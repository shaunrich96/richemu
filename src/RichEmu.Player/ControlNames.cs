using RichEmu.Core;
using RichEmu.Core.Input;

namespace RichEmu.Player;

/// <summary>Names as they are printed on the 8BitDo Ultimate 2C and on the original pads.</summary>
public static class ControlNames
{
    public static string Of(PadInput input) => input.Button switch
    {
        PadButton.South => "A", PadButton.East => "B", PadButton.West => "X", PadButton.North => "Y",
        PadButton.Back => "View", PadButton.Start => "Menu", PadButton.Guide => "Home",
        PadButton.LeftShoulder => "LB", PadButton.RightShoulder => "RB", PadButton.LeftStick => "Left stick click", PadButton.RightStick => "Right stick click",
        PadButton.DPadUp => "D-pad up", PadButton.DPadDown => "D-pad down", PadButton.DPadLeft => "D-pad left", PadButton.DPadRight => "D-pad right",
        PadButton.LeftPaddle1 => "L4", PadButton.RightPaddle1 => "R4",
        { } other => other.ToString(),
        null => (input.Axis, input.Direction) switch
        {
            (PadAxis.LeftTrigger, _) => "LT", (PadAxis.RightTrigger, _) => "RT",
            (PadAxis.LeftX, < 0) => "Left stick left", (PadAxis.LeftX, _) => "Left stick right",
            (PadAxis.LeftY, < 0) => "Left stick up", (PadAxis.LeftY, _) => "Left stick down",
            (PadAxis.RightX, < 0) => "Right stick left", (PadAxis.RightX, _) => "Right stick right",
            (PadAxis.RightY, < 0) => "Right stick up", (PadAxis.RightY, _) => "Right stick down",
            _ => $"{input.KeyName} key",
        },
    };

    public static string Of(IReadOnlyList<PadInput> inputs) => inputs.Count == 0 ? "Not set" : string.Join(" or ", inputs.Select(Of));

    public static string Of(EmuControl control) => control switch
    {
        EmuControl.CUp => "C up", EmuControl.CDown => "C down", EmuControl.CLeft => "C left", EmuControl.CRight => "C right",
        EmuControl.StickUp => "Stick up", EmuControl.StickDown => "Stick down", EmuControl.StickLeft => "Stick left", EmuControl.StickRight => "Stick right",
        EmuControl.Up or EmuControl.Down or EmuControl.Left or EmuControl.Right => "D-pad " + control.ToString().ToLowerInvariant(),
        _ => control.ToString(),
    };

    public static string Of(SystemId system) => system switch
    {
        SystemId.Nes => "NES", SystemId.Snes => "SNES", SystemId.Genesis => "Genesis", SystemId.N64 => "Nintendo 64", _ => "PSP",
    };
}
