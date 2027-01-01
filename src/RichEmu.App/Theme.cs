using Avalonia.Media;
using RichEmu.Core;

namespace RichEmu.App;

/// <summary>Each console lends the room its own plastic.</summary>
public sealed record ConsoleTheme(Color Room, Color Rail, Color Ink, Color Soft, Color Accent, Color OnAccent, bool Dark)
{
    private static ConsoleTheme Of(uint room, uint rail, uint ink, uint soft, uint accent, uint onAccent, bool dark) =>
        new(Color.FromUInt32(room), Color.FromUInt32(rail), Color.FromUInt32(ink), Color.FromUInt32(soft), Color.FromUInt32(accent), Color.FromUInt32(onAccent), dark);

    private static readonly ConsoleTheme
        Everything = Of(0xFF2C4A52, 0xFF213A41, 0xFFF3F6F2, 0xFFB4C8C6, 0xFFF2C14E, 0xFF1F2A2C, true),
        Nes = Of(0xFFCDC9C1, 0xFF3A3A3C, 0xFF242426, 0xFF5B5853, 0xFFB01E28, 0xFFFFFFFF, false),
        Snes = Of(0xFFCBC7D6, 0xFF5A5480, 0xFF26233A, 0xFF59556E, 0xFF4F43A0, 0xFFFFFFFF, false),
        Genesis = Of(0xFF1B1C1F, 0xFF0C0C0E, 0xFFF1F1EF, 0xFFA3A5A9, 0xFFD3202F, 0xFFFFFFFF, true),
        N64 = Of(0xFF464A50, 0xFF2F3237, 0xFFF5F5F1, 0xFFC0C4C9, 0xFFF0B512, 0xFF20231F, true),
        Psp = Of(0xFF14181F, 0xFF080A0E, 0xFFEAF1F7, 0xFF96A6B5, 0xFF8EC1E8, 0xFF0C1620, true);

    public static ConsoleTheme For(SystemId? system) => system switch
    {
        SystemId.Nes => Nes, SystemId.Snes => Snes, SystemId.Genesis => Genesis, SystemId.N64 => N64, SystemId.Psp => Psp, _ => Everything,
    };
}
