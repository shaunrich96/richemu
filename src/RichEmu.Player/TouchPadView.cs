using RichEmu.Core;
using SDL;
using SkiaSharp;
using static SDL.SDL3;

namespace RichEmu.Player;

/// <summary>Draws the on-screen controller. Each control is painted once and then only copied, so it costs next to nothing.</summary>
public sealed unsafe class TouchPadView(SDL_Renderer* renderer, TouchPad pad) : IDisposable
{
    private readonly SDL_Renderer* _renderer = renderer;
    private readonly Dictionary<(TouchControl Control, Part Part), (nint Texture, float Width, float Height)> _pictures = [];
    private readonly SKTypeface _face = SKTypeface.FromFamilyName(null, SKFontStyle.Bold) ?? SKTypeface.Default;
    private int _version = -1;

    private enum Part { Resting, Pressed, Knob, PushedKnob }

    public void Draw(int opacity)
    {
        if (opacity <= 0) return;
        if (_version != pad.Version) { Forget(); _version = pad.Version; }
        foreach (var control in pad.Controls)
        {
            switch (control.Kind)
            {
                case TouchKind.Button or TouchKind.Menu: Copy(control, control.Kind == TouchKind.Button && pad.Button(0, control.Button) ? Part.Pressed : Part.Resting, control.X, control.Y, opacity); break;
                case TouchKind.DPad:
                    Copy(control, Part.Resting, control.X, control.Y, opacity);
                    foreach (var (button, x, y) in Arms) if (pad.Button(0, button)) Copy(control, Part.Pressed, control.X + x * control.Width * 0.33f, control.Y + y * control.Width * 0.33f, opacity);
                    break;
                default:
                    Copy(control, Part.Resting, control.X, control.Y, opacity);
                    var (px, py) = pad.Pushed(control.Kind);
                    Copy(control, (px, py) == (0, 0) ? Part.Knob : Part.PushedKnob, control.X + px * control.Width * 0.3f, control.Y + py * control.Width * 0.3f, opacity);
                    break;
            }
        }
    }

    private static readonly (EmuButton, int X, int Y)[] Arms = [(EmuButton.Up, 0, -1), (EmuButton.Down, 0, 1), (EmuButton.Left, -1, 0), (EmuButton.Right, 1, 0)];

    private void Copy(TouchControl control, Part part, float x, float y, int opacity)
    {
        if (!_pictures.TryGetValue((control, part), out var picture)) _pictures[(control, part)] = picture = Paint(control, part);
        var texture = (SDL_Texture*)picture.Texture;
        SDL_SetTextureAlphaModFloat(texture, opacity / 100f);
        SDL_SetTextureColorModFloat(texture, opacity / 100f, opacity / 100f, opacity / 100f); // the colors already have their transparency in them
        var area = new SDL_FRect { x = MathF.Round(x - picture.Width / 2), y = MathF.Round(y - picture.Height / 2), w = picture.Width, h = picture.Height };
        SDL_RenderTexture(_renderer, texture, null, &area);
    }

    private (nint, float, float) Paint(TouchControl control, Part part)
    {
        bool pressed = part is Part.Pressed or Part.PushedKnob;
        float u = pad.Unit, w = control.Width, h = control.Height;
        if (pressed && control.Kind == TouchKind.DPad) w = h = control.Width * 0.3f;
        if (part is Part.Knob or Part.PushedKnob) w = h = control.Width * 0.5f;
        int width = (int)MathF.Ceiling(w + 4 * u), height = (int)MathF.Ceiling(h + 4 * u);
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(width / 2f, height / 2f);
            var accent = new SKColor(Logo.Color);
            using var fill = new SKPaint { IsAntialias = true, Color = pressed ? accent : SKColors.Black.WithAlpha(0x70) };
            using var edge = new SKPaint { IsAntialias = true, Color = pressed ? accent : SKColors.White.WithAlpha(0xE0), Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f * u, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
            var box = new SKRect(-w / 2, -h / 2, w / 2, h / 2);
            float corner = control.IsRound ? w / 2 : 9 * u;
            if (control.Kind == TouchKind.DPad)
            {
                if (pressed) canvas.DrawRoundRect(box, 5 * u, 5 * u, fill);
                else
                {
                    using var cross = new SKPath();
                    float a = w * 0.165f, b = w / 2;
                    foreach (var (i, (x, y)) in new[] { (-a, -b), (a, -b), (a, -a), (b, -a), (b, a), (a, a), (a, b), (-a, b), (-a, a), (-b, a), (-b, -a), (-a, -a) }.Index())
                        if (i == 0) cross.MoveTo(x, y); else cross.LineTo(x, y);
                    cross.Close();
                    canvas.DrawPath(cross, fill);
                    canvas.DrawPath(cross, edge);
                }
            }
            else { canvas.DrawRoundRect(box, corner, corner, fill); canvas.DrawRoundRect(box, corner, corner, edge); }
            edge.Color = pressed ? SKColors.Black : SKColors.White;
            if (control.Kind is TouchKind.Button or TouchKind.Menu) Label(canvas, control, edge, Math.Min(w, h), u);
        }
        var texture = SDL_CreateTexture(_renderer, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_STATIC, width, height);
        SDL_UpdateTexture(texture, null, bitmap.GetPixels(), bitmap.RowBytes);
        SDL_SetTextureBlendMode(texture, SDL_BlendMode.SDL_BLENDMODE_BLEND_PREMULTIPLIED);
        return ((nint)texture, width, height);
    }

    private void Label(SKCanvas canvas, TouchControl control, SKPaint line, float size, float u)
    {
        float s = size * 0.19f;
        line.StrokeWidth = 2.4f * u;
        void Shape(params (float X, float Y)[] points)
        {
            using var path = new SKPath();
            path.MoveTo(points[0].X * s, points[0].Y * s);
            foreach (var (x, y) in points.Skip(1)) path.LineTo(x * s, y * s);
            path.Close();
            canvas.DrawPath(path, line);
        }
        switch (control.Label)
        {
            case "" when control.Kind == TouchKind.Menu: canvas.DrawLine(-4.5f * u, -6 * u, -4.5f * u, 6 * u, line); canvas.DrawLine(4.5f * u, -6 * u, 4.5f * u, 6 * u, line); break;
            case "Circle": canvas.DrawCircle(0, 0, s * 1.1f, line); break;
            case "Square": Shape((-1, -1), (1, -1), (1, 1), (-1, 1)); break;
            case "Triangle": Shape((0, -1.25f), (1.2f, 0.85f), (-1.2f, 0.85f)); break;
            case "Cross": canvas.DrawLine(-s, -s, s, s, line); canvas.DrawLine(-s, s, s, -s, line); break;
            case "Up": Shape((0, -1), (1.1f, 0.8f), (-1.1f, 0.8f)); break;
            case "Down": Shape((0, 1), (1.1f, -0.8f), (-1.1f, -0.8f)); break;
            case "Left": Shape((-1, 0), (0.8f, 1.1f), (0.8f, -1.1f)); break;
            case "Right": Shape((1, 0), (-0.8f, 1.1f), (-0.8f, -1.1f)); break;
            default:
                using (var font = new SKFont(_face, control.IsRound ? size * 0.42f : control.Label.Length > 2 ? 14 * u : 19 * u))
                using (var ink = new SKPaint { Color = line.Color, IsAntialias = true })
                {
                    font.MeasureText("H", out var tall);
                    canvas.DrawText(control.Label, 0, tall.Height / 2, SKTextAlign.Center, font, ink);
                }
                break;
        }
    }

    public void Forget()
    {
        foreach (var picture in _pictures.Values) SDL_DestroyTexture((SDL_Texture*)picture.Texture);
        _pictures.Clear();
    }

    public void Dispose() => Forget();
}
