using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using RichEmu.Core;

namespace RichEmu.Library;

/// <summary>Works out which console a disc is for, and which game it is, from what the disc says about itself.</summary>
public static partial class DiscIdentifier
{
    private static readonly HashSet<string> Types = new([".iso", ".cue", ".chd", ".gdi", ".cdi", ".bin", ".gcm", ".rvz", ".gcz", ".wia", ".ciso", ".pbp", ".xiso", ".cso"], StringComparer.OrdinalIgnoreCase);

    public static bool IsCartridge(this SystemId system) => system is SystemId.Nes or SystemId.Snes or SystemId.Genesis or SystemId.N64
        or SystemId.GameBoy or SystemId.GameBoyColor or SystemId.Gba or SystemId.Ds;

    /// <summary>A .bin file is usually a cartridge, or a piece of a disc that its .cue file stands for.</summary>
    internal static bool MayBeDisc(string path, Stream file)
    {
        string type = Path.GetExtension(path);
        if (!Types.Contains(type)) return false;
        if (!type.Equals(".bin", StringComparison.OrdinalIgnoreCase)) return true;
        var start = Head(file, 0, 16);
        if (!start.AsSpan().StartsWith((ReadOnlySpan<byte>)[0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0])) return false;
        string folder = Path.GetDirectoryName(path)!;
        return !new[] { "*.cue", "*.gdi" }.SelectMany(kind => Directory.EnumerateFiles(folder, kind, new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }))
            .SelectMany(DiscImage.Parts).Any(part => Path.GetFullPath(part).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
    }

    internal static RomIdentity? Identify(string path, Stream file)
    {
        string type = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            switch (type)
            {
                case ".rvz" or ".wia" or ".ciso" or ".gcz": return GameCube(GameCubeStart(path, file));
                case ".cdi": return Cdi(file);
                case ".pbp": return Eboot(file);
            }
            if (type is ".iso" or ".gcm" && GameCube(GameCubeStart(path, file)) is { } found) return found;
            if (type is ".iso" or ".xiso" && Xbox(file) is { } xbox) return xbox;
            if (type == ".xiso") return null;
            if (type == ".cso") using (var disc = PspFiles.OpenDisc(path)) return FromTrack(disc);
            foreach (var track in DiscImage.DataTracks(path))
                using (track)
                    try { if (FromTrack(track) is { } disc) return disc; }
                    catch (Exception e) when (IsDamage(e)) { } // the game can still be in the next one
        }
        catch (Exception e) when (IsDamage(e)) { }
        return null;
    }

    private static bool IsDamage(Exception e) => e is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException or IndexOutOfRangeException;

    /// <summary>The first 128 bytes of a GameCube disc, which name the game and its version, from any kind of image.</summary>
    internal static byte[] GameCubeStart(string path, Stream file) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".rvz" or ".wia" => Head(file, 0x58, 0x80),
        ".ciso" => Head(file, 0x8000, 0x80),
        ".gcz" => GczStart(file),
        _ => Head(file, 0, 0x80),
    };

    private const long XboxPart = 0x18300000; // where the game part starts on a whole disc

    private static bool IsXbox(Stream file, long start) => file.Length >= start + 0x10800 && DiscImage.ReadAt(file, start + 0x10000, 20).AsSpan().SequenceEqual("MICROSOFT*XBOX*MEDIA"u8);

    private static RomIdentity? Xbox(Stream file)
    {
        long start = IsXbox(file, 0) ? 0 : IsXbox(file, XboxPart) ? XboxPart : -1;
        if (start < 0) return null;
        uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
        var info = DiscImage.ReadAt(file, start + 0x10014, 8);
        var folder = DiscImage.ReadAt(file, start + U32(info, 0) * 2048L, (int)Math.Min(U32(info, 4), 1 << 20));
        // The folder is a tree; every file's place in it is a multiple of 4 from the start.
        for (int at = 0; at + 14 < folder.Length;)
        {
            int length = folder[at + 13];
            if (length is 0 or 255 || at + 14 + length > folder.Length) { at += 4; continue; }
            if (Encoding.ASCII.GetString(folder, at + 14, length).Equals("default.xbe", StringComparison.OrdinalIgnoreCase))
            {
                long program = start + U32(folder, at + 4) * 2048L;
                var head = DiscImage.ReadAt(file, program, 0x180);
                if (!head.AsSpan(0, 4).SequenceEqual("XBEH"u8)) return null;
                var certificate = DiscImage.ReadAt(file, program + U32(head, 0x118) - U32(head, 0x104), 0x5C);
                uint number = U32(certificate, 8);
                string title = Encoding.Unicode.GetString(certificate, 12, 80).TrimEnd('\0', ' ');
                // The number is the maker's two letters and a serial number, as on the disc: 0x4D530004 is MS004.
                char a = (char)(number >> 24), b = (char)(number >> 16 & 0xFF);
                string code = char.IsAsciiLetterOrDigit(a) && char.IsAsciiLetterOrDigit(b) ? $"{a}{b}{number & 0xFFFF:000}" : "";
                string id = number != 0 ? $"xbox-{number:x8}" : RomIdentifier.MakeId(SystemId.Xbox, certificate);
                return new RomIdentity(SystemId.Xbox, id, code.Length > 0 ? [code] : [], title.Length > 0 ? title : null, null);
            }
            at += (14 + length + 3) & ~3;
        }
        return null;
    }

    private static RomIdentity? FromTrack(Stream track)
    {
        var start = Head(track, 0, 0x100);
        if (Sega(start) is { } sega) return sega;
        // A PlayStation disc names its program, which is called after the serial number: BOOT = cdrom:\SLUS_000.67;1
        if (DiscImage.ReadFile(track, "SYSTEM.CNF") is { } settings)
        {
            var boot = BootLine().Match(Encoding.ASCII.GetString(settings));
            if (!boot.Success) return null;
            var system = boot.Groups[1].Success ? SystemId.Ps2 : SystemId.Ps1; // PlayStation 2 discs say BOOT2 = cdrom0:
            string serial = Plain(boot.Groups[2].Value);
            return SerialShape().IsMatch(serial) ? Found(system, serial, serial, null) : Unnamed(system, track, null);
        }
        if (DiscImage.ReadFile(track, "PS3_DISC.SFB") is { } label) return Ps3Files.FromDisc(track, label);
        if (DiscImage.ReadFile(track, "PSX.EXE") is not null) return Unnamed(SystemId.Ps1, track, null);
        // PSP games in a .chd file.
        var psp = PspFiles.Read(track);
        string code = Plain(psp?.Serial ?? "");
        return psp is not null && code.Length == 9 ? new RomIdentity(SystemId.Psp, "psp-" + code.ToLowerInvariant(), [code], psp.Title, psp.IconPng) : null;
    }

    /// <summary>Saturn and Dreamcast discs begin with a form that Sega had every game fill in.</summary>
    private static RomIdentity? Sega(ReadOnlySpan<byte> form)
    {
        string Text(ReadOnlySpan<byte> part) => Spaces().Replace(Encoding.ASCII.GetString(part).Replace('\0', ' '), " ").Trim();
        bool saturn = form.StartsWith("SEGA SEGASATURN"u8);
        if (!saturn && !form.StartsWith("SEGA SEGAKATANA"u8) || form.Length < 0x100) return null;
        string product = Plain(Text(form.Slice(saturn ? 0x20 : 0x40, 10)));
        if (product.StartsWith("MK")) product = product[2..];
        string title = Text(saturn ? form.Slice(0x60, 0x70) : form.Slice(0x80, 0x80));
        // All the discs of a game share its number, and only the form tells them apart: CD-2/3.
        var disc = DiscNumber().Match(Text(saturn ? form.Slice(0x38, 8) : form.Slice(0x25, 11)));
        string extra = disc.Success && disc.Groups[1].Value != "1" ? "-disc" + disc.Groups[1].Value : "";
        var system = saturn ? SystemId.Saturn : SystemId.Dreamcast;
        if (product.Length == 0) return new RomIdentity(system, RomIdentifier.MakeId(system, form.ToArray()), [], title, null);
        return Found(system, product, product + extra, title);
    }

    private static RomIdentity? GameCube(ReadOnlySpan<byte> start)
    {
        if (start.Length < 0x80 || BinaryPrimitives.ReadUInt32BigEndian(start[0x1C..]) != 0xC2339F3D) return null;
        string code = Encoding.ASCII.GetString(start[..4]);
        string title = Encoding.Latin1.GetString(start.Slice(0x20, 0x60)).Split('\0')[0].Trim();
        string extra = start[6] > 0 ? $"-disc{start[6] + 1}" : "";
        return CodeShape().IsMatch(code) ? Found(SystemId.GameCube, code, Plain(Encoding.ASCII.GetString(start[..6])) + extra, title)
            : new RomIdentity(SystemId.GameCube, RomIdentifier.MakeId(SystemId.GameCube, start.ToArray()), [], title, null);
    }

    /// <summary>PlayStation games from Sony's PSP store; PSP games in the same wrapper are not for us.</summary>
    private static RomIdentity? Eboot(Stream file)
    {
        var header = Head(file, 0, 40);
        if (header.Length < 40 || !header.AsSpan().StartsWith("\0PBP"u8)) return null;
        var kind = Head(file, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x24)), 8);
        if (!kind.AsSpan().SequenceEqual("PSISOIMG"u8) && !kind.AsSpan().SequenceEqual("PSTITLEI"u8)) return null;
        var info = PspFiles.Read(file);
        string serial = Plain(info?.Serial ?? "");
        return SerialShape().IsMatch(serial) ? Found(SystemId.Ps1, serial, serial, info!.Title) : Unnamed(SystemId.Ps1, file, info?.Title);
    }

    /// <summary>DiscJuggler images have no simple layout, so look for the start of the game's form.</summary>
    private static RomIdentity? Cdi(Stream file)
    {
        var mark = "SEGA SEGAKATANA SEGA ENTERPRISES"u8;
        var buffer = new byte[4 << 20];
        file.Position = 0;
        for (int kept = 0; ;)
        {
            int read = file.ReadAtLeast(buffer.AsSpan(kept), buffer.Length - kept, false) + kept;
            int at = buffer.AsSpan(0, read).IndexOf(mark);
            if (at >= 0 && at + 0x100 <= read) return Sega(buffer.AsSpan(at, 0x100));
            if (read < buffer.Length) return null;
            kept = 0x100;
            buffer.AsSpan(read - kept, kept).CopyTo(buffer);
        }
    }

    private static byte[] GczStart(Stream file)
    {
        var header = Head(file, 0, 40);
        if (header.Length < 40 || BinaryPrimitives.ReadUInt32LittleEndian(header) != 0xB10BC001) return [];
        uint blocks = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(28));
        ulong first = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(32));
        long at = 32 + blocks * 12L + (long)(first & long.MaxValue);
        if (first > long.MaxValue) return Head(file, at, 0x80);
        file.Position = at;
        using var inflate = new ZLibStream(file, CompressionMode.Decompress, leaveOpen: true);
        var start = new byte[0x80];
        inflate.ReadExactly(start);
        return start;
    }

    private static RomIdentity Found(SystemId system, string serial, string id, string? title) =>
        new(system, $"{system.ToString().ToLowerInvariant()}-{id.ToLowerInvariant()}", [serial], title, null);

    private static RomIdentity Unnamed(SystemId system, Stream disc, string? title) =>
        new(system, RomIdentifier.MakeId(system, [.. Head(disc, 0, 1 << 20), .. BitConverter.GetBytes(disc.Length)]), [], title, null);

    private static byte[] Head(Stream file, long at, int length)
    {
        var data = new byte[length];
        file.Position = at;
        int read = file.ReadAtLeast(data, length, false);
        return read == length ? data : data[..read];
    }

    private static string Plain(string text) => new([.. text.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)]);

    [GeneratedRegex(@"BOOT(2)?\s*=\s*cdrom0?:[\\/]*(?:[^\\/\s;]+[\\/])*([^\\/\s;]+)", RegexOptions.IgnoreCase)] private static partial Regex BootLine();
    [GeneratedRegex(@"^[A-Z]{4}\d{5}$")] private static partial Regex SerialShape();
    [GeneratedRegex(@"^[A-Z0-9]{4}$")] private static partial Regex CodeShape();
    [GeneratedRegex(@"(\d)/\d")] private static partial Regex DiscNumber();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
