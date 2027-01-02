using System.IO.Compression;
using System.Security.Cryptography;
using RichEmu.Core;

namespace RichEmu.Library;

/// <summary>What a file is, worked out from its contents.</summary>
/// <param name="Id">Stable across renames and moves.</param>
/// <param name="Keys">Checksums (or the disc's serial number) to look up in the game database.</param>
public sealed record RomIdentity(SystemId System, string Id, IReadOnlyList<string> Keys, string? EmbeddedTitle, byte[]? EmbeddedIcon);

public static class RomIdentifier
{
    private static readonly Dictionary<string, SystemId> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".nes"] = SystemId.Nes, [".unf"] = SystemId.Nes, [".unif"] = SystemId.Nes,
        [".sfc"] = SystemId.Snes, [".smc"] = SystemId.Snes,
        [".md"] = SystemId.Genesis, [".gen"] = SystemId.Genesis, [".smd"] = SystemId.Genesis, [".bin"] = SystemId.Genesis,
        [".z64"] = SystemId.N64, [".n64"] = SystemId.N64, [".v64"] = SystemId.N64,
        [".gb"] = SystemId.GameBoy, [".gbc"] = SystemId.GameBoy, [".sgb"] = SystemId.GameBoy, [".gba"] = SystemId.Gba, [".nds"] = SystemId.Ds,
        [".iso"] = SystemId.Psp, [".cso"] = SystemId.Psp, [".pbp"] = SystemId.Psp, [".elf"] = SystemId.Psp,
        // Disc images say on the inside which console they are for.
        [".cue"] = SystemId.Ps1, [".chd"] = SystemId.Ps1, [".gdi"] = SystemId.Dreamcast, [".cdi"] = SystemId.Dreamcast,
        [".gcm"] = SystemId.GameCube, [".rvz"] = SystemId.GameCube, [".gcz"] = SystemId.GameCube, [".wia"] = SystemId.GameCube, [".ciso"] = SystemId.GameCube,
        [".xiso"] = SystemId.Xbox, [".vpk"] = SystemId.Vita, [".pkg"] = SystemId.Ps3, [".self"] = SystemId.Ps3,
    };
    private const int LargestCartridge = 512 << 20; // the biggest Nintendo DS card

    public static bool MayBeGame(string path) =>
        Extensions.ContainsKey(Path.GetExtension(path)) || PackedGames.IsPacked(path);

    /// <summary>Returns null if the file is not a game RichEMU plays. Opens it read-only.</summary>
    public static RomIdentity? Identify(string path, CancellationToken cancel = default)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        string extension = Path.GetExtension(path);
        if (Ps3Files.Identify(path, file) is { } ps3) return ps3;
        if (DiscIdentifier.MayBeDisc(path, file) && DiscIdentifier.Identify(path, file) is { } disc) return disc;
        bool vita = extension.Equals(".vpk", StringComparison.OrdinalIgnoreCase);
        bool packed = PackedGames.IsPacked(path);
        if (!vita && !packed)
            return Extensions.TryGetValue(extension, out var known) && known.IsCartridge() | known == SystemId.Psp ? Identify(file, known) : null;
        try
        {
            if (!PackedGames.IsSevenZip(path))
            {
                using var zip = new ZipArchive(file, ZipArchiveMode.Read);
                if (VitaFiles.Read(zip) is { } app) return new RomIdentity(SystemId.Vita, "vita-" + app.Id.ToLowerInvariant(), [app.Id.ToUpperInvariant()], app.Title, app.IconPng);
                if (vita) return null;
            }
            if (PackedGames.IdentifyDisc(path, PackedGames.FirstLook, cancel) is { } unpacked) return unpacked;
            RomIdentity? found = null;
            PackedGames.Read(path, files => files.Where(f => CartridgeType(f) is not null), (packedFile, content) =>
            {
                cancel.ThrowIfCancellationRequested();
                var memory = new MemoryStream((int)packedFile.Size);
                content.CopyTo(memory);
                return (found = Identify(memory, CartridgeType(packedFile)!.Value)) is null;
            });
            return found;
        }
        catch (InvalidDataException) { }
        return null;
    }

    /// <summary>The cartridge's raw contents, taken out of a zip if needed. Null for discs, which are too big to hold.</summary>
    public static byte[]? ReadCartridge(string path, SystemId system)
    {
        if (!system.IsCartridge()) return null;
        if (!PackedGames.IsPacked(path)) return Straighten(File.ReadAllBytes(path), system);
        byte[]? data = null;
        PackedGames.Read(path, files => files.Where(f => CartridgeType(f) is { } s && SameKind(s, system)).Take(1), (_, content) =>
        {
            var memory = new MemoryStream();
            content.CopyTo(memory);
            data = memory.ToArray();
            return false;
        });
        return data is null ? null : Straighten(data, system);
    }

    /// <summary>The console a packed file is a cartridge for, going by its name. Null for anything else.</summary>
    private static SystemId? CartridgeType(PackedFile file) =>
        file.Size is > 0 and <= LargestCartridge && Extensions.TryGetValue(file.Type, out var system) && system.IsCartridge() ? system : null;

    // Game Boy and Game Boy Color games share their file types; the contents tell them apart.
    private static bool SameKind(SystemId a, SystemId b) => a == b || a is SystemId.GameBoy && b is SystemId.GameBoyColor;

    private static byte[] Straighten(byte[] data, SystemId system) =>
        system == SystemId.Genesis && !IsGenesis(data) && Deinterleave(data) is { } straight && IsGenesis(straight) ? straight : data;

    /// <summary>The file to give the engine: usually the game itself, or a straightened copy of an interleaved Genesis dump.</summary>
    public static string ForEngine(string path, SystemId system, string id, string cacheFolder)
    {
        bool zipped = PackedGames.IsPacked(path);
        if (zipped && (system is SystemId.GameBoy or SystemId.GameBoyColor or SystemId.Gba or SystemId.Ds || PackedGames.IsSevenZip(path) && system.IsCartridge()))
        {
            // These engines only read plain files, and none reads .7z.
            string plain = Path.Combine(cacheFolder, id + system switch
            {
                SystemId.Gba => ".gba", SystemId.Ds => ".nds", SystemId.Nes => ".nes", SystemId.Snes => ".sfc", SystemId.Genesis => ".md", SystemId.N64 => ".z64", _ => ".gb",
            });
            if (!File.Exists(plain) && ReadCartridge(path, system) is { } data) Core.Storage.AtomicFile.Write(plain, data);
            return plain;
        }
        // The PlayStation 2's engine wants the disc itself, not the file that describes it.
        if (system == SystemId.Ps2 && Path.GetExtension(path).Equals(".cue", StringComparison.OrdinalIgnoreCase)) return DiscImage.Parts(path).FirstOrDefault(File.Exists) ?? path;
        if (system != SystemId.Genesis || Identify(path) is null) return path;
        if (!zipped && new FileInfo(path).Length % 16384 != 512) return path;
        if (ReadCartridge(path, system) is not { } straight || !zipped && straight.AsSpan().SequenceEqual(File.ReadAllBytes(path))) return path;
        string copy = Path.Combine(cacheFolder, id + ".md");
        if (!File.Exists(copy)) Core.Storage.AtomicFile.Write(copy, straight);
        return copy;
    }

    private static RomIdentity? Identify(Stream file, SystemId system)
    {
        if (system == SystemId.Psp) return IdentifyPsp(file);
        if (file.Length < 1024 || file.Length > (system == SystemId.Genesis ? 16 << 20 : LargestCartridge)) return null;
        var data = new byte[file.Length];
        file.Position = 0;
        file.ReadExactly(data);

        var content = Normalize(data, system);
        if (content is null) return null;
        string[] keys = [Crc(content), Crc(data)];
        if (system == SystemId.GameBoy) system = WhichGameBoy(content, keys);
        if (system == SystemId.Ds) keys = [.. keys, System.Text.Encoding.ASCII.GetString(content, 0x0C, 4)]; // the code printed on the card
        return new RomIdentity(system, MakeId(system, content), [.. keys.Distinct()], null, null);
    }

    /// <summary>Some games run on both. The game lists say which console each was sold for; the header decides for the rest.</summary>
    private static SystemId WhichGameBoy(byte[] data, string[] keys) =>
        GameDatabase.Find(SystemId.GameBoy, keys) is not null ? SystemId.GameBoy
        : GameDatabase.Find(SystemId.GameBoyColor, keys) is not null || (data[0x143] & 0x80) != 0 ? SystemId.GameBoyColor : SystemId.GameBoy;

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
            case SystemId.GameBoy:
                return data.AsSpan(0x104).StartsWith((ReadOnlySpan<byte>)[0xCE, 0xED, 0x66, 0x66]) ? data : null;
            case SystemId.Gba:
                return data[0xB2] == 0x96 ? data : null;
            case SystemId.Ds:
                return Crc16(data.AsSpan(0, 0x15E)) == BitConverter.ToUInt16(data, 0x15E) ? data : null;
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
        var system = SystemId.Psp;
        string serial = new([.. (info?.Serial ?? "").ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)]);
        if (info is null)
        {
            Span<byte> magic = stackalloc byte[4];
            file.Position = 0;
            if (file.ReadAtLeast(magic, 4, false) < 4 || !magic.SequenceEqual("\u007FELF"u8)) return null;
            // Programs for the PlayStation 2 look the same but for its processor's mark.
            if (file.Length > 0x34 && (DiscImage.ReadAt(file, 0x24, 4)[2] & 0xFF) == 0x92) system = SystemId.Ps2;
        }
        // Homebrew often shares a placeholder serial, so tell those apart by content.
        bool retail = serial.Length == 9 && serial[0] is 'U' or 'N' && serial != "UCJS10041";
        if (retail) return new RomIdentity(SystemId.Psp, "psp-" + serial.ToLowerInvariant(), [serial], info!.Title, info.IconPng);
        var start = new byte[(int)Math.Min(file.Length, 1 << 20)];
        file.Position = 0;
        file.ReadExactly(start);
        return new RomIdentity(system, MakeId(system, [.. start, .. BitConverter.GetBytes(file.Length)]), serial.Length > 0 ? [serial] : [], info?.Title, info?.IconPng);
    }

    internal static string MakeId(SystemId system, byte[] content) =>
        $"{system.ToString().ToLowerInvariant()}-{Convert.ToHexStringLower(SHA1.HashData(content))[..20]}";

    /// <summary>The checksum in a Nintendo DS header.</summary>
    private static ushort Crc16(ReadOnlySpan<byte> data)
    {
        int crc = 0xFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xA001 : crc >> 1;
        }
        return (ushort)crc;
    }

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
