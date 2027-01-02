using System.Text.RegularExpressions;
using RichEmu.Core;
using RichEmu.Core.Storage;

namespace RichEmu.Library;

/// <summary>Sharper pictures that people draw for a game's surfaces. Each engine looks for them in a folder of its own.</summary>
public static partial class TexturePacks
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

    /// <summary>The game's number the way people write it: SLUS-21050, but GALE01.</summary>
    public static string Number(Game game) => Code(game) is { Length: 9 } code && game.System == SystemId.Ps2 ? $"{code[..4]}-{code[4..]}" : Code(game);

    /// <summary>Whether files are textures the way the game's engine names them, and not only for other games.</summary>
    public static bool Fits(Game game, IReadOnlyList<string> names)
    {
        string code = Code(game);
        var folders = names.SelectMany(n => n.Split('/')[..^1]).Distinct(StringComparer.OrdinalIgnoreCase).Select(f => f.Replace("-", "").ToUpperInvariant()).ToList();
        bool Another(string folder) => game.System switch
        {
            SystemId.Ps2 or SystemId.Psp or SystemId.Vita => LongNumber().IsMatch(folder),
            SystemId.GameCube => GameCubeNumber().IsMatch(folder),
            _ => false,
        };
        if (folders.Any(Another) && !folders.Contains(code) && !(code.Length == 6 && folders.Contains(code[..3]))) return false;
        if (!names.Any(n => Pictures.Contains(Path.GetExtension(n)))) return false;
        return game.System == SystemId.Psp ? names.Any(n => Path.GetFileName(n).Equals("textures.ini", StringComparison.OrdinalIgnoreCase)) : names.Any(n => (game.System switch
        {
            SystemId.Ps2 => Ps2Texture(), SystemId.GameCube => GameCubeTexture(), _ => PlainTexture(),
        }).IsMatch(Path.GetFileName(n)));
    }

    /// <summary>The names of all files in a .zip or .7z.</summary>
    public static IReadOnlyList<string> Names(string pack)
    {
        List<string> names = [];
        PackedGames.Read(pack, files => { names = [.. files.Select(f => f.Name)]; return []; }, (_, _) => false);
        return names;
    }

    [GeneratedRegex("^[A-Z]{4}[0-9]{5}$")] private static partial Regex LongNumber();
    [GeneratedRegex("^G[A-Z0-9]{2}[EPJ][A-Z0-9]{2}$")] private static partial Regex GameCubeNumber();
    [GeneratedRegex(@"^[0-9a-f]{1,16}-([0-9a-f]{1,16}-)?(r[0-9a-fx]+-)?[0-9a-f]{8}(-mip\d+)?\.(png|dds|jpe?g)$", RegexOptions.IgnoreCase)] private static partial Regex Ps2Texture();
    [GeneratedRegex(@"^tex1_\d+x\d+_", RegexOptions.IgnoreCase)] private static partial Regex GameCubeTexture();
    [GeneratedRegex(@"^[0-9a-f]{6,16}\.(png|dds|jpe?g|ktx2)$", RegexOptions.IgnoreCase)] private static partial Regex PlainTexture();

    public static bool Has(string folder) => Directory.Exists(folder) && Files(folder).Any();

    public static void Remove(string folder) { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

    private static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Where(Wanted);

    private static bool Wanted(string name) => Pictures.Contains(Path.GetExtension(name)) || Path.GetFileName(name).Equals("textures.ini", StringComparison.OrdinalIgnoreCase);

    /// <summary>Copies a pack, a .zip or .7z file or a folder, to where the engine looks. Returns how many pictures it had; 0 means that it is no pack.</summary>
    public static int Add(Game game, string folder, string pack, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        int done = 0;
        if (!File.Exists(pack))
        {
            string home = Path.GetFullPath(pack);
            if (Path.GetFullPath(folder).StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("This folder holds RichEMU's own files.");
            var copy = Prepare([.. Files(home).Select(f => new PackedFile(Path.GetRelativePath(home, f).Replace('\\', '/'), new FileInfo(f).Length))]);
            foreach (var file in copy.Files) using (var from = File.OpenRead(Path.Combine(home, file.Name))) copy.Save(file, from);
            return done;
        }
        Action<PackedFile, Stream>? save = null; // known once the list of files is
        PackedGames.Read(pack, all =>
        {
            var copy = Prepare([.. all.Where(f => Wanted(f.Name))]);
            save = copy.Save;
            return copy.Files;
        }, (file, from) => { save!(file, from); return true; });
        return done;

        (List<PackedFile> Files, Action<PackedFile, Stream> Save) Prepare(List<PackedFile> files)
        {
            if (!files.Any(f => Pictures.Contains(f.Type))) return ([], (_, _) => { });
            if (files.Sum(f => f.Size) > Largest) throw new IOException("This pack is too large.");
            string start = Start(game, [.. files.Select(f => f.Name)]);
            string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
            return ([.. files.Where(f => f.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase))], (file, from) => // the others are for another region's version
            {
                cancel.ThrowIfCancellationRequested();
                string target = Path.GetFullPath(Path.Combine(root, file.Name[start.Length..]));
                if (!target.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException("This pack is damaged.");
                // GitHub puts a note in place of files that its authors stored elsewhere.
                var head = new byte[Elsewhere.Length];
                int count = from.ReadAtLeast(head, head.Length, false);
                if (head.AsSpan().SequenceEqual(Elsewhere)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var to = File.Create(target)) { to.Write(head, 0, count); from.CopyTo(to); }
                if (!Pictures.Contains(file.Type)) return;
                done++;
                progress?.Report(done);
            });
        }
    }

    private static ReadOnlySpan<byte> Elsewhere => "version https://git-lfs"u8;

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
