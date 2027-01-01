using RichEmu.Core;

namespace RichEmu.Coop;

/// <summary>Everything one player is pressing during one frame, small enough to send many times over.</summary>
public readonly record struct PlayerInput(uint Buttons, short StickX, short StickY, short RightX, short RightY, short LeftTrigger, short RightTrigger, PointerInput Pointer)
{
    private static readonly EmuButton[] All = Enum.GetValues<EmuButton>();

    public static PlayerInput Read(IInputState input, int player)
    {
        uint buttons = 0;
        foreach (var button in All) if (input.Button(player, button)) buttons |= 1u << (int)button;
        var (x, y) = input.Stick(player);
        return new(buttons, x, y, input.Axis(player, EmuAxis.RightX), input.Axis(player, EmuAxis.RightY),
            input.Axis(player, EmuAxis.LeftTrigger), input.Axis(player, EmuAxis.RightTrigger), PointerInput.From(input.Pointer(player)));
    }

    public void Write(BinaryWriter to)
    {
        bool sticks = (StickX, StickY, RightX, RightY, LeftTrigger, RightTrigger) != default, pointer = Pointer != default;
        to.Write((byte)((sticks ? 1 : 0) | (pointer ? 2 : 0)));
        to.Write(Buttons);
        if (sticks) foreach (short value in (ReadOnlySpan<short>)[StickX, StickY, RightX, RightY, LeftTrigger, RightTrigger]) to.Write(value);
        if (pointer) { to.Write(Pointer.X); to.Write(Pointer.Y); to.Write(Pointer.Flags); }
    }

    public static PlayerInput Read(BinaryReader from)
    {
        byte parts = from.ReadByte();
        var input = new PlayerInput { Buttons = from.ReadUInt32() };
        if ((parts & 1) != 0) input = input with { StickX = from.ReadInt16(), StickY = from.ReadInt16(), RightX = from.ReadInt16(), RightY = from.ReadInt16(), LeftTrigger = from.ReadInt16(), RightTrigger = from.ReadInt16() };
        if ((parts & 2) != 0) input = input with { Pointer = new(from.ReadUInt16(), from.ReadUInt16(), from.ReadByte()) };
        return input;
    }
}

/// <summary>A pointer in whole numbers, so every device aims at exactly the same spot. All zero means none.</summary>
public readonly record struct PointerInput(ushort X, ushort Y, byte Flags)
{
    private const byte OnScreen = 1, Pressed = 2;

    public static PointerInput From(PointerState state)
    {
        bool on = state.X is >= 0 and < 1 && state.Y is >= 0 and < 1;
        return new(on ? (ushort)(state.X * 65536) : (ushort)0, on ? (ushort)(state.Y * 65536) : (ushort)0, (byte)((on ? OnScreen : 0) | (state.Pressed ? Pressed : 0)));
    }

    public PointerState State => (Flags & OnScreen) != 0 ? new(X / 65536.0, Y / 65536.0, (Flags & Pressed) != 0) : PointerState.None with { Pressed = (Flags & Pressed) != 0 };
}

/// <summary>One frame of every player's input, as the engine reads it.</summary>
public sealed class FrameInput(PlayerInput[] players) : IInputState
{
    private PlayerInput this[int player] => player < players.Length ? players[player] : default;
    public bool Button(int player, EmuButton button) => (this[player].Buttons >> (int)button & 1) != 0;
    public (short X, short Y) Stick(int player) => (this[player].StickX, this[player].StickY);
    public short Axis(int player, EmuAxis axis) => axis switch
    {
        EmuAxis.RightX => this[player].RightX, EmuAxis.RightY => this[player].RightY,
        EmuAxis.LeftTrigger => this[player].LeftTrigger, _ => this[player].RightTrigger,
    };
    public PointerState Pointer(int player) => this[player].Pointer.State;
}
