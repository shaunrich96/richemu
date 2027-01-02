using SDL;

namespace RichEmu.Player;

/// <summary>Lets a finger work the menus: a tap chooses, a drag scrolls.</summary>
public sealed class MenuTouch(Menu menu, Overlay overlay)
{
    private SDL_FingerID? _finger;
    private float _startY;
    private int _startFirst;
    private bool _scrolling;

    public void Release() => _finger = null;

    public void Handle(in SDL_Event e)
    {
        var touch = e.tfinger; // places are fractions of the window
        switch (e.Type)
        {
            case SDL_EventType.SDL_EVENT_FINGER_DOWN when _finger is null:
                (_finger, _startY, _startFirst, _scrolling) = (touch.fingerID, touch.y, overlay.Rows.First, false);
                break;
            case SDL_EventType.SDL_EVENT_FINGER_MOTION when touch.fingerID == _finger && menu.Page is { } page && overlay.Rows.Row > 0:
                float rows = (_startY - touch.y) / overlay.Rows.Row;
                if (Math.Abs(rows) > 0.35f) _scrolling = true;
                if (_scrolling && page.Items.Count > overlay.Rows.Visible) menu.Scroll(Math.Clamp(_startFirst + (int)MathF.Round(rows), 0, page.Items.Count - overlay.Rows.Visible));
                break;
            case SDL_EventType.SDL_EVENT_FINGER_UP when touch.fingerID == _finger:
                _finger = null;
                if (_scrolling || overlay.At(touch.x, touch.y) is not { } spot) break;
                TouchPad.Pressed?.Invoke();
                if (spot.Item == Overlay.BackSpot) menu.Handle(MenuCommand.Back);
                else { menu.Scroll(overlay.Rows.First); menu.Tap(spot.Item, spot.Side); }
                break;
            case SDL_EventType.SDL_EVENT_FINGER_CANCELED: _finger = null; break;
        }
    }
}
