using RichEmu.Core;
using RichEmu.Native;

namespace RichEmu.Tests.Engines;

/// <summary>Engines keep global state, so these tests run one at a time.</summary>
[CollectionDefinition("engine", DisableParallelization = true)]
public class EngineCollection;

public sealed class Held(params EmuButton[] buttons) : IInputState
{
    public short X, Y;
    public PointerState Touch { get; init; } = PointerState.None;
    public PointerState Pointer(int player) => player == 0 ? Touch : PointerState.None;
    public bool Button(int player, EmuButton button) => player == 0 && buttons.Contains(button);
    public (short X, short Y) Stick(int player) => player == 0 ? (X, Y) : ((short)0, (short)0);
}

public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("richemu-test-").FullName;
    public string File(string name, byte[] content)
    {
        string path = System.IO.Path.Combine(Path, name);
        System.IO.File.WriteAllBytes(path, content);
        return path;
    }
    public void Dispose()
    {
        // PPSSPP keeps a rejected disc open until the process ends, which stops Windows deleting it.
        try { Directory.Delete(Path, recursive: true); } catch (IOException) when (OperatingSystem.IsWindows()) { }
    }
}

public static class Engine
{
    /// <summary>Reading this makes sure the engine folder is set.</summary>
    public static string Folder => CoreFactory.EngineFolder;

    static Engine()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "RichEMU.slnx"))) root = root.Parent;
        string rid = OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsMacOS() ? "osx-arm64" : "linux-x64";
        if (Environment.GetEnvironmentVariable("RICHEMU_ENGINES") is null)
            Environment.SetEnvironmentVariable("RICHEMU_ENGINES", Path.Combine(root!.FullName, "build", "native", rid));
    }

    /// <summary>Our test programs for consoles that can't start without a BIOS take the place of that BIOS.</summary>
    public static string SystemFolder { get; } = MakeSystemFolder();

    private static string MakeSystemFolder()
    {
        string folder = Directory.CreateTempSubdirectory("richemu-bios-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Directory.Delete(folder, recursive: true);
        var saturn = new byte[0x80000];
        TestRom.Program("SaturnBios.bin").CopyTo(saturn, 0);
        File.WriteAllBytes(Path.Combine(folder, "saturn-test.bin"), saturn);
        return folder;
    }

    public static IEmulatorCore Open(SystemId system, string rom, TempFolder folder, byte[]? save = null)
    {
        var core = CoreFactory.Create(system);
        // Our N64 test program carries its own unsigned boot code.
        if (system == SystemId.N64) ((NativeCore)core).SetOption("n64_boot_check", "false");
        try { core.Load(rom, new CorePaths(CoreFactory.ResourceFolder, folder.Path, SystemFolder), save); }
        catch { core.Dispose(); throw; }
        return core;
    }

    public static void Run(this IEmulatorCore core, int frames, IInputState? input = null)
    {
        input ??= new Held();
        for (int i = 0; i < frames; i++) core.RunFrame(input);
    }

    public static uint CenterPixel(this IEmulatorCore core)
    {
        var video = core.Video;
        // The DS has two screens in one picture; take the middle of the upper one.
        return video.Pixels[video.Height / (video.Height > video.Width ? 4 : 2) * video.Width + video.Width / 2];
    }
}
