namespace RichEmu.Core;

public enum SystemId { Nes, Snes, Genesis, N64, Psp }

/// <summary>Every button on the five consoles' pads. Values match rich_button in richemu_core.h.</summary>
public enum EmuButton
{
    Up, Down, Left, Right, A, B, C, X, Y, Z, L, R, Select, Start, Mode,
    CUp, CDown, CLeft, CRight, Cross, Circle, Square, Triangle,
}

public enum GameStatus { Running, Ended, Crashed }

public interface IInputState
{
    bool Button(int player, EmuButton button);
    /// <summary>-32768..32767; right and down are positive.</summary>
    (short X, short Y) Stick(int player);
}

/// <summary>Where an engine finds its own data files and where it may write.</summary>
public sealed record CorePaths(string Resources, string Data);

/// <summary>One picture as 0xAARRGGBB. The pixels are only valid until the engine is next called.</summary>
public readonly ref struct VideoFrame(ReadOnlySpan<uint> pixels, int width, int height, double aspect, ulong number)
{
    public ReadOnlySpan<uint> Pixels { get; } = pixels;
    public int Width { get; } = width;
    public int Height { get; } = height;
    /// <summary>Display width divided by display height.</summary>
    public double Aspect { get; } = aspect;
    public ulong Number { get; } = number;
}

/// <summary>A game or its data could not be used. The message is written for the player.</summary>
public sealed class EmulationException(string message) : Exception(message);

/// <summary>A running game. Engines keep global state, so only one may be open per process.</summary>
public interface IEmulatorCore : IDisposable
{
    SystemId System { get; }
    double FramesPerSecond { get; }
    int SampleRate { get; }
    /// <summary>PSP games can close themselves, and any engine can hit something it not run.</summary>
    GameStatus Status { get; }
    void Load(string romPath, CorePaths paths, ReadOnlySpan<byte> save);
    void RunFrame(IInputState input);
    VideoFrame Video { get; }
    /// <summary>Fills interleaved stereo samples and returns how many stereo frames were written.</summary>
    int ReadAudio(Span<short> stereo);
    (ushort Strong, ushort Weak) Rumble(int player);
    byte[] SaveState();
    void LoadState(ReadOnlySpan<byte> state);
    /// <summary>The game's battery or memory card contents; empty if it has none.</summary>
    byte[] GetSave();
    /// <summary>Reads using RetroAchievements addresses. Returns the number of bytes read.</summary>
    int ReadMemory(uint address, Span<byte> destination);
    void Reset();
}
