using RichEmu.Library;
using SkiaSharp;

namespace RichEmu.App;

/// <summary>A simple icon picture for games without artwork: the console's color and the title's first letters.</summary>
public static class TilePicture
{
    public static byte[] Draw(Game game)
    {
        var theme = ConsoleTheme.For(game.System);
        using var surface = SKSurface.Create(new SKImageInfo(256, 256));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(theme.Accent.ToUInt32()) };
        canvas.DrawRoundRect(SKRect.Create(8, 8, 240, 240), 28, 28, paint);
        string letters = string.Concat(game.Title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Take(2).Select(w => char.ToUpperInvariant(w[0])));
        using var face = SKTypeface.FromFamilyName(null, SKFontStyle.Bold);
        using var font = new SKFont(face, 120);
        paint.Color = new SKColor(theme.OnAccent.ToUInt32());
        canvas.DrawText(letters, 128, 170, SKTextAlign.Center, font, paint);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
