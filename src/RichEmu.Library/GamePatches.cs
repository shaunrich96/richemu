using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using RichEmu.Core;
using RichEmu.Core.Storage;

namespace RichEmu.Library;

/// <summary>A change that someone made to one game so that it draws a wide picture or 60 frames a second.</summary>
/// <param name="Name">What the engine knows it by.</param>
/// <param name="Speed">How much faster than the real console it wants the processor to be. 1 is as fast.</param>
public sealed record GamePatch(string Name, double Speed = 1);

/// <summary>What exists for one game. Engines come with many other codes, cheats among them, and none of those are ever offered.</summary>
/// <param name="Packed">The disc is in a .7z or .zip that wasn't unpacked yet, so what exists isn't known.</param>
public sealed record GamePatches(GamePatch? Widescreen, GamePatch? SixtyFps, bool Packed = false)
{
    public static GamePatches None { get; } = new(null, null);

    /// <summary>Consoles whose games were made for a 4:3 television and can be widened. Later ones do it by themselves.</summary>
    public static bool CanWiden(SystemId system) => system is SystemId.Ps2 or SystemId.GameCube or SystemId.Dreamcast;
    public static bool CanSmooth(SystemId system) => system is SystemId.Ps2 or SystemId.GameCube;
    /// <summary>Consoles whose engine can show more at the sides of any game, for games that nobody made a patch for.</summary>
    public static bool WidensAnyGame(SystemId system) => system is SystemId.GameCube or SystemId.Dreamcast;

    /// <summary>Reads the game, which can take a moment.</summary>
    /// <param name="engineResources">The folder with the files that engines come with.</param>
    public static GamePatches For(Game game, AppPaths paths, string engineResources)
    {
        if (!CanSmooth(game.System)) return None;
        try
        {
            if (PackedGames.Unpacked(game.Path, game.Id, paths.Cache) is not { } disc) return None with { Packed = true };
            return game.System switch
            {
                SystemId.Ps2 => Ps2Patches.Find(disc, paths.Ps2Patches)?.Offer ?? None,
                SystemId.GameCube => GameCubePatches.Find(disc, Path.Combine(engineResources, "dolphin", "GameSettings")),
                _ => None,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException or IndexOutOfRangeException) { return None; }
    }

    /// <summary>The engine options that give the game what the person chose, as far as it exists.</summary>
    public static IReadOnlyList<(string Name, string Value)> Options(Game game, AppPaths paths, string engineResources, AppSettings settings)
    {
        List<(string, string)> options = [("hd_textures", settings.HdTextures ? "1" : "0")];
        if (game.System == SystemId.Dreamcast && settings.Widescreen) options.Add(("dreamcast_widescreen", "1"));
        if (!CanSmooth(game.System) || !settings.Widescreen && !settings.SixtyFps) return options;
        var found = For(game, paths, engineResources);
        var chosen = new[] { settings.Widescreen ? found.Widescreen : null, settings.SixtyFps ? found.SixtyFps : null }.OfType<GamePatch>().ToList();
        string names = string.Join('\n', chosen.Select(p => p.Name));
        double speed = chosen.Select(p => p.Speed).DefaultIfEmpty(1).Max();
        if (game.System == SystemId.GameCube)
        {
            if (settings.Widescreen) options.Add(("gamecube_widescreen", found.Widescreen is null ? "view" : "patch"));
            options.Add(("gamecube_codes", names));
            options.Add(("gamecube_clock", speed.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            return options;
        }
        if (chosen.Count == 0) return options;
        try
        {
            string folder = Path.Combine(paths.EngineFiles, "ps2", "chosen-patches");
            Ps2Patches.Write(PackedGames.Unpacked(game.Path, game.Id, paths.Cache)!, paths.Ps2Patches, folder, [.. chosen.Select(p => p.Name)]);
            options.AddRange([("ps2_patch_folder", folder), ("ps2_patches", names), ("ps2_cycle_rate", speed switch { > 2 => "3", > 1.5 => "2", > 1 => "1", _ => "0" })]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { } // the game still runs as it always did
        return options;
    }
}

/// <summary>The PCSX2 project's collection of patches: one file per version of a game, named after its serial number and its program's checksum.</summary>
public static partial class Ps2Patches
{
    // Best first. In Europe many games run at 50 pictures a second, and for those 50 is what 60 is elsewhere.
    private static readonly string[] Widescreen = ["Widescreen 16:9"];
    private static readonly string[] SixtyFps = ["60 FPS", "60FPS", "50/60 FPS", "60FPS Hack", "Force 60FPS", "60 fps & No Interlacing", "NTSC Mode/60 FPS", "50 FPS"];

    internal sealed record Found(GamePatches Offer, string FileName, string Text);

    internal static Found? Find(string gamePath, string collection)
    {
        if (!File.Exists(collection) || Program(gamePath) is not { } program) return null;
        using var zip = ZipFile.OpenRead(collection);
        string file = program.Serial.Length > 0 ? $"{program.Serial}_{program.Checksum:X8}.pnach" : $"{program.Checksum:X8}.pnach";
        var entry = zip.GetEntry(file) ?? zip.GetEntry($"{program.Checksum:X8}.pnach");
        if (entry is null || entry.Length > 4 << 20) return null;
        using var reader = new StreamReader(entry.Open());
        string text = reader.ReadToEnd();
        return new Found(Offer(text), file, text);
    }

    internal static GamePatches Offer(string text)
    {
        var groups = Groups(text);
        GamePatch? Pick(string[] names) => names.Select(name => groups.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && g.Lines.Any(l => PatchLine().IsMatch(l))))
            .Where(g => g.Name is not null).Select(g => new GamePatch(g.Name, Speed(g.Lines))).FirstOrDefault();
        return new(Pick(Widescreen), Pick(SixtyFps));
    }

    /// <summary>Their authors write how much faster the processor has to be: "Might need EE Overclock (130%)".</summary>
    private static double Speed(IEnumerable<string> lines)
    {
        string note = lines.FirstOrDefault(l => NoteLine().IsMatch(l)) ?? "";
        if (Percent().Match(note) is { Success: true } percent) return Math.Clamp(int.Parse(percent.Groups[1].Value) / 100.0, 1, 3);
        return Overclock().IsMatch(note) ? 1.3 : 1;
    }

    private static List<(string Name, List<string> Lines)> Groups(string text)
    {
        List<(string Name, List<string> Lines)> groups = [];
        foreach (string line in text.Split('\n').Select(l => l.Trim()))
        {
            if (line.Length > 2 && line[0] == '[' && line[^1] == ']') groups.Add((line[1..^1], []));
            else if (groups.Count > 0) groups[^1].Lines.Add(line);
        }
        return groups;
    }

    /// <summary>Writes only the chosen patches, where the engine looks for them.</summary>
    internal static void Write(string gamePath, string collection, string folder, IReadOnlyCollection<string> names)
    {
        if (Find(gamePath, collection) is not { } found) return;
        Directory.CreateDirectory(folder);
        foreach (string old in Directory.GetFiles(folder, "*.pnach")) File.Delete(old);
        var text = new StringBuilder();
        foreach (string name in names)
        {
            var group = Groups(found.Text).First(g => g.Name == name);
            text.AppendLine($"[{group.Name}]").AppendLine(string.Join('\n', group.Lines));
        }
        File.WriteAllText(Path.Combine(folder, found.FileName), text.ToString());
    }

    /// <summary>The serial number and checksum of the program a disc starts with, worked out the way PCSX2 does.</summary>
    internal static (string Serial, uint Checksum)? Program(string path)
    {
        foreach (var track in Path.GetExtension(path).Equals(".cso", StringComparison.OrdinalIgnoreCase) ? [PspFiles.OpenDisc(path)] : DiscImage.DataTracks(path).Cast<Stream>())
            using (track)
            {
                if (DiscImage.ReadFile(track, "SYSTEM.CNF") is not { } start) continue;
                var boot = BootLine().Match(Encoding.ASCII.GetString(start));
                if (!boot.Success) return null;
                var place = boot.Groups[1].Value.Split('\\', '/', StringSplitOptions.RemoveEmptyEntries);
                if (place.Length == 0 || DiscImage.ReadFile(track, place) is not { } program) return null;
                uint sum = 0;
                foreach (uint word in MemoryMarshal.Cast<byte, uint>(program.AsSpan(0, program.Length & ~3))) sum ^= word;
                string name = place[^1].ToUpperInvariant();
                return (SerialShape().IsMatch(name) ? name.Replace(".", "").Replace('_', '-') : "", sum);
            }
        return null;
    }

    [GeneratedRegex(@"BOOT2\s*=\s*cdrom0?:([^;\r\n]+)", RegexOptions.IgnoreCase)] private static partial Regex BootLine();
    [GeneratedRegex(@"^.{4}[_-].{3}\..{2}")] private static partial Regex SerialShape();
    [GeneratedRegex(@"^d?patch\s*=", RegexOptions.IgnoreCase)] private static partial Regex PatchLine();
    [GeneratedRegex(@"^(description|comment)\s*=", RegexOptions.IgnoreCase)] private static partial Regex NoteLine();
    [GeneratedRegex(@"(\d{3})\s*%")] private static partial Regex Percent();
    [GeneratedRegex(@"over\s?clock|cycle\s?rate", RegexOptions.IgnoreCase)] private static partial Regex Overclock();
}

/// <summary>The codes that Dolphin comes with, in one settings file per game, region or version.</summary>
public static partial class GameCubePatches
{
    internal static GamePatches Find(string gamePath, string settingsFolder)
    {
        using var file = new FileStream(gamePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var start = DiscIdentifier.GameCubeStart(gamePath, file);
        if (start.Length < 8) return GamePatches.None;
        string id = Encoding.ASCII.GetString(start, 0, 6);
        if (!id.All(char.IsAsciiLetterOrDigit)) return GamePatches.None;
        // Dolphin reads all of these, the general ones first.
        return Offer(new[] { id[..3], id, $"{id}r{start[7]}" }.Select(name => Path.Combine(settingsFolder, name + ".ini")).Where(File.Exists).Select(File.ReadAllText));
    }

    internal static GamePatches Offer(IEnumerable<string> files)
    {
        List<(string Name, string Title, List<string> Notes)> codes = [];
        foreach (string text in files)
        {
            string section = "";
            foreach (string line in text.Split('\n').Select(l => l.Trim()))
            {
                if (line.StartsWith('[') && line.EndsWith(']')) section = line[1..^1];
                else if (section is not ("Gecko" or "ActionReplay")) continue;
                // Dolphin leaves the author out of the name of one kind and not of the other.
                else if (line.StartsWith('$')) codes.Add(($"{section}:{(section == "Gecko" ? line[1..].Split('[')[0].Trim() : line[1..])}", line[1..].Split('[')[0].Trim(), []));
                else if (line.StartsWith('*') && codes.Count > 0) codes[^1].Notes.Add(line);
            }
        }
        GamePatch? Pick(Func<string, int?> rank) => codes.Select(c => (Code: c, Rank: rank(c.Title))).Where(c => c.Rank is not null).OrderBy(c => c.Rank)
            .Select(c => new GamePatch(c.Code.Name, c.Code.Notes.Any(n => n.Contains("Clock Override", StringComparison.OrdinalIgnoreCase)) ? 2 : 1)).FirstOrDefault();
        return new(Pick(Widescreen), Pick(SixtyFps));
    }

    private static int? Widescreen(string title) =>
        !Wide().IsMatch(title) || NotByItself().IsMatch(title) ? null
        : title.Equals("16:9 Widescreen", StringComparison.OrdinalIgnoreCase) ? 0
        : title.Contains("Widescreen", StringComparison.OrdinalIgnoreCase) && !title.Contains("Plus") ? 1
        : title.EndsWith("Normal HUD") ? 2 : 3;

    private static int? SixtyFps(string title) => Smooth().Match(title) is { Success: true } match ? match.Groups[1].Success ? 1 : 0 : null;

    [GeneratedRegex("16:9|Widescreen", RegexOptions.IgnoreCase)] private static partial Regex Wide();
    /// <summary>These only go with another code, or with Dolphin's own way of widening.</summary>
    [GeneratedRegex("Hack|Add-On|60Hz", RegexOptions.IgnoreCase)] private static partial Regex NotByItself();
    [GeneratedRegex(@"^(Simple )?60 ?FPS$", RegexOptions.IgnoreCase)] private static partial Regex Smooth();
}
