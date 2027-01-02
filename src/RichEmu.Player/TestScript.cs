using System.Globalization;
using RichEmu.Core.Input;
using SDL;
using static SDL.SDL3;

namespace RichEmu.Player;

/// <summary>
/// Plays back button presses for automated checks, from RICHEMU_TEST_SCRIPT. Steps are "time in ms:action", separated by semicolons:
/// "500:down button:South; 600:up button:South; 900:shot menu.png; 1500:unplug; 2000:quit".
/// "500:press F9" is a key that belongs to RichEMU rather than the game.
/// "500:touch 0.5 0.25; 600:lift" is a finger on the screen, placed as fractions of the window.
/// </summary>
public sealed class TestScript
{
    private readonly Queue<(int At, string Action, string Value)> _steps = new();
    public RawPad Pad { get; } = new();
    public string? Shot { get; private set; }
    public bool Quit { get; private set; }
    /// <summary>"900:expect menu" or "900:expect game": what should be on screen at that moment.</summary>
    public string? Expected { get; private set; }
    private TimeSpan _last;

    /// <summary>RICHEMU_TEST_SIZE, such as "411x850", shows on a computer how things look on a phone.</summary>
    public static (int Width, int Height)? WindowSize { get; } = Environment.GetEnvironmentVariable("RICHEMU_TEST_SIZE")?.Split('x') is [var w, var h] ? (int.Parse(w), int.Parse(h)) : null;
    public TimeSpan LongestGap { get; private set; }
    public int Updates { get; private set; }

    /// <summary>Tells an automated check how it went. A game started by the library has no console, so the result can also go to a file.</summary>
    public static void Report(string text)
    {
        Console.Error.WriteLine(text);
        if (Environment.GetEnvironmentVariable("RICHEMU_TEST_REPORT") is { Length: > 0 } file) File.AppendAllText(file, text + "\n");
    }

    public static TestScript? FromEnvironment()
    {
        string? text = Environment.GetEnvironmentVariable("RICHEMU_TEST_SCRIPT");
        if (string.IsNullOrWhiteSpace(text)) return null;
        var script = new TestScript();
        foreach (string step in text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = step.IndexOf(':');
            string[] parts = step[(colon + 1)..].Split(' ', 2, StringSplitOptions.TrimEntries);
            script._steps.Enqueue((int.Parse(step[..colon], CultureInfo.InvariantCulture), parts[0], parts.Length > 1 ? parts[1] : ""));
        }
        return script;
    }

    public void Update(TimeSpan now)
    {
        Shot = null;
        Expected = null;
        if (Updates++ > 0 && now - _last > LongestGap) LongestGap = now - _last;
        _last = now;
        // At most one picture per frame, so each step is seen on screen before the next one.
        while (Shot is null && Expected is null && _steps.TryPeek(out var step) && now.TotalMilliseconds >= step.At)
        {
            _steps.Dequeue();
            switch (step.Action)
            {
                case "shot": Shot = step.Value; break;
                case "expect": Expected = step.Value; break;
                case "quit": Quit = true; break;
                case "touch":
                    string[] spot = step.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    Finger(SDL_EventType.SDL_EVENT_FINGER_DOWN, float.Parse(spot[0], CultureInfo.InvariantCulture), float.Parse(spot[1], CultureInfo.InvariantCulture));
                    break;
                case "press": Press(Enum.Parse<SDL_Scancode>("SDL_SCANCODE_" + step.Value)); break;
                case "lift": Finger(SDL_EventType.SDL_EVENT_FINGER_UP, 0, 0); break;
                case "down" or "up" when PadInput.TryParse(step.Value, out var input):
                    bool down = step.Action == "down";
                    if (input.Button is { } button) Pad.Set(button, down);
                    else if (input.Axis is { } axis) Pad.Set(axis, down ? input.Direction : 0);
                    else Pad.SetKey(input.KeyName!, down);
                    break;
            }
        }
    }

    private static unsafe void Press(SDL_Scancode key)
    {
        foreach (bool down in new[] { true, false })
        {
            var e = new SDL_Event { key = new SDL_KeyboardEvent { type = down ? SDL_EventType.SDL_EVENT_KEY_DOWN : SDL_EventType.SDL_EVENT_KEY_UP, scancode = key, down = down } };
            SDL_PushEvent(&e);
        }
    }

    /// <summary>Goes through SDL's own queue, so the player handles it exactly like a real touchscreen.</summary>
    private static unsafe void Finger(SDL_EventType type, float x, float y)
    {
        var e = new SDL_Event { tfinger = new SDL_TouchFingerEvent { type = type, touchID = (SDL_TouchID)1, fingerID = (SDL_FingerID)1, x = x, y = y } };
        SDL_PushEvent(&e);
    }
}
