using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RichEmu.Native;

namespace RichEmu.Library;

/// <summary>One data track of a disc image, read as plain 2048-byte sectors whatever the image's format is.</summary>
public sealed partial class DiscImage : Stream
{
    private const int Sector = 2048;
    private readonly Action<long, byte[]> _read;
    private readonly IDisposable _owner;
    private readonly long _start;
    private readonly int _stored, _skip;
    private readonly byte[] _sector = new byte[Sector];
    private long _cached = -1;

    /// <param name="read">Reads bytes of the image as stored.</param>
    /// <param name="start">Where the track starts, in bytes.</param>
    /// <param name="stored">Bytes per stored sector.</param>
    private DiscImage(IDisposable owner, Action<long, byte[]> read, long start, long length, int stored)
    {
        (_owner, _read, _start, _stored) = (owner, read, start, stored);
        Length = length / stored * Sector;
        if (stored < 2352 || length < stored) return;
        var head = new byte[16];
        read(start, head);
        // Sectors with their checksums start with a fixed pattern; the mode tells where the data follows.
        if (IsRaw(head)) _skip = head[15] == 2 ? 24 : 16;
    }

    private static bool IsRaw(ReadOnlySpan<byte> head) => head.StartsWith((ReadOnlySpan<byte>)[0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0]);

    /// <summary>The disc's data tracks in order. Each is only good until the next one is asked for.</summary>
    public static IEnumerable<DiscImage> DataTracks(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".chd" => ChdTracks(path),
        ".cue" => CueTracks(path),
        ".gdi" => GdiTracks(path),
        _ => PlainTrack(path, 0, 0),
    };

    private static IEnumerable<DiscImage> PlainTrack(string path, long start, int stored)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stored == 0)
        {
            var head = new byte[16];
            if (file.ReadAtLeast(head, 16, false) < 16) yield break;
            stored = IsRaw(head) ? 2352 : Sector;
        }
        if (start >= file.Length) yield break;
        void Read(long at, byte[] into) { file.Position = at; file.ReadExactly(into); }
        yield return new DiscImage(file, Read, start, file.Length - start, stored);
    }

    private static IEnumerable<DiscImage> CueTracks(string path)
    {
        string? file = null;
        int stored = 0;
        foreach (string line in ReadSheet(path))
        {
            if (CueFile().Match(line) is { Success: true } f) file = Path.Combine(Path.GetDirectoryName(path)!, f.Groups[1].Success ? f.Groups[1].Value : f.Groups[2].Value);
            else if (CueTrack().Match(line) is { Success: true } t) stored = t.Groups[1].Value.StartsWith("MODE", StringComparison.OrdinalIgnoreCase) ? int.Parse(t.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            else if (stored > 0 && file is not null && CueIndex().Match(line) is { Success: true } i && File.Exists(file))
            {
                int Number(int group) => int.Parse(i.Groups[group].Value, CultureInfo.InvariantCulture);
                foreach (var track in PlainTrack(file, ((Number(1) * 60L + Number(2)) * 75 + Number(3)) * stored, stored)) yield return track;
            }
        }
    }

    private static IEnumerable<DiscImage> GdiTracks(string path)
    {
        foreach (string line in ReadSheet(path).Skip(1))
            if (GdiTrack().Match(line) is { Success: true } t && t.Groups[1].Value == "4")
            {
                string file = Path.Combine(Path.GetDirectoryName(path)!, t.Groups[3].Success ? t.Groups[3].Value : t.Groups[4].Value);
                if (!File.Exists(file)) continue;
                foreach (var track in PlainTrack(file, 0, int.Parse(t.Groups[2].Value, CultureInfo.InvariantCulture))) yield return track;
            }
    }

    private static IEnumerable<DiscImage> ChdTracks(string path)
    {
        using var chd = ChdFile.Open(path);
        if (chd is null) yield break;
        void Read(long at, byte[] into) => chd.Read(at, into);
        int stored = chd.SectorSize;
        if (stored == Sector) { yield return new DiscImage(chd, Read, 0, chd.Length, stored); yield break; }
        if (stored < Sector) yield break; // not a disc
        long frame = 0;
        foreach (string track in chd.Tracks)
        {
            if (ChdTrack().Match(track) is not { Success: true } t) continue;
            long frames = long.Parse(t.Groups[2].Value, CultureInfo.InvariantCulture);
            if (t.Groups[1].Value != "AUDIO") yield return Track(path, frame * stored, frames * stored, stored);
            frame += (frames + 3) / 4 * 4; // tracks are padded to groups of four sectors
        }
    }

    /// <summary>Each track has the file to itself, because closing a track closes that too.</summary>
    private static DiscImage Track(string path, long start, long length, int stored)
    {
        var chd = ChdFile.Open(path) ?? throw new InvalidDataException("The disc can no longer be read.");
        return new DiscImage(chd, (at, into) => chd.Read(at, into), start, length, stored);
    }

    /// <summary>The files that a .cue or .gdi file consists of.</summary>
    public static IEnumerable<string> Parts(string sheet)
    {
        string folder = Path.GetDirectoryName(sheet)!;
        bool gdi = Path.GetExtension(sheet).Equals(".gdi", StringComparison.OrdinalIgnoreCase);
        foreach (string line in ReadSheet(sheet))
        {
            var match = (gdi ? GdiTrack() : CueFile()).Match(line);
            if (!match.Success) continue;
            var name = gdi ? match.Groups[3].Success ? match.Groups[3] : match.Groups[4] : match.Groups[1].Success ? match.Groups[1] : match.Groups[2];
            yield return Path.Combine(folder, name.Value);
        }
    }

    private static string[] ReadSheet(string path) =>
        new FileInfo(path).Length > 1 << 20 ? [] : File.ReadAllLines(path); // a real one has a few lines

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (Position >= Length) return 0;
        long number = Position / Sector;
        if (number != _cached)
        {
            _cached = -1;
            _read(_start + number * _stored + _skip, _sector);
            _cached = number;
        }
        int within = (int)(Position % Sector), part = Math.Min(count, Sector - within);
        _sector.AsSpan(within, part).CopyTo(buffer.AsSpan(offset));
        Position += part;
        return part;
    }

    /// <summary>Finds a file in the disc's file system. Null if it isn't there.</summary>
    public static byte[]? ReadFile(Stream disc, params string[] path)
    {
        if (disc.Length < 17 * Sector) return null;
        var volume = ReadAt(disc, 16 * Sector, Sector);
        if (!volume.AsSpan(1, 5).SequenceEqual("CD001"u8)) return null;
        var (at, size) = Extent(volume.AsSpan(156));
        foreach (string name in path)
        {
            var directory = ReadAt(disc, (long)at * Sector, size);
            (uint, int)? next = null;
            for (int i = 0; i < directory.Length;)
            {
                int length = directory[i];
                if (length == 0) { i = (i / Sector + 1) * Sector; continue; } // entries never cross sectors
                string entry = Encoding.ASCII.GetString(directory, i + 33, directory[i + 32]).Split(';')[0];
                if (entry.Equals(name, StringComparison.OrdinalIgnoreCase)) { next = Extent(directory.AsSpan(i)); break; }
                i += length;
            }
            if (next is null) return null;
            (at, size) = next.Value;
        }
        return ReadAt(disc, (long)at * Sector, size);
    }

    private static (uint At, int Size) Extent(ReadOnlySpan<byte> record) =>
        (BinaryPrimitives.ReadUInt32LittleEndian(record[2..]), checked((int)BinaryPrimitives.ReadUInt32LittleEndian(record[10..])));

    internal static byte[] ReadAt(Stream stream, long at, int length)
    {
        if (at < 0 || length < 0 || at + length > stream.Length || length > 16 << 20) throw new InvalidDataException("Damaged file");
        var data = new byte[length];
        stream.Position = at;
        stream.ReadExactly(data);
        return data;
    }

    public override long Length { get; }
    public override long Position { get; set; }
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => Length + offset,
    };
    protected override void Dispose(bool disposing) { if (disposing) _owner.Dispose(); base.Dispose(disposing); }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    [GeneratedRegex("""^\s*FILE\s+(?:"([^"]+)"|(\S+))""", RegexOptions.IgnoreCase)] private static partial Regex CueFile();
    [GeneratedRegex(@"^\s*TRACK\s+\d+\s+(MODE\d/(\d+)|\S+)", RegexOptions.IgnoreCase)] private static partial Regex CueTrack();
    [GeneratedRegex(@"^\s*INDEX\s+0*1\s+(\d+):(\d+):(\d+)", RegexOptions.IgnoreCase)] private static partial Regex CueIndex();
    [GeneratedRegex("""^\s*\d+\s+\d+\s+(\d+)\s+(\d+)\s+(?:"([^"]+)"|(\S+))""")] private static partial Regex GdiTrack();
    [GeneratedRegex(@"TYPE:(\S+).*?FRAMES:(\d+)")] private static partial Regex ChdTrack();
}
