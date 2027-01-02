using RichEmu.Core.Storage;
using SDL;
using static SDL.SDL3;

namespace RichEmu.Player;

/// <summary>The bulge of an old television's glass. Positions are fractions of the picture, 0 to 1.</summary>
public static class Curve
{
    private const double Sideways = 0.035, Upright = 0.05;

    /// <summary>Which spot of the flat picture is seen at a spot of the curved one.</summary>
    public static (double X, double Y) ToPicture(double x, double y)
    {
        (x, y) = (x * 2 - 1, y * 2 - 1);
        return ((x * (1 + Sideways * y * y) + 1) / 2, (y * (1 + Upright * x * x) + 1) / 2);
    }

    /// <summary>Where a spot of the flat picture ends up on the curved one.</summary>
    public static (double X, double Y) ToScreen(double x, double y)
    {
        (x, y) = (x * 2 - 1, y * 2 - 1);
        double toX = x, toY = y;
        for (int i = 0; i < 12; i++) (toX, toY) = (x / (1 + Sideways * toY * toY), y / (1 + Upright * toX * toX));
        return ((toX + 1) / 2, (toY + 1) / 2);
    }
}

/// <summary>What a television's tube does to light: dark gaps between lines, colored phosphor stripes, rounded glass.</summary>
public static class Tube
{
    /// <summary>How many lines a television would have drawn. Pictures with more detail than that are several times as tall.</summary>
    public static double Lines(int pictureHeight) => pictureHeight <= 300 ? pictureHeight : pictureHeight / Math.Round(pictureHeight / 240.0);

    /// <summary>The share of light each pixel lets through, as 0xFFRRGGBB, and how much to brighten the result to make up for the loss.</summary>
    public static (uint[] Pixels, double Gain) Mask(int width, int height, double lines, ScreenFilter filter)
    {
        bool tube = filter >= ScreenFilter.Crt, curved = filter == ScreenFilter.CurvedCrt;
        // With too few pixels per line the gaps would turn into broad stripes, so they fade out first.
        double perPixel = lines / height;
        double depth = 0.6 * Math.Clamp((0.5 - perPixel) / 0.15, 0, 1) * Math.Sin(Math.PI * perPixel) / (Math.PI * perPixel);
        double stripes = tube ? 0.35 : 0;
        int group = Math.Max(3, (int)Math.Round(height / 360.0)); // pixels for one red, green and blue stripe together
        var columns = new double[width * 3];
        for (int x = 0; x < width; x++)
            for (int color = 0; color < 3; color++)
                columns[x * 3 + color] = 1 - stripes * (0.5 - 0.5 * Math.Cos(2 * Math.PI * (x % group / (double)group - color / 3.0)));

        var pixels = new uint[width * height];
        double corner = 0.035 * height;
        Parallel.For(0, height, y =>
        {
            double flatY = (y + 0.5) / height;
            double line = Gap(flatY);
            for (int x = 0; x < width; x++)
            {
                double light = line;
                if (curved)
                {
                    var (px, py) = Curve.ToPicture((x + 0.5) / width, flatY);
                    light = Gap(py) * Glass(px, py);
                }
                uint pixel = 0xFF;
                for (int color = 0; color < 3; color++) pixel = pixel << 8 | (uint)(light * columns[x * 3 + color] * 255 + 0.5);
                pixels[y * width + x] = pixel;
            }
        });
        return (pixels, Math.Min(1.75, 1 / ((1 - depth / 2) * (1 - stripes / 2))));

        double Gap(double y) => 1 - depth * (0.5 + 0.5 * Math.Cos(2 * Math.PI * y * lines));

        // Black outside the rounded corners, and a little darker towards the edges.
        double Glass(double x, double y)
        {
            double fromX = (0.5 - Math.Abs(x - 0.5)) * width, fromY = (0.5 - Math.Abs(y - 0.5)) * height;
            double inside = fromX < corner && fromY < corner
                ? corner - Math.Sqrt((corner - fromX) * (corner - fromX) + (corner - fromY) * (corner - fromY))
                : Math.Min(fromX, fromY);
            double shade = Math.Pow(Math.Clamp(16 * x * (1 - x) * y * (1 - y), 0, 1), 0.12);
            return Math.Clamp(inside / 1.5, 0, 1) * shade;
        }
    }
}

/// <summary>Draws the game's picture as an old television would show it. Uses only plain drawing, so it works the same on every graphics card.</summary>
public sealed unsafe class PictureFilter(SDL_Renderer* renderer) : IDisposable
{
    private const int Across = 32, Down = 24;
    private const float Glow = 0.10f;

    private sealed class Screen
    {
        public (int Width, int Height, double Lines, ScreenFilter Filter) For;
        public SDL_Texture* Canvas, Mask;
        public double Gain;
    }

    // Two sizes are kept: the window's, and that of a recording.
    private readonly List<Screen> _screens = [];
    private readonly List<nint> _blurs = [];
    private (int Width, int Height) _blurredSize;
    /// <summary>A coarse picture with every dot twice as wide. Stretching that one softens the dots' edges without blurring the whole dot.</summary>
    private SDL_Texture* _doubled;

    /// <summary>Draws on whatever the renderer's target is. Returns false if the graphics card has no room, and then nothing was drawn.</summary>
    public bool Draw(SDL_Texture* picture, int pictureWidth, int pictureHeight, Area area, ScreenFilter filter)
    {
        int width = (int)area.Width, height = (int)area.Height;
        if (width < 1 || height < 1 || ScreenFor((width, height, Tube.Lines(pictureHeight), filter)) is not { } screen) return false;
        bool tube = filter >= ScreenFilter.Crt, curved = filter == ScreenFilter.CurvedCrt;
        var target = SDL_GetRenderTarget(renderer);
        var blur = tube ? Blur(picture, pictureWidth, pictureHeight) : null;
        if (tube && _doubled != null)
        {
            SDL_SetTextureScaleMode(picture, SDL_ScaleMode.SDL_SCALEMODE_NEAREST);
            SDL_SetRenderTarget(renderer, _doubled);
            SDL_RenderTexture(renderer, picture, null, null);
            picture = _doubled;
        }

        SDL_SetRenderTarget(renderer, screen.Canvas);
        SDL_SetRenderDrawColor(renderer, 0, 0, 0, 255);
        SDL_RenderClear(renderer);
        Place(picture, new SDL_FRect { w = width, h = height }, curved, fade: false);
        SDL_RenderTexture(renderer, screen.Mask, null, null);

        SDL_SetRenderTarget(renderer, target);
        var spot = new SDL_FRect { x = area.X, y = area.Y, w = width, h = height };
        SDL_SetTextureBlendMode(screen.Canvas, SDL_BlendMode.SDL_BLENDMODE_NONE);
        SDL_SetTextureAlphaModFloat(screen.Canvas, 1);
        SDL_RenderTexture(renderer, screen.Canvas, null, &spot);
        // Adding the picture to itself makes up for the light the gaps took. Bright lines grow into the gaps, as on a real tube.
        SDL_SetTextureBlendMode(screen.Canvas, SDL_BlendMode.SDL_BLENDMODE_ADD);
        SDL_SetTextureAlphaModFloat(screen.Canvas, (float)(screen.Gain - 1));
        SDL_RenderTexture(renderer, screen.Canvas, null, &spot);
        if (blur != null)
        {
            SDL_SetTextureBlendMode(blur, SDL_BlendMode.SDL_BLENDMODE_ADD);
            SDL_SetTextureAlphaModFloat(blur, Glow);
            Place(blur, spot, curved, fade: true);
        }
        return true;
    }

    /// <param name="fade">Lets a curved picture fade out at its edges, so that no glow falls outside the rounded corners.</param>
    private void Place(SDL_Texture* texture, SDL_FRect spot, bool curved, bool fade)
    {
        if (!curved) { SDL_RenderTexture(renderer, texture, null, &spot); return; }
        float alpha;
        SDL_GetTextureAlphaModFloat(texture, &alpha);
        var corners = stackalloc SDL_Vertex[(Across + 1) * (Down + 1)];
        for (int y = 0; y <= Down; y++)
            for (int x = 0; x <= Across; x++)
            {
                float u = x / (float)Across, v = y / (float)Down;
                var (toX, toY) = Curve.ToScreen(u, v);
                corners[y * (Across + 1) + x] = new SDL_Vertex
                {
                    position = new SDL_FPoint { x = spot.x + (float)toX * spot.w, y = spot.y + (float)toY * spot.h },
                    tex_coord = new SDL_FPoint { x = u, y = v }, color = new SDL_FColor { r = 1, g = 1, b = 1, a = fade && (x is 0 or Across || y is 0 or Down) ? 0 : alpha },
                };
            }
        fixed (int* order = Order) SDL_RenderGeometry(renderer, texture, corners, (Across + 1) * (Down + 1), order, Order.Length);
    }

    private static readonly int[] Order = [.. Enumerable.Range(0, Across * Down).SelectMany(i =>
    {
        int a = i / Across * (Across + 1) + i % Across, below = a + Across + 1;
        return new[] { a, a + 1, below, a + 1, below + 1, below };
    })];

    /// <summary>Halves the picture until only its glow is left.</summary>
    private SDL_Texture* Blur(SDL_Texture* picture, int width, int height)
    {
        if (_blurredSize != (width, height))
        {
            ForgetBlurs();
            _blurredSize = (width, height);
            if (width <= 400)
            {
                _doubled = Create(width * 2, height, SDL_TextureAccess.SDL_TEXTUREACCESS_TARGET, SDL_ScaleMode.SDL_SCALEMODE_LINEAR);
                if (_doubled != null) SDL_SetTextureBlendMode(_doubled, SDL_BlendMode.SDL_BLENDMODE_NONE);
            }
            for (int w = width, h = height; w > 90 && h > 1;)
            {
                var texture = Create(w /= 2, h /= 2, SDL_TextureAccess.SDL_TEXTUREACCESS_TARGET, SDL_ScaleMode.SDL_SCALEMODE_LINEAR);
                if (texture == null) break;
                _blurs.Add((nint)texture);
            }
        }
        var last = picture;
        foreach (nint next in _blurs)
        {
            SDL_SetRenderTarget(renderer, (SDL_Texture*)next);
            SDL_SetTextureBlendMode(last, SDL_BlendMode.SDL_BLENDMODE_NONE);
            SDL_SetTextureAlphaModFloat(last, 1);
            SDL_RenderTexture(renderer, last, null, null);
            last = (SDL_Texture*)next;
        }
        return last == picture ? null : last;
    }

    private Screen? ScreenFor((int Width, int Height, double Lines, ScreenFilter Filter) wanted)
    {
        int index = _screens.FindIndex(s => s.For == wanted);
        var screen = index < 0 ? null : _screens[index];
        if (index >= 0) _screens.RemoveAt(index);
        else
        {
            if (_screens.Count > 1) { Forget(_screens[0]); _screens.RemoveAt(0); }
            screen = new Screen
            {
                For = wanted,
                Canvas = Create(wanted.Width, wanted.Height, SDL_TextureAccess.SDL_TEXTUREACCESS_TARGET, SDL_ScaleMode.SDL_SCALEMODE_NEAREST),
                Mask = Create(wanted.Width, wanted.Height, SDL_TextureAccess.SDL_TEXTUREACCESS_STATIC, SDL_ScaleMode.SDL_SCALEMODE_NEAREST),
            };
            if (screen.Canvas == null || screen.Mask == null) { Forget(screen); return null; }
            (uint[] pixels, screen.Gain) = Tube.Mask(wanted.Width, wanted.Height, wanted.Lines, wanted.Filter);
            fixed (uint* data = pixels) SDL_UpdateTexture(screen.Mask, null, (nint)data, wanted.Width * 4);
            SDL_SetTextureBlendMode(screen.Mask, SDL_BlendMode.SDL_BLENDMODE_MOD);
        }
        _screens.Add(screen!); // the last one used is thrown away last
        return screen;
    }

    private SDL_Texture* Create(int width, int height, SDL_TextureAccess access, SDL_ScaleMode scaling)
    {
        var texture = SDL_CreateTexture(renderer, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888, access, width, height);
        if (texture != null) SDL_SetTextureScaleMode(texture, scaling);
        return texture;
    }

    private static void Forget(Screen screen)
    {
        if (screen.Canvas != null) SDL_DestroyTexture(screen.Canvas);
        if (screen.Mask != null) SDL_DestroyTexture(screen.Mask);
    }

    private void ForgetBlurs()
    {
        foreach (nint blur in _blurs) SDL_DestroyTexture((SDL_Texture*)blur);
        _blurs.Clear();
        if (_doubled != null) SDL_DestroyTexture(_doubled);
        _doubled = null;
        _blurredSize = default;
    }

    /// <summary>Frees everything; it is made again when next needed. Also right after the graphics card has lost its contents.</summary>
    public void Dispose()
    {
        _screens.ForEach(Forget);
        _screens.Clear();
        ForgetBlurs();
    }
}
