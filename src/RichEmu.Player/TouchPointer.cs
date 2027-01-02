using RichEmu.Core;

namespace RichEmu.Player;

/// <summary>Turns a finger on the screen into the first player's light gun or stylus.</summary>
public sealed class TouchPointer : IInputState
{
    /// <summary>A tap can begin and end between two frames, so games are shown it for at least this many.</summary>
    private const int ShortestPress = 3;

    private ulong? _finger;
    private bool _pressed;
    private int _framesPressed;
    private double _x = PointerState.None.X, _y = PointerState.None.Y;

    /// <summary>Where the game's picture is on the screen, in the same units as the touches.</summary>
    public Area Picture { get; set; }
    /// <summary>The picture is drawn bulging like a television's glass, so a touch has to be straightened out.</summary>
    public bool Curved { get; set; }

    public bool Button(int player, EmuButton button) => false;
    public (short X, short Y) Stick(int player) => (0, 0);
    public PointerState Pointer(int player) => player == 0 ? new(_x, _y, _pressed) : PointerState.None;

    public void Down(ulong finger, float x, float y)
    {
        if (_finger is not null) return; // other fingers are probably just holding the tablet
        (_finger, _pressed, _framesPressed) = (finger, true, 0);
        Aim(x, y);
    }

    public void Move(ulong finger, float x, float y) { if (finger == _finger) Aim(x, y); }

    public void Up(ulong finger)
    {
        if (finger != _finger) return;
        _finger = null;
        LetGoIfDone();
    }

    /// <summary>Lets go whatever the finger does, such as when the game pauses.</summary>
    public void Release() => (_finger, _pressed) = (null, false);

    /// <summary>Call after each frame the game has run.</summary>
    public void FrameDone()
    {
        if (!_pressed) return;
        _framesPressed++;
        LetGoIfDone();
    }

    private void LetGoIfDone() { if (_finger is null && _framesPressed >= ShortestPress) _pressed = false; }

    // The aim stays where it was after the finger lifts, because light gun games look for the hit a few frames after the shot.
    private void Aim(float x, float y)
    {
        if (Picture.Width <= 0 || Picture.Height <= 0) return;
        (_x, _y) = ((x - Picture.X) / (double)Picture.Width, (y - Picture.Y) / (double)Picture.Height);
        if (Curved) (_x, _y) = Curve.ToPicture(_x, _y);
    }
}
