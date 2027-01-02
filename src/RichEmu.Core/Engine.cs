namespace RichEmu.Core;

public enum SystemId { Nes, Snes, Genesis, N64, Psp, GameBoy, GameBoyColor, Gba, Ds, Ps1, Saturn, Dreamcast, GameCube, Xbox, Vita, Ps2, Ps3 }

public static class Systems
{
    public static bool HasTouchScreen(this SystemId system) => system is SystemId.Ds or SystemId.Vita;

    /// <summary>Consoles that were connected to a television, unlike handhelds with a screen of their own.</summary>
    public static bool UsedTelevision(this SystemId system) => system is not (SystemId.Psp or SystemId.GameBoy or SystemId.GameBoyColor or SystemId.Gba or SystemId.Ds or SystemId.Vita);

    /// <summary>Whether RichEMU can store a running game. The PS Vita's and PlayStation 3's engines can't; their games only save by themselves.</summary>
    public static bool HasStates(this SystemId system) => system is not (SystemId.Vita or SystemId.Ps3);

    /// <summary>Whether the engine can show what a button does sooner than the console did ("run_ahead" in richemu_core.h).</summary>
    public static bool CanRespondFaster(this SystemId system) => system is SystemId.Nes or SystemId.Snes or SystemId.Genesis or SystemId.GameBoy or SystemId.GameBoyColor or SystemId.Gba;
}

/// <summary>Every button on the consoles' pads. Values match rich_button in richemu_core.h.</summary>
public enum EmuButton
{
    Up, Down, Left, Right, A, B, C, X, Y, Z, L, R, Select, Start, Mode,
    CUp, CDown, CLeft, CRight, Cross, Circle, Square, Triangle,
    L2, R2, L3, R3,
}

/// <summary>Analog inputs besides the main stick. Values match rich_axis in richemu_core.h.</summary>
public enum EmuAxis { RightX, RightY, LeftTrigger, RightTrigger }

/// <summary>A finger, stylus, mouse or light gun aimed at the picture.</summary>
/// <param name="X">0 at the picture's left edge, 1 at its right. Outside that range is off the screen.</param>
/// <param name="Y">0 at the picture's top edge, 1 at its bottom.</param>
/// <param name="Pressed">The stylus is touching, or the trigger is pulled.</param>
public readonly record struct PointerState(double X, double Y, bool Pressed)
{
    public static PointerState None => new(-1, -1, false);
}

public enum GameStatus { Running, Ended, Crashed }

public interface IInputState
{
    bool Button(int player, EmuButton button);
    /// <summary>-32768..32767; right and down are positive.</summary>
    (short X, short Y) Stick(int player);
    /// <summary>Right stick: -32768..32767, right and down positive. Triggers: 0..32767.</summary>
    short Axis(int player, EmuAxis axis) => 0;
    PointerState Pointer(int player) => PointerState.None;
}

/// <summary>Where an engine finds its own data files and where it may write, and where the person keeps BIOS files.</summary>
public sealed record CorePaths(string Resources, string Data, string System = "");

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
    /// <summary>How many discs the game's file holds; some files hold all discs of a game.</summary>
    int DiscsInside => 1;
    /// <summary>Puts another disc in the console. The old one stays if this fails.</summary>
    /// <param name="inside">Which disc of a file that holds several, from 0.</param>
    /// <param name="openLid">Lets the game see the lid open and close, as when a person changes the disc.</param>
    void InsertDisc(string path, int inside, bool openLid) => throw new EmulationException("This console's discs can't be changed.");
}
