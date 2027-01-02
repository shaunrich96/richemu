using System.Runtime.InteropServices;
using System.Text;
using RichEmu.Core;

namespace RichEmu.Native;

/// <summary>Runs a game through an engine library that exports richemu_core.h.</summary>
public sealed unsafe class NativeCore : IEmulatorCore
{
    private const int ApiVersion = 2;
    private const int Players = 4;
    private static readonly EmuButton[] Buttons = Enum.GetValues<EmuButton>();
    private static readonly EmuAxis[] Axes = Enum.GetValues<EmuAxis>();
    private static NativeCore? _open;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeVideo
    {
        public uint* Pixels;
        public uint Width, Height, Pitch;
        public double Aspect;
        public ulong Frame;
    }

    private readonly delegate* unmanaged<byte*> _lastError;
    private readonly delegate* unmanaged<byte*, byte*, void> _setOption;
    private readonly delegate* unmanaged<int, byte*, byte*, nuint, int> _load;
    private readonly delegate* unmanaged<void> _unload, _reset, _runFrame;
    private readonly delegate* unmanaged<double> _frameRate;
    private readonly delegate* unmanaged<int> _sampleRate, _status;
    private readonly delegate* unmanaged<NativeVideo*, void> _getVideo;
    private readonly delegate* unmanaged<short*, int, int> _readAudio;
    private readonly delegate* unmanaged<int, int, int, void> _setButton, _setStick, _setAxis;
    private readonly delegate* unmanaged<int, double, double, int, void> _setPointer;
    private readonly delegate* unmanaged<int, ushort*, ushort*, void> _getRumble;
    private readonly delegate* unmanaged<byte*, nuint, nuint> _getState, _getSave;
    private readonly delegate* unmanaged<byte*, nuint, int> _setState;
    private readonly delegate* unmanaged<uint, byte*, uint, uint> _readMemory;
    private readonly delegate* unmanaged<int> _discCount; // null in engines whose discs can't be changed
    private readonly delegate* unmanaged<byte*, int, int, int> _insertDisc;
    private bool _loaded;

    public NativeCore(SystemId system, string libraryPath)
    {
        System = system;
        nint library;
        try { library = NativeLibrary.Load(libraryPath); }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException)
        {
            throw new EmulationException($"The engine \"{Path.GetFileName(libraryPath)}\" could not be started. {e.Message}");
        }
        void* Export(string name) => (void*)NativeLibrary.GetExport(library, name);

        int version = ((delegate* unmanaged<int>)Export("rich_api_version"))();
        if (version != ApiVersion) throw new EmulationException("This engine belongs to a different version of RichEMU.");
        _lastError = (delegate* unmanaged<byte*>)Export("rich_last_error");
        _setOption = (delegate* unmanaged<byte*, byte*, void>)Export("rich_set_option");
        _load = (delegate* unmanaged<int, byte*, byte*, nuint, int>)Export("rich_load");
        _unload = (delegate* unmanaged<void>)Export("rich_unload");
        _reset = (delegate* unmanaged<void>)Export("rich_reset");
        _runFrame = (delegate* unmanaged<void>)Export("rich_run_frame");
        _frameRate = (delegate* unmanaged<double>)Export("rich_frame_rate");
        _sampleRate = (delegate* unmanaged<int>)Export("rich_sample_rate");
        _status = (delegate* unmanaged<int>)Export("rich_status");
        _getVideo = (delegate* unmanaged<NativeVideo*, void>)Export("rich_get_video");
        _readAudio = (delegate* unmanaged<short*, int, int>)Export("rich_read_audio");
        _setButton = (delegate* unmanaged<int, int, int, void>)Export("rich_set_button");
        _setStick = (delegate* unmanaged<int, int, int, void>)Export("rich_set_stick");
        _setAxis = (delegate* unmanaged<int, int, int, void>)Export("rich_set_axis");
        _setPointer = (delegate* unmanaged<int, double, double, int, void>)Export("rich_set_pointer");
        _getRumble = (delegate* unmanaged<int, ushort*, ushort*, void>)Export("rich_get_rumble");
        _getState = (delegate* unmanaged<byte*, nuint, nuint>)Export("rich_get_state");
        _getSave = (delegate* unmanaged<byte*, nuint, nuint>)Export("rich_get_save");
        _setState = (delegate* unmanaged<byte*, nuint, int>)Export("rich_set_state");
        _readMemory = (delegate* unmanaged<uint, byte*, uint, uint>)Export("rich_read_memory");
        if (!NativeLibrary.TryGetExport(library, "rich_insert_disc", out nint insert)) return;
        _insertDisc = (delegate* unmanaged<byte*, int, int, int>)insert;
        _discCount = (delegate* unmanaged<int>)Export("rich_disc_count");
    }

    public SystemId System { get; }
    public double FramesPerSecond => _frameRate();
    public int SampleRate => _sampleRate();
    public GameStatus Status => (GameStatus)_status();

    public void SetOption(string name, string value)
    {
        fixed (byte* n = Utf8(name), v = Utf8(value)) _setOption(n, v);
    }

    public void Load(string romPath, CorePaths paths, ReadOnlySpan<byte> save)
    {
        if (_open is not null && _open != this)
            throw new InvalidOperationException("Another game is already open in this process.");
        SetOption("resources", paths.Resources);
        SetOption("data", paths.Data);
        SetOption("system", paths.System);
        fixed (byte* path = Utf8(romPath), s = save)
        {
            if (_load((int)System, path, s, (nuint)save.Length) == 0) throw Error();
        }
        _open = this;
        _loaded = true;
    }

    public void RunFrame(IInputState input)
    {
        RequireLoaded();
        for (int player = 0; player < Players; player++)
        {
            foreach (var button in Buttons) _setButton(player, (int)button, input.Button(player, button) ? 1 : 0);
            var (x, y) = input.Stick(player);
            _setStick(player, x, y);
            foreach (var axis in Axes) _setAxis(player, (int)axis, input.Axis(player, axis));
            var pointer = input.Pointer(player);
            _setPointer(player, pointer.X, pointer.Y, pointer.Pressed ? 1 : 0);
        }
        _runFrame();
    }

    public VideoFrame Video
    {
        get
        {
            RequireLoaded();
            NativeVideo video;
            _getVideo(&video);
            return new VideoFrame(new ReadOnlySpan<uint>(video.Pixels, checked((int)(video.Width * video.Height))),
                (int)video.Width, (int)video.Height, video.Aspect, video.Frame);
        }
    }

    public int ReadAudio(Span<short> stereo)
    {
        RequireLoaded();
        fixed (short* samples = stereo) return _readAudio(samples, stereo.Length / 2);
    }

    public (ushort Strong, ushort Weak) Rumble(int player)
    {
        ushort strong, weak;
        _getRumble(player, &strong, &weak);
        return (strong, weak);
    }

    public byte[] SaveState()
    {
        byte[] state = ReadBlob(_getState);
        return state.Length > 0 ? state : throw new EmulationException("This game's state can't be saved right now.");
    }
    public byte[] GetSave() => ReadBlob(_getSave);

    public void LoadState(ReadOnlySpan<byte> state)
    {
        RequireLoaded();
        fixed (byte* data = state) if (_setState(data, (nuint)state.Length) == 0) throw Error();
    }

    public int ReadMemory(uint address, Span<byte> destination)
    {
        if (!_loaded) return 0;
        fixed (byte* data = destination) return (int)_readMemory(address, data, (uint)destination.Length);
    }

    public void Reset()
    {
        RequireLoaded();
        _reset();
    }

    public int DiscsInside => _discCount == null ? 1 : _discCount();

    public void InsertDisc(string path, int inside, bool openLid)
    {
        RequireLoaded();
        if (_insertDisc == null) throw new EmulationException("This console's discs can't be changed.");
        fixed (byte* file = Utf8(path)) if (_insertDisc(file, inside, openLid ? 1 : 0) == 0) throw Error();
    }

    public void Dispose()
    {
        if (!_loaded) return;
        _unload();
        _loaded = false;
        _open = null;
    }

    private byte[] ReadBlob(delegate* unmanaged<byte*, nuint, nuint> read)
    {
        RequireLoaded();
        // The size can change between calls, so retry until the buffer fits.
        nuint size = read(null, 0);
        while (true)
        {
            var buffer = new byte[size];
            nuint actual;
            fixed (byte* data = buffer) actual = read(data, size);
            if (actual <= size) return actual == size ? buffer : buffer[..(int)actual];
            size = actual;
        }
    }

    private EmulationException Error()
    {
        var message = Marshal.PtrToStringUTF8((nint)_lastError());
        // The engines speak of PCs.
        if (OperatingSystem.IsAndroid() && message?.IndexOf(" games need a graphics card") is > 0 and var end) message = message[..end] + " games need a graphics chip with good Vulkan support, which this phone doesn't seem to have.";
        return new EmulationException(string.IsNullOrEmpty(message) ? "The engine reported an unknown error." : message);
    }

    private void RequireLoaded()
    {
        if (!_loaded) throw new InvalidOperationException("No game is open.");
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + '\0');
}
