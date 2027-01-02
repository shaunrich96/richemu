using RichEmu.Core.Storage;

namespace RichEmu.Player;

public readonly record struct Area(float X, float Y, float Width, float Height);

public static class VideoLayout
{
    /// <summary>The size of a video of a picture with this shape: as tall as asked, unless that makes it wider than a screen.</summary>
    public static (int Width, int Height) RecordingSize(double aspect, int height)
    {
        static int Even(double size) => (int)Math.Round(size / 2) * 2; // encoders work with squares of four pixels
        double widest = height * 16 / 9.0;
        if (!(aspect > 0)) aspect = 4 / 3.0; // nothing has been drawn yet
        return height * aspect > widest ? (Even(widest), Even(widest / aspect)) : (Even(height * aspect), Even(height));
    }

    /// <summary>Where the picture goes on the screen.</summary>
    /// <param name="aspect">How wide the picture should look compared to its height; consoles' pixels aren't always square.</param>
    public static Area Place(int pictureWidth, int pictureHeight, double aspect, int screenWidth, int screenHeight, ScaleMode mode)
    {
        if (mode == ScaleMode.Stretch || pictureHeight == 0) return new Area(0, 0, screenWidth, screenHeight);
        double height = Math.Min(screenHeight, screenWidth / aspect);
        // Whole-pixel scaling keeps every line the same height. If the screen is too small for 1x, fit instead.
        if (mode == ScaleMode.WholePixels && height >= pictureHeight) height = Math.Floor(height / pictureHeight) * pictureHeight;
        double width = height * aspect;
        return new Area((float)Math.Round((screenWidth - width) / 2), (float)Math.Round((screenHeight - height) / 2), (float)Math.Round(width), (float)Math.Round(height));
    }
}
