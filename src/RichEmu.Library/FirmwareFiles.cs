using System.Security.Cryptography;

namespace RichEmu.Library;

/// <summary>The update files that console makers offer for download, and that some consoles can't start games without.</summary>
public static class FirmwareFiles
{
    // Both kinds are .PUP files that start with "SCEUF"; the eighth byte tells them apart.
    private static readonly Dictionary<byte, string> Consoles = new() { [0] = "PlayStation 3", [1] = "PS Vita" };

    /// <summary>The console that an update file is for, or null when it isn't one that RichEMU uses.</summary>
    public static string? Recognize(string path)
    {
        try
        {
            var start = new byte[8];
            using var file = File.OpenRead(path);
            return file.ReadAtLeast(start, 8, false) == 8 && start.AsSpan().StartsWith("SCEUF\0\0"u8) ? Consoles.GetValueOrDefault(start[7]) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The update files that are in the BIOS folder now.</summary>
    public static IReadOnlyList<(string Name, string Console)> Installed(string folder) =>
        !Directory.Exists(folder) ? [] : [.. Directory.EnumerateFiles(folder).Where(f => Path.GetExtension(f).Equals(".pup", StringComparison.OrdinalIgnoreCase)).Order()
            .Select(f => (Path.GetFileName(f), Console: Recognize(f)!)).Where(f => f.Console is not null)];

    /// <summary>Copies an update file into the BIOS folder, unless the same one is there. Gives the console it is for, or null when it isn't an update file.</summary>
    public static string? Add(string file, string folder)
    {
        if (Recognize(file) is not { } console) return null;
        Directory.CreateDirectory(folder);
        long length = new FileInfo(file).Length;
        byte[]? sum = null;
        foreach (var (name, _) in Installed(folder))
        {
            string there = Path.Combine(folder, name);
            if (new FileInfo(there).Length == length && (sum ??= Sum(file)).AsSpan().SequenceEqual(Sum(there))) return console;
        }
        string stem = Path.GetFileNameWithoutExtension(file), target = Path.Combine(folder, stem + ".PUP");
        for (int n = 2; File.Exists(target); n++) target = Path.Combine(folder, $"{stem} {n}.PUP");
        string part = target + ".part";
        try { File.Copy(file, part, true); File.Move(part, target); }
        catch { try { File.Delete(part); } catch (IOException) { } throw; }
        return console;
    }

    private static byte[] Sum(string path) { using var file = File.OpenRead(path); return SHA256.HashData(file); }
}
