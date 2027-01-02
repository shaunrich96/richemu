using System.Globalization;
using System.Text.RegularExpressions;
using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Player;

namespace RichEmu.App;

/// <summary>Brings a game's saves up to date before it starts, and backs them up after it ends. This also covers games started from a desktop shortcut, without the library.</summary>
public static partial class GameSaves
{
    private const string Own = "Playing with this PC's save";
    /// <summary>A slow or absent internet connection must not keep anyone from playing.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(10);

    /// <summary>Runs the game. Returns what the game returns, or why it can't start.</summary>
    public static string? Around(Game game, AppPaths paths, Func<(string Title, string Text)?, string?> play)
    {
        string folder = AppSettings.Load(paths.Settings).SaveFolder;
        try
        {
            string? problem;
            (string, string)? notice = folder.Length > 0 ? Before(game, new SaveSync(paths, folder)) : null;
            if (!SaveSync.FinishArrival(paths)) return "Your saves are still being brought up to date. Try again in a moment.";
            using (var use = SaveLock.ForGame(paths, TimeSpan.FromSeconds(20)))
            {
                if (use is null) return "Your saves are still being brought up to date. Try again in a moment.";
                // Between the two lines above, another copy of RichEMU could have begun.
                if (!SaveSync.FinishArrival(paths)) return "Your saves are still being brought up to date. Try again in a moment.";
                problem = play(notice);
            }
            if (folder.Length > 0) new SaveSync(paths, folder).Run(wait: LongestWait);
            return problem;
        }
        catch (UnauthorizedAccessException e) { return $"RichEMU can't use its own folder, {paths.Root}. {e.Message}"; }
    }

    /// <summary>What the person should know as the game begins. There is room for about 40 letters of text.</summary>
    private static (string, string)? Before(Game game, SaveSync sync)
    {
        using var stop = new CancellationTokenSource(LongestWait);
        // Reading a file that is only kept online can't be interrupted. If that takes too long it is left behind; it can't replace anything once the game runs.
        var task = Task.Run(() => sync.Run(unit => unit.MayBeUsedBy(game.Id, game.System), LongestWait, stop.Token));
        try { if (!task.Wait(LongestWait + TimeSpan.FromSeconds(1))) return (Own, "A newer one could not be fetched in time."); }
        catch (AggregateException) { return null; }
        var report = task.Result;
        if (report.Conflicts.Any(c => Concerns(c.Unit, game))) return (Own, "Another PC's is waiting in the library.");
        return report.Problems.Count > 0 || report.Outcome == SyncOutcome.FolderMissing ? (Own, "Your save backup can't be reached.") : null;
    }

    /// <summary>Whether a save is this very game's, as far as its name tells.</summary>
    public static bool Concerns(SaveUnit unit, Game game) =>
        unit.GameId is { } id ? id == game.Id || unit.Kind == SaveKind.Battery && game.System == SystemId.Ps1 && id == SaveUnit.CardOwner(AppPaths.Default, game.Id) : unit.System == game.System && Code(unit) is { } code && game.Id.EndsWith(code.ToLowerInvariant(), StringComparison.Ordinal);

    /// <summary>The name of the game that a save belongs to, and which of its saves it is.</summary>
    public static string NameOf(SaveUnit unit, IEnumerable<Game> games)
    {
        string title = games.FirstOrDefault(g => Concerns(unit, g))?.Title
            ?? (unit.System is { } system && Code(unit) is { } code && GameDatabase.Find(system, [code]) is { } facts ? GameDatabase.DisplayTitle(facts.Name) : null)
            ?? (unit.GameId is null ? $"{ControlNames.Of(unit.System!.Value)} save {unit.Name}" : $"A game that isn't in this library ({unit.Name})");
        return unit.Kind switch
        {
            SaveKind.State => $"{title}, save state {unit.Slot + 1}",
            SaveKind.Battery or SaveKind.Xbox => title,
            _ => title.EndsWith(unit.Name) ? title : $"{title} ({unit.Name})",
        };
    }

    public static string Describe(SaveVersion version) =>
        $"{version.Saved.ToLocalTime().ToString("d MMMM yyyy, HH:mm", CultureInfo.CurrentCulture)}, from {(version.Computer == SaveVersion.ThisComputer ? "this PC" : version.Computer)}";

    private static string? Code(SaveUnit unit) => unit.GameId is null && Serial().Match(unit.Name) is { Success: true } m ? m.Groups[1].Value + m.Groups[2].Value : null;
    [GeneratedRegex(@"([A-Z]{4})-?(\d{5})")] private static partial Regex Serial();
}
