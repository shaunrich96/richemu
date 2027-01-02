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

    /// <summary>The name printed on that console's own pad.</summary>
    public static string Of(EmuControl control, SystemId system) => (system, control) switch
    {
        (SystemId.Ds, EmuControl.L3) => "Blow into the microphone", (SystemId.Ds, EmuControl.R3) => "Close the lid",
        (SystemId.Ps1 or SystemId.Ps2 or SystemId.Ps3, EmuControl.L) => "L1", (SystemId.Ps1 or SystemId.Ps2 or SystemId.Ps3, EmuControl.R) => "R1",
        (SystemId.Vita, EmuControl.L2) => "L2, or touch the back while held",
        (SystemId.Xbox, EmuControl.L2) => "White", (SystemId.Xbox, EmuControl.R2) => "Black", (SystemId.Xbox, EmuControl.Select) => "Back",
        (SystemId.Xbox, EmuControl.L) => "Left trigger", (SystemId.Xbox, EmuControl.R) => "Right trigger",
        (SystemId.Xbox, EmuControl.L3) => "Left stick click", (SystemId.Xbox, EmuControl.R3) => "Right stick click",
        (SystemId.GameCube, EmuControl.RightStickUp) => "C stick up", (SystemId.GameCube, EmuControl.RightStickDown) => "C stick down",
        (SystemId.GameCube, EmuControl.RightStickLeft) => "C stick left", (SystemId.GameCube, EmuControl.RightStickRight) => "C stick right",
        _ => Of(control),
    };

    public static string Of(EmuControl control) => control switch
    {
        EmuControl.CUp => "C up", EmuControl.CDown => "C down", EmuControl.CLeft => "C left", EmuControl.CRight => "C right",
        EmuControl.StickUp => "Stick up", EmuControl.StickDown => "Stick down", EmuControl.StickLeft => "Stick left", EmuControl.StickRight => "Stick right",
        EmuControl.RightStickUp => "Right stick up", EmuControl.RightStickDown => "Right stick down",
        EmuControl.RightStickLeft => "Right stick left", EmuControl.RightStickRight => "Right stick right",
        EmuControl.Up or EmuControl.Down or EmuControl.Left or EmuControl.Right => "D-pad " + control.ToString().ToLowerInvariant(),
        _ => control.ToString(),
    };

    public static string Of(SystemId system) => system switch
    {
        SystemId.Nes => "NES", SystemId.Snes => "SNES", SystemId.Genesis => "Genesis", SystemId.N64 => "Nintendo 64", SystemId.Psp => "PSP",
        SystemId.GameBoy => "Game Boy", SystemId.GameBoyColor => "Game Boy Color", SystemId.Gba => "Game Boy Advance", SystemId.Ds => "Nintendo DS",
        SystemId.Ps1 => "PlayStation", SystemId.Xbox => "Xbox", SystemId.Vita => "PS Vita", SystemId.Ps2 => "PlayStation 2", SystemId.Ps3 => "PlayStation 3", _ => system.ToString(),
    };
}
