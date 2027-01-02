using System.IO.Compression;
using RichEmu.Core;
using RichEmu.Core.Storage;

namespace RichEmu.Library;

/// <summary>Sharper pictures that people draw for a game's surfaces. Each engine looks for them in a folder of its own.</summary>
public static class TexturePacks
{
    private static readonly HashSet<string> Pictures = new([".png", ".dds", ".jpg", ".jpeg", ".zim", ".ktx2"], StringComparer.OrdinalIgnoreCase);
    private const long Largest = 64L << 30;

    public static bool Supports(SystemId system) => system is SystemId.Ps2 or SystemId.GameCube or SystemId.Dreamcast or SystemId.Psp or SystemId.Vita;

    /// <summary>Where the game's pack goes. Null if the game's own number is unknown, which packs are made for.</summary>
    public static string? FolderFor(Game game, AppPaths paths)
    {
        string code = Code(game);
        if (code.Length == 0 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return null;
        string Engine(params string[] parts) => Path.Combine([paths.EngineFiles, .. parts]);
        return game.System switch
        {
            SystemId.Ps2 when code.Length == 9 => Engine("ps2", "textures", $"{code[..4]}-{code[4..]}", "replacements"),
            SystemId.GameCube when code.Length == 6 => Engine("gamecube", "Load", "Textures", code),
            SystemId.Dreamcast => Engine("dreamcast", "textures", game.Id),
            SystemId.Psp when code.Length == 9 => Path.Combine(paths.PspMemoryStick, "PSP", "TEXTURES", code),
            SystemId.Vita when code.Length == 9 => Engine("vita", "textures", "import", code),
            _ => null,
        };
    }

    /// <summary>The number in the game's id: gamecube-gale01-disc2 is GALE01.</summary>
    private static string Code(Game game) => game.Id.Split('-') is { Length: > 1 } parts ? parts[1].ToUpperInvariant() : "";

    public static bool Has(string folder) => Directory.Exists(folder) && Files(folder).Any();

    public static void Remove(string folder) { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

    private static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Where(Wanted);

    private static bool Wanted(string name) => Pictures.Contains(Path.GetExtension(name)) || Path.GetFileName(name).Equals("textures.ini", StringComparison.OrdinalIgnoreCase);

    /// <summary>Copies a pack, a .zip file or a folder, to where the engine looks. Returns how many pictures it had; 0 means that it is no pack.</summary>
    public static int Add(Game game, string folder, string pack, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        if (!File.Exists(pack))
        {
            string root = Path.GetFullPath(pack);
            if (Path.GetFullPath(folder).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("This folder holds RichEMU's own files.");
            return Copy(Files(root).Select(f => (Path.GetRelativePath(root, f), new FileInfo(f).Length, (Func<Stream>)(() => File.OpenRead(f)))).ToList());
        }
        using var zip = ZipFile.OpenRead(pack);
        return Copy(zip.Entries.Where(e => Wanted(e.FullName)).Select(e => (e.FullName, e.Length, (Func<Stream>)e.Open)).ToList());

        int Copy(List<(string Name, long Length, Func<Stream> Open)> files)
        {
            if (!files.Any(f => Pictures.Contains(Path.GetExtension(f.Name)))) return 0;
            if (files.Sum(f => f.Length) > Largest) throw new IOException("This pack is too large.");
            string start = Start(game, [.. files.Select(f => f.Name.Replace('\\', '/'))]);
            string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            int done = 0;
            foreach (var file in files)
            {
                cancel.ThrowIfCancellationRequested();
                string name = file.Name.Replace('\\', '/');
                if (!name.StartsWith(start, StringComparison.OrdinalIgnoreCase)) continue; // made for another region's version
                string target = Path.GetFullPath(Path.Combine(root, name[start.Length..]));
                if (!target.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException("This pack is damaged.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var from = file.Open()) using (var to = File.Create(target)) from.CopyTo(to);
                if (!Pictures.Contains(Path.GetExtension(name))) continue;
                done++;
                progress?.Report(done);
            }
            return done;
        }
    }

    /// <summary>The part of a pack that counts for this game. PSP packs have a list that has to end up on top; others may name folders after the game.</summary>
    private static string Start(Game game, string[] names)
    {
        string code = Code(game);
        foreach (string wanted in new[] { code, code.Length == 9 ? $"{code[..4]}-{code[4..]}" : code, game.System == SystemId.GameCube && code.Length == 6 ? code[..3] : code })
            foreach (string name in names)
            {
                int at = ("/" + name).IndexOf($"/{wanted}/", StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                string inside = name[..(at + wanted.Length + 1)];
                return inside + Below(inside);
            }
        return Below("");

        string Below(string inside)
        {
            var list = names.Where(n => n.StartsWith(inside, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(n).Equals("textures.ini", StringComparison.OrdinalIgnoreCase)).MinBy(n => n.Length);
            return list is null ? "" : list[inside.Length..^"textures.ini".Length];
        }
    }
}
