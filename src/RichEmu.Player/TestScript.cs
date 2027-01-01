using System.Globalization;
using RichEmu.Core.Input;

namespace RichEmu.Player;

/// <summary>
/// Plays back button presses for automated checks, from RICHEMU_TEST_SCRIPT. Steps are "time in ms:action", separated by semicolons:
/// "500:down button:South; 600:up button:South; 900:shot menu.png; 1500:unplug; 2000:quit".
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
    public TimeSpan LongestGap { get; private set; }
    public int Updates { get; private set; }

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
                case "down" or "up" when PadInput.TryParse(step.Value, out var input):
                    bool down = step.Action == "down";
                    if (input.Button is { } button) Pad.Set(button, down);
                    else if (input.Axis is { } axis) Pad.Set(axis, down ? input.Direction : 0);
                    else Pad.SetKey(input.KeyName!, down);
                    break;
            }
        }
    }
}
