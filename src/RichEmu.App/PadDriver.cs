using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RichEmu.Core.Input;
using RichEmu.Player;
using SDL;
using static SDL.SDL3;

namespace RichEmu.App;

/// <summary>Lets a controller work the library by pressing the matching keys.</summary>
public sealed unsafe class PadDriver : IDisposable
{
    private readonly TopLevel _window;
    private readonly PadManager _pads = new();
    private readonly MenuNavigator _navigator = new();
    private readonly DispatcherTimer _timer;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private bool _wasActive;
    public string? PadName => _pads.Pads.FirstOrDefault()?.Name;
    public event Action? PadsChanged;

    public PadDriver(TopLevel window)
    {
        _window = window;
        // The library has no SDL window of its own, so SDL has to be told to keep listening.
        SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
        SDL_Init(SDL_InitFlags.SDL_INIT_GAMEPAD);
        _pads.Connected += _ => PadsChanged?.Invoke();
        _pads.Disconnected += _ => PadsChanged?.Invoke();
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) => Poll());
        _timer.Start();
    }

    private void Poll()
    {
        SDL_Event e;
        while (SDL_PollEvent(&e)) _pads.Handle(e);
        _pads.Read();
        // While a game is in front, its buttons must not also move things here.
        if (_window is Window { IsActive: false }) { _wasActive = false; return; }
        if (!_wasActive) { _wasActive = true; _navigator.Restart(); }
        foreach (var command in _navigator.Update([.. _pads.Pads.Select(p => p.Raw)], _clock.Elapsed))
            Press(_window, command switch
            {
                MenuCommand.Up => Key.Up, MenuCommand.Down => Key.Down, MenuCommand.Left => Key.Left, MenuCommand.Right => Key.Right,
                MenuCommand.Accept => Key.Enter, MenuCommand.Back => Key.Escape, MenuCommand.Alternate => Key.F, _ => Key.None,
            });
    }

    public static void Press(TopLevel window, Key key)
    {
        var target = window.FocusManager?.GetFocusedElement() as Interactive ?? window;
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = target });
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, Source = target });
    }

    public void Dispose() { _timer.Stop(); _pads.Dispose(); SDL_Quit(); }
}
