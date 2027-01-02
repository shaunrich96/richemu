using RichEmu.Core.Storage;
using RichEmu.Player;
using SDL;
using static SDL.SDL3;

namespace RichEmu.Tests.Player;

public unsafe class PictureFilterTests
{
    [Theory]
    [InlineData(224, 224)]
    [InlineData(240, 240)]
    [InlineData(448, 224)] // both halves of an interlaced picture
    [InlineData(576, 288)]
    [InlineData(1920, 240)] // drawn at eight times the detail
    public void A_detailed_picture_still_gets_a_televisions_number_of_lines(int height, double lines) => Assert.Equal(lines, Tube.Lines(height));

    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(0, 0)]
    [InlineData(1, 0.3)]
    [InlineData(0.2, 0.9)]
    public void Bending_and_straightening_cancel_out(double x, double y)
    {
        var (toX, toY) = Curve.ToScreen(x, y);
        var (backX, backY) = Curve.ToPicture(toX, toY);
        Assert.Equal((x, y), (Math.Round(backX, 6), Math.Round(backY, 6)));
        Assert.InRange(toX, 0, 1);
        Assert.InRange(toY, 0, 1);
    }

    [Fact]
    public void A_touch_on_curved_glass_hits_what_is_seen_there()
    {
        var touch = new TouchPointer { Picture = new Area(100, 0, 800, 600), Curved = true };
        var (x, y) = Curve.ToScreen(0.1, 0.9);
        touch.Down(1, 100 + (float)x * 800, (float)y * 600);
        Assert.InRange(touch.Pointer(0).X, 0.0999, 0.1001);
        Assert.InRange(touch.Pointer(0).Y, 0.8999, 0.9001);
    }

    private static uint[] Draw(ScreenFilter filter, uint color, int height = 960)
    {
        int width = height * 4 / 3;
        var surface = SDL_CreateSurface(width + 20, height, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888);
        var renderer = SDL_CreateSoftwareRenderer(surface);
        Assert.True(renderer != null, SDL_GetError());
        var picture = SDL_CreateTexture(renderer, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, 256, 240);
        SDL_SetTextureBlendMode(picture, SDL_BlendMode.SDL_BLENDMODE_NONE);
        var pixels = new uint[256 * 240];
        Array.Fill(pixels, color);
        fixed (uint* data = pixels) SDL_UpdateTexture(picture, null, (nint)data, 256 * 4);
        SDL_RenderClear(renderer);
        using (var drawn = new PictureFilter(renderer)) Assert.True(drawn.Draw(picture, 256, 240, new Area(10, 0, width, height), filter));
        SDL_RenderPresent(renderer);
        var result = new uint[width * height];
        for (int y = 0; y < height; y++) new ReadOnlySpan<uint>((byte*)surface->pixels + y * surface->pitch + 40, width).CopyTo(result.AsSpan(y * width));
        SDL_DestroyRenderer(renderer);
        SDL_DestroySurface(surface);
        return result;
    }

    private static double Green(IEnumerable<uint> pixels) => pixels.Average(p => (int)(p >> 8 & 0xFF));

    [Theory]
    [InlineData(ScreenFilter.Scanlines)]
    [InlineData(ScreenFilter.Crt)]
    [InlineData(ScreenFilter.CurvedCrt)]
    public void There_is_a_dark_gap_between_lines_and_the_picture_keeps_its_brightness(ScreenFilter filter)
    {
        var pixels = Draw(filter, 0xFF808080);
        double Row(int y) => Green(pixels.Skip(y * 1280 + 600).Take(60));
        // Four rows of pixels for every line: the outer two are the gap.
        Assert.True(Row(480) < Row(481) * 0.75 && Row(483) < Row(482) * 0.75, $"{Row(480)} {Row(481)} {Row(482)} {Row(483)}");
        Assert.InRange(Green(Enumerable.Range(470, 40).SelectMany(y => pixels.Skip(y * 1280 + 600).Take(60))), 115, 150);
    }

    [Fact]
    public void Black_stays_black() => Assert.All(Draw(ScreenFilter.Crt, 0xFF000000, 240), p => Assert.Equal(0u, p & 0xFFFFFF));

    [Fact]
    public void Curved_glass_has_black_corners_and_a_picture_up_to_the_middle_of_each_side()
    {
        var pixels = Draw(ScreenFilter.CurvedCrt, 0xFFFFFFFF);
        Assert.Equal(0u, pixels[0] & 0xFFFFFF);
        Assert.Equal(0u, pixels[^1] & 0xFFFFFF);
        Assert.True(Green(pixels.Skip(480 * 1280 + 6).Take(12)) > 60);
        Assert.NotEqual(0u, Draw(ScreenFilter.Crt, 0xFFFFFFFF)[0] & 0xFFFFFF);
    }

    [Fact]
    public void A_window_too_small_for_gaps_gets_no_stripes()
    {
        var (pixels, _) = Tube.Mask(400, 300, 240, ScreenFilter.Scanlines);
        Assert.Single(pixels.Distinct());
    }

    [Fact]
    public void A_recording_gets_the_filter_too_and_the_window_is_left_alone()
    {
        var surface = SDL_CreateSurface(64, 48, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888);
        var renderer = SDL_CreateSoftwareRenderer(surface);
        SDL_Texture* Texture(SDL_TextureAccess access, int width, int height) => SDL_CreateTexture(renderer, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888, access, width, height);
        var (picture, video) = ((nint)Texture(SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, 256, 240), (nint)Texture(SDL_TextureAccess.SDL_TEXTUREACCESS_TARGET, 1280, 960));
        var pixels = new uint[256 * 240];
        Array.Fill(pixels, 0xFF808080);
        fixed (uint* data = pixels) SDL_UpdateTexture((SDL_Texture*)picture, null, (nint)data, 256 * 4);
        SDL_RenderClear(renderer);
        SDL_SetRenderTarget(renderer, (SDL_Texture*)video);
        using (var filter = new PictureFilter(renderer)) Assert.True(filter.Draw((SDL_Texture*)picture, 256, 240, new Area(0, 0, 1280, 960), ScreenFilter.CurvedCrt));
        Assert.True(SDL_GetRenderTarget(renderer) == (SDL_Texture*)video);
        uint Middle(SDL_Surface* of) => ((uint*)((byte*)of->pixels + of->h / 2 * of->pitch))[of->w / 2] & 0xFFFFFF;
        var drawn = SDL_RenderReadPixels(renderer, null);
        Assert.Equal((1280, 960), (drawn->w, drawn->h));
        Assert.NotEqual(0u, Middle(drawn));
        SDL_SetRenderTarget(renderer, null);
        SDL_RenderPresent(renderer);
        Assert.Equal(0u, Middle(surface));
        SDL_DestroySurface(drawn);
        SDL_DestroyRenderer(renderer);
        SDL_DestroySurface(surface);
    }
}
