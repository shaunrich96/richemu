using System.Text.RegularExpressions;
using RichEmu.Core;

namespace RichEmu.Library;

/// <summary>One disc of a game that came on several.</summary>
/// <param name="Inside">Which disc of a file that holds them all, from 0.</param>
public sealed record Disc(int Number, string Path, string GameId, int Inside = 0);

/// <summary>
/// Finds the discs that belong together. Every PlayStation disc has a serial number of its own and says nothing about the others,
/// so this goes by names: of the files, of their folders, or those in the game database.
/// </summary>
public static partial class DiscSet
{
    private readonly record struct Label(string Game, int Number);

    /// <summary>All discs of the PlayStation game that this file is a disc of, in order; only itself if there are no others.</summary>
    /// <param name="library">Known games. Their files are looked at too, wherever they are.</param>
    public static IReadOnlyList<Disc> Find(string path, string id, IEnumerable<Game> library)
    {
        var known = library.Where(g => g.System == SystemId.Ps1).ToList();
        var labels = Labels(path, known.FirstOrDefault(g => SamePath(g.Path, path))?.DatabaseName);
        if (labels.Count == 0) return [new Disc(1, path, id)];
        var own = new Disc(labels[0].Number, path, id);

        var found = new List<Disc> { own };
        void Consider(string file, string? databaseName, Func<string?> identify)
        {
            if (found.Any(d => SamePath(d.Path, file))) return;
            var match = Labels(file, databaseName).Where(l => labels.Any(mine => mine.Game == l.Game)).ToList();
            if (match.Count == 0 || match[0].Number == own.Number) return;
            if (PackedGames.IsPacked(file) && found.Any(d => d.Number == match[0].Number)) return;
            try { if (identify() is { } other && SameRegion(id, other)) found.Add(new Disc(match[0].Number, file, other)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        // The library knows what its files are, and looking into a packed file takes a while.
        foreach (var game in known) Consider(game.Path, game.DatabaseName, () => File.Exists(game.Path) ? game.Id : null);
        foreach (string file in Nearby(path))
            Consider(file, null, () => RomIdentifier.Identify(file) is { System: SystemId.Ps1 } rom ? rom.Id : null);

        // A disc can be there twice, such as in two versions. Take the file that is named most like this one.
        string style = Numbers().Replace(Path.GetFileName(path), "");
        return [.. found.GroupBy(d => d.Number).OrderBy(g => g.Key).Select(same => same
            .OrderByDescending(d => Numbers().Replace(Path.GetFileName(d.Path), "") == style)
            .ThenByDescending(d => SamePath(Path.GetDirectoryName(d.Path)!, Path.GetDirectoryName(path)!))
            .ThenBy(d => d.Path.Length).ThenBy(d => d.Path, StringComparer.Ordinal).First())];
    }

    /// <summary>The files beside this one, and those in folders beside its own if every disc has a folder.</summary>
    private static IEnumerable<string> Nearby(string path)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        List<string> folders = [folder];
        if (Read(Path.GetFileName(folder)) is { Game.Length: > 0 } mine && Path.GetDirectoryName(folder) is { } above)
            folders.AddRange(List(() => Directory.GetDirectories(above)).Where(f => Read(Path.GetFileName(f))?.Game == mine.Game));
        return folders.Distinct().SelectMany(f => List(() => Directory.GetFiles(f))).Where(RomIdentifier.MayBeGame);
    }

    private static string[] List(Func<string[]> read)
    {
        try { return read(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static List<Label> Labels(string path, string? databaseName)
    {
        string folder = Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
        var file = Read(Path.GetFileNameWithoutExtension(path));
        if (file is { Game.Length: 0 } bare) file = new Label(Plain(folder) + "/", bare.Number); // "Disc 1.cue" in a folder named after the game
        return [.. new[] { file, Read(folder), Read(databaseName ?? "") }.OfType<Label>().Where(l => l.Game.Length > 0)];
    }

    /// <summary>"Some Game (USA) (Disc 2) (Rev 1)" is disc 2 of "somegameusa".</summary>
    private static Label? Read(string name)
    {
        var mark = Mark().Match(name);
        if (!mark.Success) return null;
        string before = name[..mark.Index];
        if (Collection().IsMatch(before)) return null; // magazines number their discs too, but those aren't one game
        return new Label(Plain(before) + Plain(Tags().Replace(name[(mark.Index + mark.Length)..], "")), mark.Groups[1].Value[^1] - '0');
    }

    private static string Plain(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    private static bool SamePath(string a, string b) => Path.GetFullPath(a).Equals(Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The third letter of a serial number: SLUS, SLES and SLPS are for America, Europe and Japan.</summary>
    private static bool SameRegion(string a, string b) => !Serial().IsMatch(a) || !Serial().IsMatch(b) || a[6] == b[6];

    [GeneratedRegex(@"[\(\[]?(?<![a-z])(?:disc|disk|cd)[\s._\-]*(0?[1-9])(?![0-9a-z])(?:\s*of\s*\d+)?[\)\]]?", RegexOptions.IgnoreCase)] private static partial Regex Mark();
    [GeneratedRegex(@"\b(demo|sampler|magazine)\b", RegexOptions.IgnoreCase)] private static partial Regex Collection();
    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")] private static partial Regex Tags();
    [GeneratedRegex(@"\d")] private static partial Regex Numbers();
    [GeneratedRegex(@"^ps1-[a-z]{4}\d{5}$")] private static partial Regex Serial();
}
