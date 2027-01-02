using RichEmu.Core;
using RichEmu.Core.Input;
using RichEmu.Core.Storage;
using RichEmu.Native;
using SDL;
using static SDL.SDL3;

namespace RichEmu.Player;

/// <summary>The remapping screens on their own, opened from the library.</summary>
public static unsafe class ControlsHost
{
    public static string? Run(AppPaths paths, bool windowed)
    {
        if (!SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO | SDL_InitFlags.SDL_INIT_GAMEPAD)) return "The display could not be opened. " + SDL_GetError();
        try
        {
            var flags = SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY | SDL_WindowFlags.SDL_WINDOW_RESIZABLE | (windowed ? 0 : SDL_WindowFlags.SDL_WINDOW_FULLSCREEN);
            var window = SDL_CreateWindow("RichEMU controls", 1280, 720, flags);
            var renderer = window == null ? null : SDL_CreateRenderer(window, (byte*)null);
            if (renderer == null) return "The controls window could not be opened. " + SDL_GetError();
            SDL_SetRenderVSync(renderer, 1);

            using var pads = new PadManager();
            using var overlay = new Overlay { Touch = PlayerHost.TouchControls };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var script = TestScript.FromEnvironment();
            var menu = new Menu();
            var navigator = new MenuNavigator();
            var touch = new MenuTouch(menu, overlay);
            var toasts = new List<Toast>();
            var controls = new ControlsMenu(new MappingStore(paths.Controls), pads, menu, navigator, script,
                (title, text) => toasts.Add(new Toast(title, text, null, clock.Elapsed + TimeSpan.FromSeconds(4))));
            menu.Open(() => new MenuPage("Controls", [.. Enum.GetValues<SystemId>().Where(CoreFactory.Available).Select(system => new MenuItem(ControlNames.Of(system))
            {
                Select = () => { controls.System = system; menu.Open(controls.Page); },
            })]) { Hint = "Choose a console     B Close" });

            SDL_Texture* texture = null;
            (int, int) size = default;
            bool quit = false;
            while (!quit && menu.IsOpen)
            {
                SDL_Event e;
                while (SDL_PollEvent(&e)) { if (e.Type is SDL_EventType.SDL_EVENT_QUIT or SDL_EventType.SDL_EVENT_WINDOW_CLOSE_REQUESTED) quit = true;
                    if (e.Type == SDL_EventType.SDL_EVENT_KEY_DOWN && e.key.scancode == SDL_Scancode.SDL_SCANCODE_AC_BACK && !controls.Waiting) menu.Handle(MenuCommand.Back);
                    if (PlayerHost.TouchControls && !controls.Waiting && menu.IsOpen) touch.Handle(e);
                    pads.Handle(e);
                }
                if (!menu.IsOpen) break;
                pads.Read();
                var now = clock.Elapsed;
                script?.Update(now);
                if (script?.Quit == true) break;
                RawPad[] all = [.. pads.Pads.Select(p => p.Raw), pads.Keyboard, .. script is null ? [] : new[] { script.Pad }];
                if (!controls.Update(all, now))
                    foreach (var command in navigator.Update(all, now)) { menu.Handle(command); if (!menu.IsOpen || controls.Waiting) break; }
                toasts.RemoveAll(t => now >= t.Until);

                int width, height;
                SDL_GetWindowSizeInPixels(window, &width, &height);
                overlay.Draw(width, height, null, menu.Page, controls.Waiting ? controls.Prompt : null, "Wait five seconds to cancel",
                    toasts, [.. all.SelectMany(p => p.Pressed()).Distinct()]);
                if (size != (overlay.Width, overlay.Height))
                {
                    if (texture != null) SDL_DestroyTexture(texture);
                    texture = SDL_CreateTexture(renderer, SDL_PixelFormat.SDL_PIXELFORMAT_ARGB8888, SDL_TextureAccess.SDL_TEXTUREACCESS_STREAMING, overlay.Width, overlay.Height);
                    SDL_SetTextureBlendMode(texture, SDL_BlendMode.SDL_BLENDMODE_BLEND_PREMULTIPLIED);
                    size = (overlay.Width, overlay.Height);
                }
                SDL_UpdateTexture(texture, null, overlay.Pixels, overlay.RowBytes);
                SDL_SetRenderDrawColor(renderer, 0, 0, 0, 255);
                SDL_RenderClear(renderer);
                SDL_RenderTexture(renderer, texture, null, null);
                if (script?.Shot is { } file) PlayerHost.SaveScreen(renderer, file);
                SDL_RenderPresent(renderer);
            }
            SDL_DestroyRenderer(renderer);
            SDL_DestroyWindow(window);
            return null;
        }
        finally { SDL_Quit(); }
    }
}
