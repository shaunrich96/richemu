using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using RichEmu.Core;

namespace RichEmu.Library;

/// <summary>Recognizes PlayStation 3 games: a folder as it is on the disc, a whole disc image, or a file from Sony's shop.</summary>
public static partial class Ps3Files
{
    private const int LargestPart = 4 << 20;

    /// <summary>A folder is stood for by its program, PS3_GAME/USRDIR/EBOOT.BIN. Whole discs are recognized with the other discs.</summary>
    internal static RomIdentity? Identify(string path, Stream file)
    {
        try
        {
            if (Path.GetFileName(path).Equals("EBOOT.BIN", StringComparison.OrdinalIgnoreCase)) return FromFolder(path);
            if (file.Length < 0x80) return null;
            var head = DiscImage.ReadAt(file, 0, 0x80);
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".pkg" => FromPackage(file, head),
                // People's own programs: for a 64-bit PowerPC, or wrapped the way Sony does it.
                ".elf" when head.AsSpan().StartsWith("\u007FELF\u0002\u0002"u8) && head[0x13] == 21 => Unnamed(file),
                ".self" when head.AsSpan().StartsWith("SCE\0"u8) => Unnamed(file),
                _ => null,
            };
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException or IndexOutOfRangeException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal static RomIdentity? FromDisc(Stream disc, byte[] label)
    {
        // An encrypted disc still says which game it is.
        string code = Serial().Match(Encoding.ASCII.GetString(label)) is { Success: true } m ? m.Groups[1].Value + m.Groups[2].Value : "";
        try
        {
            if (DiscImage.ReadFile(disc, "PS3_GAME", "PARAM.SFO") is { } info && Describe(info, DiscImage.ReadFile(disc, "PS3_GAME", "ICON0.PNG")) is { } game) return game;
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or OverflowException or IndexOutOfRangeException) { }
        return code.Length > 0 ? Named(code, null, null) : null;
    }

    private static RomIdentity? FromFolder(string program)
    {
        string? inside = Path.GetDirectoryName(Path.GetFullPath(program));
        if (inside is null || !Path.GetFileName(inside).Equals("USRDIR", StringComparison.OrdinalIgnoreCase)) return null;
        string folder = Path.GetDirectoryName(inside)!, info = Path.Combine(folder, "PARAM.SFO"), icon = Path.Combine(folder, "ICON0.PNG");
        if (!File.Exists(info) || new FileInfo(info).Length > LargestPart) return null;
        return Describe(File.ReadAllBytes(info), File.Exists(icon) && new FileInfo(icon).Length <= LargestPart ? File.ReadAllBytes(icon) : null);
    }

    private static RomIdentity? FromPackage(Stream file, byte[] head)
    {
        if (!head.AsSpan().StartsWith("\u007FPKG"u8) || head[7] != 1) return null; // 2 is for the PSP and the PS Vita
        uint at = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(8)), count = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(12));
        for (uint i = 0; i < Math.Min(count, 64); i++)
        {
            var entry = DiscImage.ReadAt(file, at, 12);
            uint size = BinaryPrimitives.ReadUInt32BigEndian(entry.AsSpan(4));
            // What is inside: 4 is an update or something to add to a game, 5 is a game.
            if (BinaryPrimitives.ReadUInt32BigEndian(entry) == 2 && BinaryPrimitives.ReadUInt32BigEndian(entry.AsSpan(8)) != 5) return null;
            at += 8 + size;
        }
        // UP0001-NPUB30000_00-NAMEOFTHEGAME000
        var id = Serial().Match(Encoding.ASCII.GetString(head, 0x30, 0x24));
        return id.Success ? Named(id.Groups[1].Value + id.Groups[2].Value, null, null) : Unnamed(file);
    }

    private static RomIdentity? Describe(byte[] info, byte[]? icon)
    {
        var sfo = PspFiles.ParseSfo(info);
        var id = Serial().Match(sfo.GetValueOrDefault("TITLE_ID", ""));
        if (!id.Success || sfo.GetValueOrDefault("CATEGORY") == "GD") return null; // GD is an update
        string? title = sfo.GetValueOrDefault("TITLE")?.Replace('\n', ' ');
        return Named(id.Groups[1].Value + id.Groups[2].Value, title, icon is { Length: > 0 } ? icon : null);
    }

    private static RomIdentity Named(string code, string? title, byte[]? icon) => new(SystemId.Ps3, "ps3-" + code.ToLowerInvariant(), [code], title, icon);

    private static RomIdentity Unnamed(Stream file) =>
        new(SystemId.Ps3, RomIdentifier.MakeId(SystemId.Ps3, [.. DiscImage.ReadAt(file, 0, (int)Math.Min(file.Length, 1 << 20)), .. BitConverter.GetBytes(file.Length)]), [], null, null);

    [GeneratedRegex(@"([A-Z]{4})-?(\d{5})")] private static partial Regex Serial();
}
