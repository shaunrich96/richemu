using System.Diagnostics;
using RichEmu.Coop;

namespace RichEmu.Player;

/// <summary>Playing one game together with people on other devices.</summary>
public sealed partial class PlayerHost
{
    private bool _goodbyeShown;

    private string CoopReport => _coop is null ? "" : $"; together: player {_coop.Player + 1}, {_coop.FramesRun} frames, {_coop.Matches} matches, {_coop.Repairs} repairs, delay {_coop.Delay}";

    private void UpdateCoop(TimeSpan now)
    {
        if (_coop is null) return;
        _coop.Poll(now);
        _coop.SetPaused(_menu.IsOpen || _controls.Waiting);
        if (_coop.Ended is null) return;
        if (_script is not null) { _quit = true; return; }
        if (!_goodbyeShown) _menu.Close();
        _goodbyeShown = true;
        if (!_menu.IsOpen && !_controls.Waiting) Pause(); // there is nothing to go back to
    }

    /// <summary>Runs the next frame if the others' input is here. If it is only just late, a short wait beats losing a whole screen update.</summary>
    private bool RunTogether()
    {
        var mine = PlayerInput.Read(_input, 0);
        long started = Stopwatch.GetTimestamp();
        while (!_coop!.TryRunFrame(mine))
        {
            if (_coop.WaitingFor is not null || _coop.Ended is not null || Stopwatch.GetElapsedTime(started) > TimeSpan.FromMilliseconds(4)) return false;
            Thread.Sleep(1);
            _coop.Poll(_clock.Elapsed);
        }
        return true;
    }

    private MenuPage EndedPage() => new(_coop!.Ended!, [new("Back to the library") { Select = () => _quit = true }]) { Hint = "Your own progress in this game hasn't changed." };

    /// <summary>The pause menu in someone else's game. Saving, loading and restarting belong to the host.</summary>
    private MenuPage VisitorPage() => _coop!.Ended is not null ? EndedPage() : new("Paused",
    [
        new("Resume") { Select = Resume },
        new("Controls") { Select = () => _menu.Open(_controls.Page) },
        new("Display and sound") { Select = () => _menu.Open(DisplayPage) },
        .. RecordItems(),
        new("Leave the game") { Select = () => _quit = true },
    ]) { Hint = "The host can save, load and restart the game     A Select     B Back" };
}
