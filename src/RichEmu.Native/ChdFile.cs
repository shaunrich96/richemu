using System.Runtime.InteropServices;
using System.Text;

namespace RichEmu.Native;

/// <summary>Reads a compressed disc image (.chd). The PlayStation engine brings the code for it.</summary>
public sealed unsafe class ChdFile : IDisposable
{
    private readonly nint _library;
    private nint _disc;

    private ChdFile(nint library, nint disc) => (_library, _disc) = (library, disc);

    /// <summary>Null if the file is damaged or the engine is missing.</summary>
    public static ChdFile? Open(string path)
    {
        if (!NativeLibrary.TryLoad(CoreFactory.LibraryPath("richemu_pcsx"), out nint library)) return null;
        fixed (byte* name = Encoding.UTF8.GetBytes(path + '\0'))
        {
            nint disc = ((delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(library, "rich_chd_open"))(name);
            return disc == 0 ? null : new ChdFile(library, disc);
        }
    }

    /// <summary>Bytes per sector as stored: 2448 for CDs, 2048 for DVDs.</summary>
    public int SectorSize => (int)((delegate* unmanaged<nint, uint>)Export("rich_chd_unit"))(_disc);
    public long Length => (long)((delegate* unmanaged<nint, ulong>)Export("rich_chd_size"))(_disc);

    /// <summary>One line per track, such as "TRACK:1 TYPE:MODE2_RAW SUBTYPE:NONE FRAMES:1234".</summary>
    public IReadOnlyList<string> Tracks
    {
        get
        {
            var read = (delegate* unmanaged<nint, uint, byte*, uint, int>)Export("rich_chd_track");
            var tracks = new List<string>();
            var text = stackalloc byte[256];
            while (tracks.Count < 100 && read(_disc, (uint)tracks.Count, text, 256) != 0) tracks.Add(Marshal.PtrToStringUTF8((nint)text)!);
            return tracks;
        }
    }

    public void Read(long position, Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(_disc == 0, this);
        fixed (byte* data = destination)
            if (((delegate* unmanaged<nint, ulong, byte*, uint, int>)Export("rich_chd_read"))(_disc, (ulong)position, data, (uint)destination.Length) == 0)
                throw new InvalidDataException("Damaged CHD");
    }

    public void Dispose()
    {
        if (_disc != 0) ((delegate* unmanaged<nint, void>)Export("rich_chd_close"))(_disc);
        _disc = 0;
    }

    private void* Export(string name) => (void*)NativeLibrary.GetExport(_library, name);
}
