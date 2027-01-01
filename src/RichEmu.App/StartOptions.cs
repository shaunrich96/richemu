using RichEmu.Coop;

namespace RichEmu.App;

/// <summary>What the command line asks for. With nothing, the library opens.</summary>
public sealed record StartOptions(string? PlayId = null, string? PlayFile = null, bool Controls = false, bool Windowed = false, CoopStart? Coop = null, string? Error = null)
{
    public static StartOptions Parse(string[] args)
    {
        var options = new StartOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--play": options = options with { PlayId = Next() }; if (options.PlayId is null) return new(Error: "The shortcut doesn't say which game to play."); break;
                case "--play-file": options = options with { PlayFile = Next() }; break;
                // Given by the library to a game that is played together with other devices.
                case "--coop": options = options with { Coop = CoopStart.FromArgument(Next()) }; if (options.Coop is null) return new(Error: "Start playing together from the RichEMU library."); break;
                case "--controls": options = options with { Controls = true }; break;
                case "--windowed": options = options with { Windowed = true }; break;
                // A game dropped on the program or opened with it.
                case var other when !other.StartsWith('-') && File.Exists(other): options = options with { PlayFile = other }; break;
                case var other: return new(Error: $"RichEMU doesn't know the option \"{other}\".");
            }
        }
        return options;
    }
}
