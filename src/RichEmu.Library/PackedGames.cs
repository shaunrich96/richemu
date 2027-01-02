using System.IO.Compression;
using RichEmu.Core;
using SharpCompress.Archives.SevenZip;

namespace RichEmu.Library;

/// <param name="Name">With its folders, separated by "/".</param>
internal sealed record PackedFile(string Name, long Size)
{
    public string Type => Path.GetExtension(Name).ToLowerInvariant();
    public string FileName => Name[(Name.LastIndexOf('/') + 1)..];
    public string Folder => Name[..(Name.LastIndexOf('/') + 1)];
}

/// <summary>Games inside .zip and .7z files. Cartridges are read straight out of them; discs have to be unpacked to play.</summary>
public static class PackedGames
{
    /// <summary>How much of a disc is unpacked at first to see what it is. Most discs say so near their start.</summary>
    internal const int FirstLook = 64 << 20;
    private const long Budget = 30L << 30, Spare = 1L << 30, SmallFile = 1 << 20, LargestGenesis = 16 << 20;
    // What describes a disc comes before the pieces it describes.
    private static readonly string[] DiscTypes = [".cue", ".gdi", ".chd", ".iso", ".cso", ".pbp", ".cdi", ".gcm", ".rvz", ".gcz", ".wia", ".ciso", ".xiso", ".vpk", ".pkg"];
    private static readonly string[] TrackTypes = [".bin", ".raw", ".img", ".iso", ".wav", ".mp3", ".flac", ".ape"];

    public static bool IsPacked(string path) => IsSevenZip(path) || Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);
    internal static bool IsSevenZip(string path) => Path.GetExtension(path).Equals(".7z", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the chosen files in one pass, because a .7z can only be read from front to back.</summary>
    /// <param name="use">Returns false to stop.</param>
    /// <exception cref="InvalidDataException">The file is damaged, locked with a password, or not what its name says.</exception>
    internal static void Read(string path, Func<IReadOnlyList<PackedFile>, IEnumerable<PackedFile>> choose, Func<PackedFile, Stream, bool> use)
    {
        static PackedFile Describe(string? name, long size) => new((name ?? "").Replace('\\', '/'), size);
        Exception? own = null;
        bool Use(PackedFile file, Stream content)
        {
            try { return use(file, content); }
            catch (Exception e) when (e is OperationCanceledException or IOException and not EndOfStreamException) { own = e; throw; }
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            if (!IsSevenZip(path))
            {
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                var entries = zip.Entries.Where(e => e.Name.Length > 0).Select(e => (Entry: e, File: Describe(e.FullName, e.Length))).ToList();
                var chosen = choose([.. entries.Select(e => e.File)]).ToHashSet();
                foreach (var (entry, file) in entries)
                {
                    if (!chosen.Remove(file)) continue;
                    using var content = entry.Open();
                    if (!Use(file, content)) return;
                }
                return;
            }
            using var archive = SevenZipArchive.OpenArchive(stream);
            var wanted = choose([.. archive.Entries.Where(e => !e.IsDirectory).Select(e => Describe(e.Key, e.Size))]).ToHashSet();
            if (wanted.Count == 0) return;
            using var reader = archive.ExtractAllEntries();
            while (wanted.Count > 0 && reader.MoveToNextEntry())
            {
                if (reader.Entry.IsDirectory) continue;
                var file = Describe(reader.Entry.Key, reader.Entry.Size);
                if (!wanted.Remove(file)) continue;
                using var content = reader.OpenEntryStream();
                bool more = Use(file, content);
                if (!more) { reader.Cancel(); return; } // or closing it would read the rest first
            }
        }
        // Damage shows up as all kinds of errors, down to absurd sizes that can't be held in memory.
        catch (Exception e) when (e != own && e is not (InvalidDataException or UnauthorizedAccessException)) { throw new InvalidDataException("This file can't be unpacked.", e); }
    }

    private static List<PackedFile> List(string path)
    {
        List<PackedFile> files = [];
        Read(path, all => { files = [.. all]; return []; }, (_, _) => false);
        return files;
    }

    private static PackedFile? FindDisc(List<PackedFile> files) =>
        files.Where(f => f.Size > 0 && (DiscTypes.Contains(f.Type) || f.Type == ".bin" && f.Size > LargestGenesis))
            .OrderBy(f => (uint)Array.IndexOf(DiscTypes, f.Type)).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

    /// <summary>Which game a packed disc is. Null if there is no disc in the file that RichEMU plays.</summary>
    /// <param name="start">How much of the disc to look at before unpacking all of it.</param>
    internal static RomIdentity? IdentifyDisc(string path, int start, CancellationToken cancel)
    {
        var files = List(path);
        if (FindDisc(files) is not { } disc) return null;
        string folder = Directory.CreateTempSubdirectory(Look).FullName;
        try
        {
            var parts = Needed(files, disc);
            CheckSpace(folder, parts.Sum(p => p.Size));
            string main = Path.Combine(folder, disc.FileName);
            if (parts.Any(p => p.Size > start))
            {
                Unpack(path, parts, folder, start, null, cancel);
                if (RomIdentifier.Identify(main, cancel) is { Keys.Count: > 0 } quick && (quick.EmbeddedIcon is null || IsWholePng(quick.EmbeddedIcon))) return quick;
            }
            Unpack(path, parts, folder, long.MaxValue, null, cancel);
            return RomIdentifier.Identify(main, cancel);
        }
        finally { Delete(folder); }
    }

    private static bool IsWholePng(byte[] data) => data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) && data.AsSpan().IndexOf("IEND"u8) >= 0;

    /// <summary>The file to play: the same one, or for a packed disc its unpacked copy, which is made if needed.</summary>
    /// <param name="progress">Told how much is done, from 0 to 1. Not called if there is nothing to do.</param>
    public static string Ready(string path, SystemId system, string id, string cacheFolder, Action<double>? progress = null, CancellationToken cancel = default)
    {
        if (!IsPacked(path) || system.IsCartridge()) return path;
        if (system == SystemId.Vita && !IsSevenZip(path) && VitaFiles.Read(path) is not null) return path; // its engine reads these itself
        var files = List(path);
        if (FindDisc(files) is not { } disc) return path;
        string folder = Folder(path, id, cacheFolder), file = Path.Combine(folder, disc.FileName);
        if (File.Exists(file))
        {
            try { Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return file;
        }
        string making = folder + Making;
        Delete(making);
        Directory.CreateDirectory(making);
        try
        {
            var parts = Needed(files, disc);
            long size = parts.Sum(p => p.Size);
            MakeRoom(cacheFolder, size, Budget, making);
            CheckSpace(making, size);
            Unpack(path, parts, making, long.MaxValue, progress, cancel);
            Delete(folder);
            Directory.Move(making, folder);
            return file;
        }
        finally { Delete(making); }
    }

    private const string Making = ".part";

    private static string Folder(string path, string id, string cacheFolder) => Path.Combine(cacheFolder, "unpacked", $"{id}-{new FileInfo(path).Length:x}");

    /// <summary>The disc as it is now: the same file, or the copy that was unpacked to play it. Null if it is still packed.</summary>
    internal static string? Unpacked(string path, string id, string cacheFolder)
    {
        if (!IsPacked(path)) return path;
        return FindDisc(List(path)) is { } disc && Path.Combine(Folder(path, id, cacheFolder), disc.FileName) is var file && File.Exists(file) ? file : null;
    }

    /// <summary>Removes the unpacked games played longest ago, until the rest and the new one fit.</summary>
    internal static void MakeRoom(string cacheFolder, long needed, long budget, string? except = null)
    {
        var home = new DirectoryInfo(Path.Combine(cacheFolder, "unpacked"));
        if (!home.Exists) return;
        var games = home.GetDirectories().Where(d => d.FullName != except).OrderByDescending(d => d.LastWriteTimeUtc)
            .Select(d => (d.FullName, Size: d.EnumerateFiles().Sum(f => f.Length))).ToList();
        budget = Math.Min(budget, games.Sum(g => g.Size) + FreeSpace(home.FullName) - Spare);
        foreach (var (folder, size) in games)
        {
            needed += size;
            if (needed <= budget && !folder.EndsWith(Making)) continue;
            needed -= size;
            try
            {
                // Windows refuses to rename the folder of a game that is being played, so that one stays whole.
                string old = folder.EndsWith(Making) ? folder : folder + Making;
                if (old != folder) Directory.Move(folder, old);
                Delete(old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static long FreeSpace(string folder)
    {
        try { return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return long.MaxValue / 2; } // a network folder doesn't say
    }

    private static void CheckSpace(string folder, long needed)
    {
        if (FreeSpace(folder) < needed + (Spare >> 2)) throw new IOException($"There isn't enough free disk space to unpack this game. It needs {Math.Max(0.1, needed / 1e9):0.0} GB.");
    }

    /// <summary>The disc, and what lies beside it that it may need: its tracks, and small files such as its key.
    /// The description that names the tracks is often the last thing in a .7z, so reading it first would take as long as unpacking everything.</summary>
    private static List<PackedFile> Needed(List<PackedFile> files, PackedFile disc)
    {
        bool sheet = disc.Type is ".cue" or ".gdi";
        return [.. files.Where(f => f.Folder == disc.Folder && f.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && f.FileName is not ("" or "." or ".."))
            .Where(f => f == disc || f.Size <= SmallFile || sheet && TrackTypes.Contains(f.Type)).DistinctBy(f => f.FileName, StringComparer.OrdinalIgnoreCase)];
    }

    /// <param name="most">Files longer than this get their full length, but hold nothing after it.</param>
    private static void Unpack(string path, List<PackedFile> parts, string folder, long most, Action<double>? progress, CancellationToken cancel)
    {
        if (parts.Count == 0) return;
        double total = Math.Max(1, parts.Sum(p => p.Size));
        long done = 0;
        int left = parts.Distinct().Count();
        var buffer = new byte[1 << 20];
        Read(path, _ => parts, (part, content) =>
        {
            using var to = new FileStream(Path.Combine(folder, part.FileName), FileMode.Create, FileAccess.Write, FileShare.Read);
            to.SetLength(part.Size);
            long written = 0, goal = Math.Min(part.Size, most);
            while (written < goal)
            {
                cancel.ThrowIfCancellationRequested();
                int count = content.Read(buffer, 0, (int)Math.Min(buffer.Length, goal - written));
                if (count == 0) throw new InvalidDataException("This file ends too early.");
                to.Write(buffer, 0, count);
                written += count;
                done += count;
                progress?.Invoke(done / total);
            }
            return --left > 0;
        });
        if (left > 0) throw new InvalidDataException("This file is incomplete.");
        cancel.ThrowIfCancellationRequested();
    }

    private const string Look = "RichEMU-look-";

    /// <summary>Removes what was left when RichEMU was closed in the middle of looking into a file.</summary>
    internal static void CleanUp()
    {
        try
        {
            foreach (var left in new DirectoryInfo(Path.GetTempPath()).GetDirectories(Look + "*"))
                if (left.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-6)) Delete(left.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Delete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
