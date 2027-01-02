namespace RichEmu.Core.Input;

/// <summary>Turns what is physically pressed into what the console sees.</summary>
public sealed class InputMapper(Func<int, MappingProfile> profiles) : IInputState
{
    public const int Players = 4;
    private static readonly TimeSpan PauseHold = TimeSpan.FromSeconds(0.5);
    private const double TurboPeriod = 1 / 14.0;
    private static readonly EmuControl[] Controls = Enum.GetValues<EmuControl>();

    private sealed class State
    {
        public readonly bool[] Buttons = new bool[Controls.Length];
        public readonly TimeSpan?[] HeldSince = new TimeSpan?[Controls.Length];
        public (short X, short Y) Stick;
        public readonly short[] Axes = new short[Enum.GetValues<EmuAxis>().Length];
        public TimeSpan? PauseSince;
        public bool PauseFired, GuideWasDown, IgnorePauseButtons;
    }

    private readonly State[] _states = [.. Enumerable.Range(0, Players).Select(_ => new State())];

    /// <summary>True for the one update in which the pause menu should open.</summary>
    public bool PauseRequested { get; private set; }

    public bool Button(int player, EmuButton button) => _states[player].Buttons[(int)button];
    public (short X, short Y) Stick(int player) => _states[player].Stick;
    public short Axis(int player, EmuAxis axis) => _states[player].Axes[(int)axis];

    /// <summary>Call once at the start of each frame, before any player's update.</summary>
    public void BeginFrame() => PauseRequested = false;

    /// <summary>Call once per frame for each connected player.</summary>
    public void Update(int player, RawPad pad, TimeSpan now)
    {
        var state = _states[player];
        var profile = profiles(player);
        var settings = profile.Settings;

        float Amount(PadInput input) => input.Axis switch
        {
            PadAxis.LeftX or PadAxis.LeftY => StickAmount(pad, input, PadAxis.LeftX, settings.LeftDeadZone, settings.LeftSensitivity, settings.InvertLeftX, settings.InvertLeftY),
            PadAxis.RightX or PadAxis.RightY => StickAmount(pad, input, PadAxis.RightX, settings.RightDeadZone, settings.RightSensitivity, settings.InvertRightX, settings.InvertRightY),
            _ => pad.Amount(input),
        };
        bool IsDown(PadInput input)
        {
            float amount = Amount(input);
            return input.Axis is PadAxis.LeftTrigger or PadAxis.RightTrigger ? amount >= settings.TriggerThreshold : amount >= 0.5f;
        }

        state.IgnorePauseButtons &= settings.PauseChord.Any(IsDown);

        foreach (var control in Controls)
        {
            int index = (int)control;
            bool down = profile[control].Any(input => IsDown(input) && !(state.IgnorePauseButtons && settings.PauseChord.Contains(input)));
            state.HeldSince[index] = down ? state.HeldSince[index] ?? now : null;
            if (down && settings.Turbo.Contains(control))
                down = (now - state.HeldSince[index]!.Value).TotalSeconds % TurboPeriod < TurboPeriod / 2;
            state.Buttons[index] = down;
        }

        float Direction(EmuControl control) => profile[control].Select(Amount).DefaultIfEmpty(0).Max();
        state.Stick = (ToShort(Direction(EmuControl.StickRight) - Direction(EmuControl.StickLeft)),
                       ToShort(Direction(EmuControl.StickDown) - Direction(EmuControl.StickUp)));
        state.Axes[(int)EmuAxis.RightX] = ToShort(Direction(EmuControl.RightStickRight) - Direction(EmuControl.RightStickLeft));
        state.Axes[(int)EmuAxis.RightY] = ToShort(Direction(EmuControl.RightStickDown) - Direction(EmuControl.RightStickUp));
        state.Axes[(int)EmuAxis.LeftTrigger] = ToShort(Direction(EmuControl.L));
        state.Axes[(int)EmuAxis.RightTrigger] = ToShort(Direction(EmuControl.R));

        // A single key or button pauses at once, and so do Back and Start. Any other combination must be held, as games may use it too.
        bool atOnce = settings.PauseChord.Count == 1 || settings.PauseChord.ToHashSet().SetEquals(new PadSettings().PauseChord);
        UpdatePause(state, settings.PauseChord.All(IsDown), atOnce ? TimeSpan.Zero : PauseHold, pad[PadButton.Guide], now);
    }

    /// <summary>The controller was unplugged: let go of everything and pause.</summary>
    public void Disconnect(int player)
    {
        _states[player] = new State();
        PauseRequested = true;
    }

    /// <summary>The menu was closed: whatever is still held from closing it must not open it again or reach the game.</summary>
    public void Resume()
    {
        foreach (var state in _states) state.PauseFired = state.GuideWasDown = state.IgnorePauseButtons = true;
    }

    private void UpdatePause(State state, bool chord, TimeSpan hold, bool guide, TimeSpan now)
    {
        if (guide && !state.GuideWasDown) PauseRequested = true;
        state.GuideWasDown = guide;
        if (!chord) { state.PauseSince = null; state.PauseFired = false; return; }
        state.PauseSince ??= now;
        if (state.PauseFired || now - state.PauseSince < hold) return;
        state.PauseFired = true;
        PauseRequested = true;
    }

    /// <summary>Applies a round dead zone, so diagonals feel the same as straight pushes.</summary>
    private static float StickAmount(RawPad pad, PadInput input, PadAxis xAxis, float deadZone, float sensitivity, bool invertX, bool invertY)
    {
        float x = pad[xAxis], y = pad[xAxis + 1];
        float length = MathF.Sqrt(x * x + y * y);
        if (length <= deadZone || length == 0) return 0;
        float scale = Math.Min(1f, (length - deadZone) / (1f - deadZone) * sensitivity) / length;
        float value = input.Axis == xAxis ? x * (invertX ? -1 : 1) : y * (invertY ? -1 : 1);
        return Math.Clamp(value * scale * input.Direction, 0f, 1f);
    }

    private static short ToShort(float value) => (short)Math.Round(Math.Clamp(value, -1f, 1f) * 32767);
}

/// <summary>Several inputs acting as one, such as a controller and the keyboard for the same player.</summary>
public sealed class CombinedInput(params IInputState[] sources) : IInputState
{
    public bool Button(int player, EmuButton button) => sources.Any(s => s.Button(player, button));
    public (short X, short Y) Stick(int player) => sources.Select(s => s.Stick(player)).MaxBy(p => p.X * (long)p.X + p.Y * (long)p.Y);
    public short Axis(int player, EmuAxis axis) => sources.Select(s => s.Axis(player, axis)).MaxBy(v => Math.Abs((int)v));
    public PointerState Pointer(int player) => sources.Select(s => s.Pointer(player)).FirstOrDefault(p => p != PointerState.None, PointerState.None);
}
