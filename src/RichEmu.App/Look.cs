using Avalonia.Media;
using RichEmu.Core;
using RichEmu.Player;

namespace RichEmu.App;

/// <summary>True black, so an OLED screen turns those pixels off, with neon green for whatever is chosen.</summary>
public static class Look
{
    public static readonly Color Room = Colors.Black, Ink = Color.FromUInt32(0xFFFFFFFF), Soft = Color.FromUInt32(0xFF9DA89C),
        Accent = Color.FromUInt32(Logo.Color), OnAccent = Colors.Black, Raised = Color.FromUInt32(0xFF161816), Line = Color.FromUInt32(0xFF2A2E2A);

    /// <summary>The label of a game without artwork, in its console's color.</summary>
    public static (Color Back, Color Ink) Cartridge(SystemId system) => system switch
    {
        SystemId.Nes => (Color.FromUInt32(0xFFE60012), Colors.White), SystemId.Snes => (Color.FromUInt32(0xFF6B4DFF), Colors.White),
        SystemId.Genesis => (Color.FromUInt32(0xFF1463FF), Colors.White), SystemId.N64 => (Color.FromUInt32(0xFFFFC400), Colors.Black),
        SystemId.GameBoy => (Color.FromUInt32(0xFF9BBC0F), Colors.Black), SystemId.GameBoyColor => (Color.FromUInt32(0xFFB5179E), Colors.White),
        SystemId.Gba => (Color.FromUInt32(0xFF4B3FB5), Colors.White), SystemId.Ds => (Color.FromUInt32(0xFFB8C4CC), Colors.Black),
        SystemId.Ps1 => (Color.FromUInt32(0xFF8C93A0), Colors.Black), SystemId.Saturn => (Color.FromUInt32(0xFF2B3A8C), Colors.White),
        SystemId.Dreamcast => (Color.FromUInt32(0xFFFF6A13), Colors.Black), SystemId.GameCube => (Color.FromUInt32(0xFF5B3FA0), Colors.White),
        SystemId.Xbox => (Color.FromUInt32(0xFF107C10), Colors.White), SystemId.Vita => (Color.FromUInt32(0xFF0A5FA8), Colors.White),
        SystemId.Ps2 => (Color.FromUInt32(0xFF23339B), Colors.White), SystemId.Ps3 => (Color.FromUInt32(0xFF1B1B1F), Colors.White),
        _ => (Color.FromUInt32(0xFFE4EBF0), Colors.Black),
    };
}

/// <summary>The neon RichEMU name.</summary>
public sealed class LogoView : Avalonia.Controls.Control
{
    private readonly StreamGeometry _shape = new();
    private readonly double _unit;

    /// <param name="unit">Size of one unit; a whole number keeps every edge on a pixel.</param>
    public LogoView(double unit)
    {
        _unit = unit;
        (Width, Height) = (Logo.Width * unit, Logo.Height * unit);
        using (var draw = _shape.Open())
        {
            draw.SetFillRule(FillRule.NonZero);
            foreach (var (x, y, width, height) in Logo.Bars)
            {
                draw.BeginFigure(new Avalonia.Point(x * unit, y * unit), true);
                draw.LineTo(new Avalonia.Point((x + width) * unit, y * unit));
                draw.LineTo(new Avalonia.Point((x + width) * unit, (y + height) * unit));
                draw.LineTo(new Avalonia.Point(x * unit, (y + height) * unit));
                draw.EndFigure(true);
            }
        }
        Effect = new DropShadowEffect { Color = Look.Accent, OffsetX = 0, OffsetY = 0, BlurRadius = 9 * unit, Opacity = 0.75 };
        Avalonia.Automation.AutomationProperties.SetName(this, "RichEMU");
    }

    public override void Render(DrawingContext context) => context.DrawGeometry(new SolidColorBrush(Look.Accent), null, _shape);
}
