using RichEmu.Core;

namespace RichEmu.Player;

public enum TouchKind { Button, DPad, Stick, RightStick, Menu }

/// <summary>One control drawn on the screen. Places and sizes are in pixels.</summary>
public sealed record TouchControl(TouchKind Kind, EmuButton Button, string Label, float X, float Y, float Width, float Height)
{
    public bool IsRound => Width == Height;
    /// <summary>How far outside its middle a touch is, where 1 is its edge.</summary>
    public float Distance(float x, float y)
    {
        float dx = Math.Abs(x - X), dy = Math.Abs(y - Y);
        return IsRound ? MathF.Sqrt(dx * dx + dy * dy) / (Width / 2) : Math.Max(dx / (Width / 2), dy / (Height / 2));
    }
}

/// <summary>A console's controller on a touchscreen, for the first player.</summary>
public sealed class TouchPad(SystemId system) : IInputState
{
    /// <summary>A tap can begin and end between two frames, so games are shown it for at least this many.</summary>
    private const int ShortestPress = 2;
    /// <summary>Fingers are less precise than the eye: this much around a control still counts.</summary>
    private const float Reach = 1.3f;

    private sealed class Finger { public TouchControl? Held; public float X, Y; public TouchControl[] On = []; }

    private readonly Dictionary<ulong, Finger> _fingers = [];
    private readonly int[] _shown = new int[Enum.GetValues<EmuButton>().Length];
    private (int, int, Area, float) _layoutFor;

    public IReadOnlyList<TouchControl> Controls { get; private set; } = [];
    /// <summary>Where the game's picture goes: the whole screen, or the part above the buttons if the screen is upright.</summary>
    public Area Picture { get; private set; }
    /// <summary>The size of one unit of the layout, in pixels.</summary>
    public float Unit { get; private set; } = 1;
    /// <summary>Goes up whenever the controls move.</summary>
    public int Version { get; private set; }
    /// <summary>Hidden while a real controller is used.</summary>
    public bool Visible { get; set; } = true;
    /// <summary>Called when a finger presses something new, so the phone can answer with a small buzz.</summary>
    public static Action? Pressed { get; set; }

    // ---- where everything goes

    /// <param name="safe">The part of the screen without cameras and rounded corners.</param>
    /// <param name="density">Pixels per unit of 1/160 inch, so that buttons fit thumbs on every screen.</param>
    public void Layout(int width, int height, Area safe, float density)
    {
        if (_layoutFor == (width, height, safe, density)) return;
        _layoutFor = (width, height, safe, density);
        Release();
        Version++;
        bool upright = safe.Height > safe.Width * 1.1f;
        float u = Unit = Math.Min(upright ? safe.Width / 400 : Math.Min(safe.Height / 390, safe.Width / 720), 1.25f * density);
        float h = upright ? Math.Min(340, safe.Height / u * 0.6f) : safe.Height / u, w = safe.Width / u, top = safe.Y + safe.Height - h * u;
        Picture = upright ? new Area(0, safe.Y, width, top - safe.Y) : new Area(0, 0, width, height);

        var controls = new List<TouchControl>();
        void Add(TouchKind kind, EmuButton button, string label, float x, float y, float size, float tall = 0) =>
            controls.Add(new(kind, button, label, safe.X + x * u, top + y * u, size * u, (tall > 0 ? tall : size) * u));
        void Round(EmuButton button, string label, float x, float y, float size) => Add(TouchKind.Button, button, label, x, y, size);

        bool stickFirst = system is SystemId.N64 or SystemId.Dreamcast or SystemId.GameCube or SystemId.Xbox;
        bool hasStick = stickFirst || system is SystemId.Psp or SystemId.Ps1 or SystemId.Ps2 or SystemId.Ps3 or SystemId.Vita;
        bool hasRightStick = system is SystemId.GameCube or SystemId.Ps1 or SystemId.Ps2 or SystemId.Ps3 or SystemId.Vita or SystemId.Xbox;
        float side = upright ? 84 : 100, main = h - (upright ? 172 : hasStick || hasRightStick ? 178 : 124);
        float lower = upright ? 146 : 200, low = h - (upright ? 54 : 62);

        Add(stickFirst ? TouchKind.Stick : TouchKind.DPad, default, "", side, main, stickFirst ? 118 : 138);
        if (hasStick) Add(stickFirst ? TouchKind.DPad : TouchKind.Stick, default, "", lower, low, 92);
        if (hasRightStick) Add(TouchKind.RightStick, default, system == SystemId.GameCube ? "C" : "", w - lower, low, 84);

        float x = w - side, y = main;
        void Diamond(EmuButton north, EmuButton west, EmuButton east, EmuButton south, string labels)
        {
            string[] names = labels.Split(' ');
            Round(north, names[0], x, y - 47, 54); Round(west, names[1], x - 47, y, 54); Round(east, names[2], x + 47, y, 54); Round(south, names[3], x, y + 47, 54);
        }
        switch (system)
        {
            case SystemId.Snes or SystemId.Ds: Diamond(EmuButton.X, EmuButton.Y, EmuButton.A, EmuButton.B, "X Y A B"); break;
            case SystemId.Dreamcast or SystemId.Xbox: Diamond(EmuButton.Y, EmuButton.X, EmuButton.B, EmuButton.A, "Y X B A"); break;
            case SystemId.Psp or SystemId.Ps1 or SystemId.Ps2 or SystemId.Ps3 or SystemId.Vita:
                Diamond(EmuButton.Triangle, EmuButton.Square, EmuButton.Circle, EmuButton.Cross, "Triangle Square Circle Cross"); break;
            case SystemId.Genesis or SystemId.Saturn:
                x -= 4; // two rows that rise to the right, as on the controller
                Round(EmuButton.A, "A", x - 56, y + 40, 52); Round(EmuButton.B, "B", x, y + 28, 52); Round(EmuButton.C, "C", x + 56, y + 16, 52);
                Round(EmuButton.X, "X", x - 56, y - 20, 46); Round(EmuButton.Y, "Y", x, y - 32, 46); Round(EmuButton.Z, "Z", x + 56, y - 44, 46);
                break;
            case SystemId.N64:
                Round(EmuButton.A, "A", x + 2, y + 44, 58); Round(EmuButton.B, "B", x - 54, y + 10, 54);
                Round(EmuButton.CUp, "Up", x + 32, y - 76, 36); Round(EmuButton.CDown, "Down", x + 32, y - 16, 36);
                Round(EmuButton.CLeft, "Left", x + 1, y - 46, 36); Round(EmuButton.CRight, "Right", x + 63, y - 46, 36);
                break;
            case SystemId.GameCube:
                Round(EmuButton.A, "A", x, y + 6, 68); Round(EmuButton.B, "B", x - 56, y + 30, 44); Round(EmuButton.X, "X", x + 58, y, 48); Round(EmuButton.Y, "Y", x - 6, y - 54, 48);
                break;
            default: Round(EmuButton.A, "A", x + 36, y - 14, 70); Round(EmuButton.B, "B", x - 42, y + 18, 70); break;
        }

        float line = upright ? 24 : 32;
        void Shoulder(EmuButton button, string label, bool left, bool second) =>
            Add(TouchKind.Button, button, label, left ? second ? 108 : 42 : w - (second ? 108 : 42), line, 60, 40);
        if (system is SystemId.N64) { Shoulder(EmuButton.Z, "Z", true, false); Shoulder(EmuButton.L, "L", true, true); Shoulder(EmuButton.R, "R", false, false); }
        else if (system is not (SystemId.Nes or SystemId.GameBoy or SystemId.GameBoyColor or SystemId.Genesis))
        {
            Shoulder(EmuButton.L, system is SystemId.Ps1 or SystemId.Ps2 or SystemId.Ps3 ? "L1" : "L", true, false);
            Shoulder(EmuButton.R, system is SystemId.Ps1 or SystemId.Ps2 or SystemId.Ps3 ? "R1" : "R", false, false);
            if (system is SystemId.Ps1 or SystemId.Ps2 or SystemId.Ps3 or SystemId.Vita or SystemId.Xbox) { Shoulder(EmuButton.L2, "L2", true, true); Shoulder(EmuButton.R2, "R2", false, true); }
            if (system is SystemId.GameCube) Shoulder(EmuButton.Z, "Z", false, true);
        }

        float middle = w / 2, small = upright ? line : h - 22;
        bool two = system is not (SystemId.N64 or SystemId.Saturn or SystemId.Dreamcast or SystemId.GameCube);
        if (two) Add(TouchKind.Button, system == SystemId.Genesis ? EmuButton.Mode : EmuButton.Select, system == SystemId.Genesis ? "Mode" : "Select", middle - 28, small, 50, 30);
        Add(TouchKind.Button, EmuButton.Start, "Start", middle + (two ? 28 : 0), small, 50, 30);
        Add(TouchKind.Menu, default, "", middle, upright ? main : 22, 40, 36);
        Controls = controls;
    }

    // ---- fingers

    /// <summary>Returns false if nothing is there, so the finger may mean something to the game's own screen.</summary>
    /// <param name="menu">Set if the finger is on the button that pauses.</param>
    public bool Down(ulong id, float x, float y, out bool menu)
    {
        menu = false;
        var nearest = Controls.Where(c => c.Distance(x, y) <= Reach).MinBy(c => c.Distance(x, y));
        if (nearest is null) return false;
        if (nearest.Kind == TouchKind.Menu) { menu = true; Pressed?.Invoke(); return true; }
        var finger = _fingers[id] = new Finger { Held = nearest.Kind == TouchKind.Button ? null : nearest };
        Place(finger, x, y, first: true);
        Pressed?.Invoke();
        return true;
    }

    public bool Move(ulong id, float x, float y)
    {
        if (!_fingers.TryGetValue(id, out var finger)) return false;
        var before = finger.On;
        Place(finger, x, y, first: false);
        if (finger.On.Except(before).Any()) Pressed?.Invoke();
        return true;
    }

    public bool Up(ulong id) => _fingers.Remove(id);

    public void Release() { _fingers.Clear(); Array.Clear(_shown); }

    /// <summary>Call after each frame the game has run.</summary>
    public void FrameDone() { for (int i = 0; i < _shown.Length; i++) if (_shown[i] > 0) _shown[i]--; }

    private void Place(Finger finger, float x, float y, bool first)
    {
        (finger.X, finger.Y) = (x, y);
        if (finger.Held is null)
        {
            // A thumb can slide from one button to the next, or rest on two at once.
            var on = Controls.Where(c => c.Kind == TouchKind.Button && c.Distance(x, y) <= (first ? 1.15f : 1.1f)).ToArray();
            if (on.Length == 0) on = [.. Controls.Where(c => c.Kind == TouchKind.Button && c.Distance(x, y) <= Reach).OrderBy(c => c.Distance(x, y)).Take(1)];
            finger.On = on;
            foreach (var control in on) _shown[(int)control.Button] = ShortestPress;
        }
        else if (finger.Held.Kind == TouchKind.DPad)
            foreach (var button in Directions(finger)) _shown[(int)button] = ShortestPress;
    }

    private static (float X, float Y) Offset(Finger finger)
    {
        float x = (finger.X - finger.Held!.X) / (finger.Held.Width / 2), y = (finger.Y - finger.Held.Y) / (finger.Held.Height / 2);
        float length = MathF.Sqrt(x * x + y * y);
        return length > 1 ? (x / length, y / length) : (x, y);
    }

    private static IEnumerable<EmuButton> Directions(Finger finger)
    {
        var (x, y) = Offset(finger);
        float length = MathF.Sqrt(x * x + y * y);
        if (length < 0.2f) yield break;
        if (x < -0.42f * length) yield return EmuButton.Left;
        if (x > 0.42f * length) yield return EmuButton.Right;
        if (y < -0.42f * length) yield return EmuButton.Up;
        if (y > 0.42f * length) yield return EmuButton.Down;
    }

    /// <summary>How far a stick is pushed: -1..1, right and down positive.</summary>
    public (float X, float Y) Pushed(TouchKind stick)
    {
        foreach (var finger in _fingers.Values) if (finger.Held?.Kind == stick) return Offset(finger);
        return (0, 0);
    }

    public bool Button(int player, EmuButton button) => player == 0 && (_shown[(int)button] > 0
        || _fingers.Values.Any(f => f.Held is null ? f.On.Any(c => c.Button == button) : f.Held.Kind == TouchKind.DPad && Directions(f).Contains(button)));

    private static short ToShort(float value) => (short)Math.Round(Math.Clamp(value * 1.1f, -1, 1) * 32767);
    public (short X, short Y) Stick(int player) { var (x, y) = player == 0 ? Pushed(TouchKind.Stick) : default; return (ToShort(x), ToShort(y)); }
    public short Axis(int player, EmuAxis axis) => player != 0 ? (short)0 : axis switch
    {
        EmuAxis.RightX => ToShort(Pushed(TouchKind.RightStick).X), EmuAxis.RightY => ToShort(Pushed(TouchKind.RightStick).Y),
        EmuAxis.LeftTrigger => Button(0, EmuButton.L) ? short.MaxValue : (short)0, _ => Button(0, EmuButton.R) ? short.MaxValue : (short)0,
    };
}
