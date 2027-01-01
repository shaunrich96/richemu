using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace RichEmu.Tests.Library;

/// <summary>Builds small PSP files: a disc image, its compressed form, and a downloadable package.</summary>
public static class PspTestDisc
{
    public static readonly byte[] Icon = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3, 4, 5];

    public static byte[] Sfo(string serial, string title)
    {
        (string Key, string Value)[] entries = [("DISC_ID", serial), ("TITLE", title)];
        var keys = new MemoryStream(); var values = new MemoryStream(); var index = new MemoryStream();
        foreach (var (key, value) in entries)
        {
            byte[] v = Encoding.UTF8.GetBytes(value + "\0");
            var e = new byte[16];
            BinaryPrimitives.WriteUInt16LittleEndian(e, (ushort)keys.Length);
            e[2] = 4; e[3] = 2;
            BinaryPrimitives.WriteInt32LittleEndian(e.AsSpan(4), v.Length);
            BinaryPrimitives.WriteInt32LittleEndian(e.AsSpan(8), v.Length);
            BinaryPrimitives.WriteInt32LittleEndian(e.AsSpan(12), (int)values.Length);
            index.Write(e); keys.Write(Encoding.ASCII.GetBytes(key + "\0")); values.Write(v);
        }
        var header = new byte[20];
        "\0PSF"u8.CopyTo(header);
        header[4] = 1; header[5] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), 20 + (int)index.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), 20 + (int)index.Length + (int)keys.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), entries.Length);
        return [.. header, .. index.ToArray(), .. keys.ToArray(), .. values.ToArray()];
    }

    public static byte[] Iso(string serial, string title, bool withProgram = false)
    {
        const int s = 2048;
        var disc = new byte[24 * s];
        byte[] sfo = Sfo(serial, title);
        byte[] Record(string name, int at, int size, bool folder)
        {
            var r = new byte[(33 + name.Length + 1) & ~1];
            r[0] = (byte)r.Length;
            BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(2), at);
            BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(10), size);
            r[25] = (byte)(folder ? 2 : 0);
            r[32] = (byte)name.Length;
            Encoding.ASCII.GetBytes(name).CopyTo(r, 33);
            return r;
        }
        disc[16 * s] = 1;
        "CD001"u8.CopyTo(disc.AsSpan(16 * s + 1));
        Record("\0", 18, s, true).CopyTo(disc, 16 * s + 156);
        Record("PSP_GAME", 19, s, true).CopyTo(disc, 18 * s);
        byte[] a = Record("PARAM.SFO", 20, sfo.Length, false), b = Record("ICON0.PNG", 21, Icon.Length, false);
        a.CopyTo(disc, 19 * s); b.CopyTo(disc, 19 * s + a.Length);
        if (withProgram)
        {
            Record("SYSDIR", 22, s, true).CopyTo(disc, 19 * s + a.Length + b.Length);
            Record("EBOOT.BIN", 23, 1000, false).CopyTo(disc, 22 * s);
            for (int i = 0; i < 1000; i++) disc[23 * s + i] = (byte)(i * 7);
            BinaryPrimitives.WriteInt32LittleEndian(disc.AsSpan(16 * s + 80), 24);
        }
        sfo.CopyTo(disc, 20 * s); Icon.CopyTo(disc, 21 * s);
        return disc;
    }

    public static byte[] Cso(byte[] iso)
    {
        int blocks = iso.Length / 2048;
        var body = new MemoryStream();
        var index = new byte[(blocks + 1) * 4];
        int start = 24 + index.Length;
        for (int i = 0; i < blocks; i++)
        {
            bool stored = i % 5 == 0; // real files mix compressed and plain blocks
            BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(i * 4), (uint)(start + body.Length) | (stored ? 0x80000000 : 0));
            if (stored) body.Write(iso, i * 2048, 2048);
            else using (var d = new DeflateStream(body, CompressionLevel.Fastest, leaveOpen: true)) d.Write(iso, i * 2048, 2048);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(blocks * 4), (uint)(start + body.Length));
        var header = new byte[24];
        "CISO"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 24);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(8), iso.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 2048);
        header[20] = 1;
        return [.. header, .. index, .. body.ToArray()];
    }

    public static byte[] Pbp(string serial, string title)
    {
        byte[] sfo = Sfo(serial, title);
        var header = new byte[40];
        "\0PBP"u8.CopyTo(header);
        int icon = 40 + sfo.Length, end = icon + Icon.Length;
        int[] offsets = [40, icon, end, end, end, end, end, end];
        for (int i = 0; i < 8; i++) BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8 + i * 4), offsets[i]);
        return [.. header, .. sfo, .. Icon];
    }
}
