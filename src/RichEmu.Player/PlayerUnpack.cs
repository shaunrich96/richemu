using System.Diagnostics;
using RichEmu.Core;
using RichEmu.Library;
using SDL;
using static SDL.SDL3;

namespace RichEmu.Player;

public sealed unsafe partial class PlayerHost
{
    /// <summary>Unpacks a disc that is kept in a .7z or .zip, and shows how far along it is. Closing the window or Escape stops it.</summary>
    private static string Unpack(PlayRequest request, string path, string id)
    {
        SDL_Window* window = null;
        SDL_Renderer* renderer = null;
        using var stop = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        var drawn = TimeSpan.FromSeconds(-1);
        List<SDL_Event> later = []; // controllers that came or went; a game that is waiting wants to know

        void Show(double done)
        {
            if (clock.Elapsed - drawn < TimeSpan.FromMilliseconds(33)) return;
            drawn = clock.Elapsed;
            if (window == null)
            {
                window = SDL_CreateWindow(request.Game.Title, 1280, 720, request.Windowed ? 0 : SDL_WindowFlags.SDL_WINDOW_FULLSCREEN);
                if (window != null) renderer = SDL_CreateRenderer(window, (byte*)null);
                SDL_HideCursor();
            }
            SDL_Event e;
            while (SDL_PollEvent(&e))
            {
                if (e.Type is SDL_EventType.SDL_EVENT_GAMEPAD_ADDED or SDL_EventType.SDL_EVENT_GAMEPAD_REMOVED) later.Add(e);
                if (e.Type is SDL_EventType.SDL_EVENT_QUIT or SDL_EventType.SDL_EVENT_WINDOW_CLOSE_REQUESTED || e.Type == SDL_EventType.SDL_EVENT_KEY_DOWN && e.key.key == SDL_Keycode.SDLK_ESCAPE) stop.Cancel();
            }
            if (renderer == null) return;
            int width, height;
            SDL_GetCurrentRenderOutputSize(renderer, &width, &height);
            SDL_SetRenderDrawColor(renderer, 0, 0, 0, 255);
            SDL_RenderClear(renderer);
            var color = Logo.Color;
            SDL_SetRenderDrawColor(renderer, (byte)(color >> 16), (byte)(color >> 8), (byte)color, 255);
            // A row of blocks, the way a console of the time would have shown it.
            const int blocks = 24;
            float unit = MathF.Max(1, MathF.Floor(width / 400f)), block = 8 * unit, left = (width - blocks * block) / 2, top = height / 2f;
            var outline = new SDL_FRect { x = left - 2 * unit, y = top - 2 * unit, w = blocks * block + 3 * unit, h = block + 3 * unit };
            SDL_RenderRect(renderer, &outline);
            for (int i = 0; i < (int)(done * blocks); i++)
            {
                var full = new SDL_FRect { x = left + i * block, y = top, w = block - unit, h = block - unit };
                SDL_RenderFillRect(renderer, &full);
            }
            SDL_SetRenderScale(renderer, 2 * unit, 2 * unit);
            const string text = "UNPACKING";
            SDL_RenderDebugText(renderer, (width / (2 * unit) - text.Length * 8) / 2, top / (2 * unit) - 16, text);
            SDL_SetRenderScale(renderer, 1, 1);
            SDL_RenderPresent(renderer);
        }

        try { return PackedGames.Ready(path, request.Game.System, id, request.Paths.Cache, Show, stop.Token); }
        finally
        {
            if (renderer != null) SDL_DestroyRenderer(renderer);
            if (window != null) { SDL_DestroyWindow(window); SDL_ShowCursor(); }
            foreach (var missed in later) { var e = missed; SDL_PushEvent(&e); }
        }
    }

    /// <summary>The file of another disc, unpacked if needed, for when it is put in during a game.</summary>
    private string ReadyDisc(Disc disc)
    {
        try { return Unpack(_request, disc.Path, disc.GameId); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { throw new EmulationException(e.Message); }
        finally { if (!_request.Windowed) SDL_HideCursor(); }
    }
}
