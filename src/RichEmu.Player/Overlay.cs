using SkiaSharp;
using RichEmu.Core.Input;

namespace RichEmu.Player;

public sealed record Toast(string Title, string Text, string? PicturePath, TimeSpan Until);

/// <summary>Draws the pause menu, prompts and pop-ups over the game.</summary>
public sealed class Overlay : IDisposable
{
    private static readonly SKColor Ink = SKColors.White, Muted = new(0x9D, 0xA8, 0x9C), Accent = new(Logo.Color),
        Night = SKColors.Black, Panel = new(0x00, 0x00, 0x00, 0xF4);
    private readonly SKTypeface _regular = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
    private readonly SKTypeface _bold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
    private readonly Dictionary<string, SKImage?> _pictures = [];
    private SKBitmap _bitmap = new(1, 1);
    private readonly List<(SKRect Area, int Item, float Middle)> _spots = [];

    /// <summary>Draws for fingers: larger, and without the names of a controller's buttons.</summary>
    public bool Touch { get; init; }
    /// <summary>The first item on screen, how many fit and how tall each is, as last drawn.</summary>
    public (int First, int Visible, float Row) Rows { get; private set; }
    public const int BackSpot = -1;

    /// <summary>Which item was drawn here, and which half of its value was touched. Places are fractions of the screen.</summary>
    public (int Item, int Side)? At(float x, float y)
    {
        (x, y) = (x * Width, y * Height);
        foreach (var (area, item, middle) in _spots) if (area.Contains(x, y)) return (item, x < middle && x > middle - area.Width * 0.3f ? -1 : 1);
        return null;
    }

    public int Width => _bitmap.Width;
    public int Height => _bitmap.Height;
    public nint Pixels => _bitmap.GetPixels();
    public int RowBytes => _bitmap.RowBytes;

    /// <summary>Redraws everything. Call only when something changed.</summary>
    public void Draw(int screenWidth, int screenHeight, string? gameTitle, MenuPage? page, string? prompt, string? promptDetail,
        IReadOnlyList<Toast> toasts, IReadOnlyList<PadInput> pressed)
    {
        // Text stays sharp at 1080p; anything above that is scaled up by the graphics card.
        float shrink = Math.Min(1f, 1080f / Math.Min(screenWidth, screenHeight));
        int width = Math.Max(1, (int)(screenWidth * shrink)), height = Math.Max(1, (int)(screenHeight * shrink));
        if (_bitmap.Width != width || _bitmap.Height != height)
        {
            _bitmap.Dispose();
            _bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        }
        using var canvas = new SKCanvas(_bitmap);
        canvas.Clear(SKColors.Transparent);
        float unit = Touch ? Math.Min(height / 440f, width / 440f) : height / 720f;
        _spots.Clear();
        if (page is not null) DrawMenu(canvas, width, height, unit, gameTitle, page, pressed);
        if (prompt is not null) DrawPrompt(canvas, width, height, unit, prompt, promptDetail);
        DrawToasts(canvas, width, unit, toasts);
        canvas.Flush();
    }

    private void DrawMenu(SKCanvas canvas, int width, int height, float u, string? gameTitle, MenuPage page, IReadOnlyList<PadInput> pressed)
    {
        // Dark on the left where the text is, clearing to the right so the paused game stays visible.
        using (var shade = new SKPaint())
        {
            shade.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(width, 0),
                [Night.WithAlpha(0xF8), Night.WithAlpha(0xEE), Night.WithAlpha(Touch ? (byte)0xC0 : (byte)0x70)], [0, 0.55f, 1], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, width, height, shade);
        }
        float left = (Touch ? Math.Max(36, width / u * 0.06f) : 72) * u, right = Math.Min(width - (Touch ? 24 : 48) * u, (Touch ? 640 : 800) * u);
        if (Touch)
        {
            // Turned upright, the menu hangs lower, where a thumb reaches it and below a camera in the screen.
            float down = height > width ? 60 * u : 0;
            canvas.Translate(0, down);
            height -= (int)down;
            if (gameTitle is not null) Text(canvas, gameTitle, left, 30 * u, 15 * u, Muted, _regular, right - left - 90 * u);
            Text(canvas, page.Title, left, 62 * u, 28 * u, Ink, _bold, right - left - 90 * u);
            var back = new SKRect(right - 84 * u, 20 * u, right, 64 * u);
            using (var edge = new SKPaint { Color = Muted, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * u }) canvas.DrawRoundRect(back, 8 * u, 8 * u, edge);
            Centered(canvas, "Back", back.MidX, back.MidY + 6 * u, 18 * u, Ink, _bold, back.Width);
            _spots.Add((SKRect.Create(back.Left, back.Top + down, back.Width, back.Height), BackSpot, 0));
        }
        else
        {
            if (gameTitle is null) DrawLogo(canvas, left, 24 * u, Math.Max(1, MathF.Round(2 * u)));
            else Text(canvas, gameTitle, left, 72 * u, 18 * u, Muted, _regular, right - left);
            Text(canvas, page.Title, left, 114 * u, 38 * u, Ink, _bold, right - left);
        }

        bool tall = page.Items.Any(i => i.Detail is not null);
        float row = (tall ? 68 : Touch ? 50 : 46) * u, top = (Touch ? 82 : 146) * u, bottom = height - (Touch ? 44 : 70) * u;
        int visible = Math.Max(1, (int)((bottom - top) / row));
        int first = Math.Clamp(page.First ?? page.Selected - visible / 2, 0, Math.Max(0, page.Items.Count - visible));
        Rows = (first, visible, row / Height);
        for (int i = first; i < Math.Min(page.Items.Count, first + visible); i++)
        {
            var item = page.Items[i];
            bool selected = i == page.Selected && item.Enabled;
            var area = new SKRect(left - 16 * u, top + (i - first) * row, right, top + (i - first + 1) * row - 6 * u);
            using var paint = new SKPaint { IsAntialias = true, Color = Accent };
            if (selected) canvas.DrawRoundRect(area, 8 * u, 8 * u, paint);
            var color = selected ? Night : item.Enabled && !item.Dim ? Ink : Muted;
            float x = left;
            if (item.PicturePath is not null || tall)
            {
                float size = area.Height - 12 * u;
                if (Picture(item.PicturePath) is { } picture) DrawFitted(canvas, picture, new SKRect(x, area.Top + 6 * u, x + size, area.Top + 6 * u + size), item.Dim);
                x += size + 14 * u;
            }
            string value = item.Value?.Invoke() ?? "";
            if (item.Adjust is not null && (selected || Touch && item.Enabled)) value = $"\u2039  {value}  \u203A";
            float valueWidth = value.Length == 0 ? 0 : Math.Min(Measure(value, 20 * u, _regular), (right - x) * 0.55f);
            var spot = area;
            spot.Offset(canvas.TotalMatrix.TransX, canvas.TotalMatrix.TransY);
            _spots.Add((spot, i, item.Adjust is null ? 0 : right - valueWidth / 2 - 14 * u));
            float baseline = item.Detail is null ? area.MidY + 7 * u : area.Top + 27 * u;
            Text(canvas, item.Label, x, baseline, 21 * u, color, selected || tall ? _bold : _regular, right - x - valueWidth - 28 * u);
            if (value.Length > 0) Text(canvas, value, right - valueWidth - 14 * u, baseline, 20 * u, selected ? Night : Muted, _regular, valueWidth + 2);
            if (item.Detail is not null) Text(canvas, item.Detail, x, area.Top + 49 * u, 16 * u, selected ? Night : Muted, _regular, right - x - 14 * u);
        }
        if (page.Items.Count > visible)
        {
            using var bar = new SKPaint { Color = Muted.WithAlpha(0x90), IsAntialias = true };
            float track = visible * row, length = track * visible / page.Items.Count;
            canvas.DrawRoundRect(right + 10 * u, top + (track - length) * first / Math.Max(1, page.Items.Count - visible), 4 * u, length, 2 * u, 2 * u, bar);
        }
        if (page.ShowInputs && right + 120 * u < width)
        {
            Text(canvas, "Pressed now", right + 48 * u, 146 * u, 16 * u, Muted, _regular, 260 * u);
            for (int i = 0; i < Math.Min(8, pressed.Count); i++) Text(canvas, ControlNames.Of(pressed[i]), right + 48 * u, (180 + i * 32) * u, 24 * u, Accent, _bold, 300 * u);
        }
        Text(canvas, Hint(page), left, height - (Touch ? 16 : 32) * u, 16 * u, Muted, _regular, width - left - 8 * u);
        canvas.ResetMatrix();
    }

    private string Hint(MenuPage page)
    {
        if (!Touch) return page.Hint ?? "A Select     B Back";
        // What a controller's buttons do is of no use to a finger.
        var parts = (page.Hint ?? "").Split("     ").Where(p => p.Length > 0 && !(p.Length > 1 && p[1] == ' ' && p[0] is 'A' or 'B' or 'X' or 'Y') && !p.StartsWith("Left and right"));
        return string.Join("     ", parts);
    }

    private static void DrawLogo(SKCanvas canvas, float x, float y, float unit)
    {
        using var shape = new SKPath();
        foreach (var bar in Logo.Bars) shape.AddRect(SKRect.Create(x + bar.X * unit, y + bar.Y * unit, bar.Width * unit, bar.Height * unit));
        using var glow = new SKPaint { Color = Accent.WithAlpha(0xA0), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3 * unit) };
        canvas.DrawPath(shape, glow);
        using var paint = new SKPaint { Color = Accent };
        canvas.DrawPath(shape, paint);
    }

    private void DrawPrompt(SKCanvas canvas, int width, int height, float u, string prompt, string? detail)
    {
        using var shade = new SKPaint { Color = Night.WithAlpha(0xD0) };
        canvas.DrawRect(0, 0, width, height, shade);
        float w = Math.Min(620 * u, width - 40 * u), h = 170 * u;
        var box = new SKRect((width - w) / 2, (height - h) / 2, (width + w) / 2, (height + h) / 2);
        using var paint = new SKPaint { Color = Panel.WithAlpha(0xFF), IsAntialias = true };
        canvas.DrawRoundRect(box, 14 * u, 14 * u, paint);
        Outline(canvas, box, 14 * u, u);
        Centered(canvas, prompt, box.MidX, box.Top + 78 * u, 28 * u, Ink, _bold, w - 40 * u);
        if (detail is not null) Centered(canvas, detail, box.MidX, box.Top + 120 * u, 18 * u, Muted, _regular, w - 40 * u);
    }

    /// <summary>Black on black needs an edge.</summary>
    private static void Outline(SKCanvas canvas, SKRect box, float corner, float u)
    {
        using var edge = new SKPaint { Color = Accent, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1, 1.5f * u) };
        canvas.DrawRoundRect(box, corner, corner, edge);
    }

    private void DrawToasts(SKCanvas canvas, int width, float u, IReadOnlyList<Toast> toasts)
    {
        float w = Math.Min(430 * u, width - 32 * u), h = 84 * u, y = 28 * u;
        foreach (var toast in toasts.Take(3))
        {
            var box = new SKRect(width - w - 28 * u, y, width - 28 * u, y + h);
            using (var paint = new SKPaint { Color = Panel, IsAntialias = true }) canvas.DrawRoundRect(box, 12 * u, 12 * u, paint);
            Outline(canvas, box, 12 * u, u);
            float x = box.Left + 18 * u;
            if (Picture(toast.PicturePath) is { } picture)
            {
                DrawFitted(canvas, picture, new SKRect(box.Left + 10 * u, y + 10 * u, box.Left + 74 * u, y + 74 * u), false);
                x = box.Left + 88 * u;
            }
            Text(canvas, toast.Title, x, y + 36 * u, 21 * u, Accent, _bold, box.Right - x - 14 * u);
            Text(canvas, toast.Text, x, y + 62 * u, 17 * u, Ink, _regular, box.Right - x - 14 * u);
            y += h + 10 * u;
        }
    }

    /// <summary>Saves the game's picture as a PNG no wider than the given size.</summary>
    public static unsafe byte[] Png(ReadOnlySpan<uint> pixels, int width, int height, double aspect, int maxWidth)
    {
        if (width == 0) return [];
        fixed (uint* data = pixels)
        {
            using var source = SKImage.FromPixelCopy(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque), (nint)data, width * 4);
            int outWidth = Math.Min(maxWidth, (int)(height * aspect)), outHeight = (int)(outWidth / aspect);
            using var surface = SKSurface.Create(new SKImageInfo(outWidth, outHeight, SKColorType.Bgra8888, SKAlphaType.Opaque));
            surface.Canvas.DrawImage(source, new SKRect(0, 0, outWidth, outHeight), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            using var image = surface.Snapshot();
            using var png = image.Encode(SKEncodedImageFormat.Png, 90);
            return png.ToArray();
        }
    }

    public void ForgetPicture(string path) { if (_pictures.Remove(path, out var old)) old?.Dispose(); }

    private SKImage? Picture(string? path)
    {
        if (path is null) return null;
        if (!_pictures.TryGetValue(path, out var image) && File.Exists(path)) _pictures[path] = image = SKImage.FromEncodedData(path);
        return image;
    }

    private static void DrawFitted(SKCanvas canvas, SKImage image, SKRect area, bool dim)
    {
        float scale = Math.Min(area.Width / image.Width, area.Height / image.Height);
        float w = image.Width * scale, h = image.Height * scale;
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(dim ? 0x80 : 0xFF)) };
        canvas.DrawImage(image, SKRect.Create(area.MidX - w / 2, area.MidY - h / 2, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
    }

    private static float Measure(string text, float size, SKTypeface face) { using var font = new SKFont(face, size); return font.MeasureText(text); }

    private static void Text(SKCanvas canvas, string text, float x, float y, float size, SKColor color, SKTypeface face, float maxWidth)
    {
        using var font = new SKFont(face, size);
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        if (font.MeasureText(text) > maxWidth)
        {
            int fits = font.BreakText(text, Math.Max(0, maxWidth - font.MeasureText("\u2026")));
            text = text[..fits].TrimEnd() + "\u2026";
        }
        canvas.DrawText(text, x, y, SKTextAlign.Left, font, paint);
    }

    private static void Centered(SKCanvas canvas, string text, float x, float y, float size, SKColor color, SKTypeface face, float maxWidth) =>
        Text(canvas, text, x - Math.Min(maxWidth, Measure(text, size, face)) / 2, y, size, color, face, maxWidth);

    public void Dispose()
    {
        _bitmap.Dispose();
        foreach (var picture in _pictures.Values) picture?.Dispose();
    }
}
