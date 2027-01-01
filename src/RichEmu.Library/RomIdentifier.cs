using System.IO.Compression;
using System.Security.Cryptography;
using RichEmu.Core;

namespace RichEmu.Library;

/// <summary>What a file is, worked out from its contents.</summary>
/// <param name="Id">Stable across renames and moves.</param>
/// <param name="Keys">Checksums (or the PSP serial) to look up in the game database.</param>
public sealed record RomIdentity(SystemId System, string Id, IReadOnlyList<string> Keys, string? EmbeddedTitle, byte[]? EmbeddedIcon);

public static class RomIdentifier
{
    private static readonly Dictionary<string, SystemId> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".nes"] = SystemId.Nes, [".unf"] = SystemId.Nes, [".unif"] = SystemId.Nes,
        [".sfc"] = SystemId.Snes, [".smc"] = SystemId.Snes,
        [".md"] = SystemId.Genesis, [".gen"] = SystemId.Genesis, [".smd"] = SystemId.Genesis, [".bin"] = SystemId.Genesis,
        [".z64"] = SystemId.N64, [".n64"] = SystemId.N64, [".v64"] = SystemId.N64,
        [".iso"] = SystemId.Psp, [".cso"] = SystemId.Psp, [".pbp"] = SystemId.Psp, [".elf"] = SystemId.Psp,
    };
    private const int LargestCartridge = 128 << 20;

    public static bool MayBeGame(string path) =>
        Extensions.ContainsKey(Path.GetExtension(path)) || Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns null if the file is not a game RichEMU plays. Opens it read-only.</summary>
    public static RomIdentity? Identify(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        string extension = Path.GetExtension(path);
        if (!extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            return Extensions.TryGetValue(extension, out var known) ? Identify(file, known) : null;
        try
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
            {
                if (!Extensions.TryGetValue(Path.GetExtension(entry.Name), out var system) || system == SystemId.Psp) continue;
                if (entry.Length is 0 or > LargestCartridge) continue;
                using var content = entry.Open();
                var memory = new MemoryStream((int)entry.Length);
                content.CopyTo(memory);
                if (Identify(memory, system) is { } found) return found;
            }
        }
        catch (InvalidDataException) { }
        return null;
    }

    /// <summary>The cartridge's raw contents, taken out of a zip if needed. Null for discs, which are too big to hold.</summary>
    public static byte[]? ReadCartridge(string path, SystemId system)
    {
        if (system == SystemId.Psp) return null;
        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase)) return Straighten(File.ReadAllBytes(path), system);
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.Entries.FirstOrDefault(e => Extensions.TryGetValue(Path.GetExtension(e.Name), out var s) && s == system && e.Length <= LargestCartridge);
        if (entry is null) return null;
        using var content = entry.Open();
        var memory = new MemoryStream();
        content.CopyTo(memory);
        return Straighten(memory.ToArray(), system);
    }

    private static byte[] Straighten(byte[] data, SystemId system) =>
        system == SystemId.Genesis && !IsGenesis(data) && Deinterleave(data) is { } straight && IsGenesis(straight) ? straight : data;

    /// <summary>The file to give the engine: usually the game itself, or a straightened copy of an interleaved Genesis dump.</summary>
    public static string ForEngine(string path, SystemId system, string id, string cacheFolder)
    {
        if (system != SystemId.Genesis || Identify(path) is null) return path;
        bool zipped = Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);
        if (!zipped && new FileInfo(path).Length % 16384 != 512) return path;
        if (ReadCartridge(path, system) is not { } straight || !zipped && straight.AsSpan().SequenceEqual(File.ReadAllBytes(path))) return path;
        string copy = Path.Combine(cacheFolder, id + ".md");
        if (!File.Exists(copy)) Core.Storage.AtomicFile.Write(copy, straight);
        return copy;
    }

    private static RomIdentity? Identify(Stream file, SystemId system)
    {
        if (system == SystemId.Psp) return IdentifyPsp(file);
        if (file.Length is < 1024 or > LargestCartridge) return null;
        var data = new byte[file.Length];
        file.Position = 0;
        file.ReadExactly(data);

        var content = Normalize(data, system);
        if (content is null) return null;
        string[] keys = [Crc(content), Crc(data)];
        return new RomIdentity(system, MakeId(system, content), [.. keys.Distinct()], null, null);
    }

    /// <summary>Removes copier headers and byte swapping, so every dump of a game looks the same. Null if it isn't one.</summary>
    private static byte[]? Normalize(byte[] data, SystemId system)
    {
        switch (system)
        {
            case SystemId.Nes:
                if (data.AsSpan().StartsWith("NES\x1A"u8)) return data[((data[6] & 4) != 0 && data.Length > 528 ? 528 : 16)..];
                return data.AsSpan().StartsWith("UNIF"u8) ? data : null;
            case SystemId.Snes:
                return data.Length % 1024 == 512 ? data[512..] : data;
            case SystemId.Genesis:
                if (IsGenesis(data)) return data;
                var unscrambled = Deinterleave(data);
                return unscrambled is not null && IsGenesis(unscrambled) ? unscrambled : null;
            case SystemId.N64:
                int step = (data[0], data[1]) switch { (0x80, 0x37) => 0, (0x37, 0x80) => 1, (0x40, 0x12) => 3, _ => -1 };
                if (step < 0 || data.Length % 4 != 0) return null;
                if (step == 0) return data;
                var swapped = new byte[data.Length];
                for (int i = 0; i < data.Length; i++) swapped[i] = data[i ^ step];
                return swapped;
            default: return data;
        }
    }

    // Also keeps text files that end in .md, and unrelated .bin files, out of the library.
    private static bool IsGenesis(ReadOnlySpan<byte> data) => data.Length > 0x200 && data.Slice(0x100, 16).IndexOf("SEGA"u8) >= 0;

    /// <summary>.smd files store each 16 KB block as its odd bytes followed by its even bytes.</summary>
    private static byte[]? Deinterleave(byte[] data)
    {
        if (data.Length % 16384 != 512) return null;
        var result = new byte[data.Length - 512];
        for (int block = 0; block < result.Length; block += 16384)
            for (int i = 0; i < 8192; i++)
            {
                result[block + i * 2 + 1] = data[512 + block + i];
                result[block + i * 2] = data[512 + block + 8192 + i];
            }
        return result;
    }

    private static RomIdentity? IdentifyPsp(Stream file)
    {
        var info = PspFiles.Read(file);
        string serial = new([.. (info?.Serial ?? "").ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)]);
        if (info is null)
        {
            Span<byte> magic = stackalloc byte[4];
            file.Position = 0;
            if (file.ReadAtLeast(magic, 4, false) < 4 || !magic.SequenceEqual("\u007FELF"u8)) return null;
        }
        // Homebrew often shares a placeholder serial, so tell those apart by content.
        bool retail = serial.Length == 9 && serial[0] is 'U' or 'N' && serial != "UCJS10041";
        if (retail) return new RomIdentity(SystemId.Psp, "psp-" + serial.ToLowerInvariant(), [serial], info!.Title, info.IconPng);
        var start = new byte[(int)Math.Min(file.Length, 1 << 20)];
        file.Position = 0;
        file.ReadExactly(start);
        return new RomIdentity(SystemId.Psp, MakeId(SystemId.Psp, [.. start, .. BitConverter.GetBytes(file.Length)]), serial.Length > 0 ? [serial] : [], info?.Title, info?.IconPng);
    }

    private static string MakeId(SystemId system, byte[] content) =>
        $"{system.ToString().ToLowerInvariant()}-{Convert.ToHexStringLower(SHA1.HashData(content))[..20]}";

    private static string Crc(ReadOnlySpan<byte> data)
    {
        uint crc = ~0u;
        foreach (byte b in data) crc = Table[(byte)(crc ^ b)] ^ crc >> 8;
        return (~crc).ToString("X8");
    }

    private static readonly uint[] Table = [.. Enumerable.Range(0, 256).Select(i =>
    {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
        return c;
    })];
}
