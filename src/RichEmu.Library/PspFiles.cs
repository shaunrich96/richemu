using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace RichEmu.Library;

public sealed record PspInfo(string? Serial, string? Title, byte[]? IconPng);

/// <summary>Reads a PSP game's own name, serial number and icon.</summary>
public static class PspFiles
{
    /// <summary>Opens a file for reading; compressed discs read as if they weren't compressed.</summary>
    public static Stream OpenDisc(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (!Path.GetExtension(path).Equals(".cso", StringComparison.OrdinalIgnoreCase)) return file;
        try { return new CsoStream(file); } catch { file.Dispose(); throw; }
    }

    public static PspInfo? Read(Stream file)
    {
        Span<byte> magic = stackalloc byte[4];
        file.Position = 0;
        if (file.ReadAtLeast(magic, 4, false) < 4) return null;
        try
        {
            if (magic.SequenceEqual("\0PBP"u8)) return ReadPbp(file);
            if (magic.SequenceEqual("CISO"u8)) return ReadDisc(new CsoStream(file)); // the caller still owns the file
            return ReadDisc(file);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static PspInfo ReadPbp(Stream file)
    {
        var header = ReadAt(file, 0, 40);
        long Offset(int i) => BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8 + i * 4));
        var sfo = ParseSfo(ReadAt(file, Offset(0), (int)(Offset(1) - Offset(0))));
        int iconSize = (int)(Offset(2) - Offset(1));
        return new PspInfo(sfo.GetValueOrDefault("DISC_ID"), sfo.GetValueOrDefault("TITLE"), iconSize > 0 ? ReadAt(file, Offset(1), iconSize) : null);
    }

    private static PspInfo? ReadDisc(Stream disc)
    {
        const int sector = 2048;
        if (disc.Length < 17 * sector) return null;
        var volume = ReadAt(disc, 16 * sector, sector);
        if (!volume.AsSpan(1, 5).SequenceEqual("CD001"u8)) return null;
        var root = Extent(volume.AsSpan(156));

        byte[]? File(params string[] path)
        {
            var (at, size) = root;
            foreach (string name in path)
            {
                var directory = ReadAt(disc, (long)at * sector, size);
                (uint, int)? next = null;
                for (int i = 0; i < directory.Length;)
                {
                    int length = directory[i];
                    if (length == 0) { i = (i / sector + 1) * sector; continue; } // entries never cross sectors
                    string entry = Encoding.ASCII.GetString(directory, i + 33, directory[i + 32]).Split(';')[0];
                    if (entry.Equals(name, StringComparison.OrdinalIgnoreCase)) { next = Extent(directory.AsSpan(i)); break; }
                    i += length;
                }
                if (next is null) return null;
                (at, size) = next.Value;
            }
            return ReadAt(disc, (long)at * sector, size);
        }

        if (File("PSP_GAME", "PARAM.SFO") is not { } data) return null;
        var sfo = ParseSfo(data);
        return new PspInfo(sfo.GetValueOrDefault("DISC_ID"), sfo.GetValueOrDefault("TITLE"), File("PSP_GAME", "ICON0.PNG"));
    }

    private static (uint At, int Size) Extent(ReadOnlySpan<byte> record) =>
        (BinaryPrimitives.ReadUInt32LittleEndian(record[2..]), checked((int)BinaryPrimitives.ReadUInt32LittleEndian(record[10..])));

    private static Dictionary<string, string> ParseSfo(byte[] data)
    {
        if (data.Length < 20 || !data.AsSpan(0, 4).SequenceEqual("\0PSF"u8)) throw new InvalidDataException("Not a PARAM.SFO");
        int U32(int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
        int keys = U32(8), values = U32(12), count = U32(16);
        var result = new Dictionary<string, string>();
        for (int i = 0; i < count; i++)
        {
            int entry = 20 + i * 16;
            int keyAt = keys + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(entry));
            bool text = data[entry + 3] == 2;
            if (!text) continue;
            string key = Encoding.ASCII.GetString(data.AsSpan(keyAt)[..data.AsSpan(keyAt).IndexOf((byte)0)]);
            result[key] = Encoding.UTF8.GetString(data.AsSpan(values + U32(entry + 12), U32(entry + 4))).TrimEnd('\0').Trim();
        }
        return result;
    }

    private static byte[] ReadAt(Stream stream, long at, int length)
    {
        if (at < 0 || length < 0 || at + length > stream.Length || length > 16 << 20) throw new InvalidDataException("Damaged file");
        var data = new byte[length];
        stream.Position = at;
        stream.ReadExactly(data);
        return data;
    }

    /// <summary>A read-only view of a compressed disc image.</summary>
    private sealed class CsoStream : Stream
    {
        private readonly Stream _file;
        private readonly uint[] _index;
        private readonly int _blockSize, _shift;
        private long _cached = -1;
        private readonly byte[] _block;

        public CsoStream(Stream file)
        {
            _file = file;
            var header = ReadAt(file, 0, 24);
            Length = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8));
            _blockSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16));
            _shift = header[21];
            if (_blockSize is < 512 or > 1 << 20 || Length <= 0 || Length > 1L << 40) throw new InvalidDataException("Damaged CSO");
            var index = ReadAt(file, 24, checked((int)((Length + _blockSize - 1) / _blockSize + 1) * 4));
            _index = new uint[index.Length / 4];
            for (int i = 0; i < _index.Length; i++) _index[i] = BinaryPrimitives.ReadUInt32LittleEndian(index.AsSpan(i * 4));
            _block = new byte[_blockSize];
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= Length) return 0;
            long number = Position / _blockSize;
            if (number != _cached)
            {
                long start = (long)(_index[number] & 0x7FFFFFFF) << _shift, end = (long)(_index[number + 1] & 0x7FFFFFFF) << _shift;
                var raw = ReadAt(_file, start, checked((int)(end - start)));
                Array.Clear(_block);
                if ((_index[number] & 0x80000000) != 0) raw.AsSpan(0, Math.Min(raw.Length, _blockSize)).CopyTo(_block);
                else using (var inflate = new DeflateStream(new MemoryStream(raw), CompressionMode.Decompress)) inflate.ReadAtLeast(_block, _blockSize, false);
                _cached = number;
            }
            int within = (int)(Position % _blockSize);
            int n = (int)Math.Min(Math.Min(count, _blockSize - within), Length - Position);
            _block.AsSpan(within, n).CopyTo(buffer.AsSpan(offset));
            Position += n;
            return n;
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
        protected override void Dispose(bool disposing) { if (disposing) _file.Dispose(); base.Dispose(disposing); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
