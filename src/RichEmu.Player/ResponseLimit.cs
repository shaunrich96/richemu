namespace RichEmu.Player;

/// <summary>Showing frames early means running extra ones. This notices when a computer can't keep up, before the game slows down.</summary>
public sealed class ResponseLimit
{
    /// <summary>More would skip visible steps of the movement in most games.</summary>
    public const int Most = 2;
    private const int Window = 120;
    private const double Affordable = 0.7; // of a frame; the rest is for drawing, sound and other programs

    private double _sum;
    private int _frames;

    public int Allowed { get; private set; } = Most;

    /// <param name="share">The time the last frame took to run, as a part of the time it lasts.</param>
    /// <param name="early">How many frames early it was shown.</param>
    /// <returns>True when <see cref="Allowed"/> was just lowered.</returns>
    public bool TooSlow(double share, int early)
    {
        _sum += Math.Min(share, 2); // one long hitch says nothing about the rest
        if (++_frames < Window) return false;
        bool slow = _sum / _frames > Affordable;
        (_sum, _frames) = (0, 0);
        if (slow) Allowed = early - 1;
        return slow;
    }

    /// <summary>The player chose for themselves, so try again.</summary>
    public void Restart() => (Allowed, _sum, _frames) = (Most, 0, 0);
}
