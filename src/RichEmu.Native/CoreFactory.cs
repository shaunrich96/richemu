using System.Runtime.InteropServices;
using RichEmu.Core;

namespace RichEmu.Native;

public static class CoreFactory
{
    /// <summary>Folder holding the engine libraries; next to the app unless RICHEMU_ENGINES says otherwise.</summary>
    public static string EngineFolder
    {
        get => field ?? Environment.GetEnvironmentVariable("RICHEMU_ENGINES") ?? Path.Combine(AppContext.BaseDirectory, "engines");
        set;
    }

    /// <summary>The engines' own data. Android keeps libraries in a folder where nothing else can be.</summary>
    public static string ResourceFolder { get => field ?? Path.Combine(EngineFolder, "resources"); set; }

    /// <summary>Whether this kind of device can run a system's games. Some engines only make code for the processors of PCs.</summary>
    public static bool Available(SystemId system) => !OperatingSystem.IsAndroid() || system is not (SystemId.Xbox or SystemId.Vita or SystemId.Ps2 or SystemId.Ps3);

    public static IEmulatorCore Create(SystemId system) => new NativeCore(system, LibraryFor(system));

    /// <summary>The engine file that runs a system's games.</summary>
    public static string LibraryFor(SystemId system) => LibraryPath(system switch
    {
        SystemId.Psp => "richemu_ppsspp",
        SystemId.GameBoy or SystemId.GameBoyColor or SystemId.Gba => "richemu_mgba",
        SystemId.Ds => "richemu_melonds",
        SystemId.Ps1 => "richemu_pcsx",
        SystemId.Saturn => "richemu_ymir",
        SystemId.Dreamcast => "richemu_flycast",
        SystemId.GameCube => "richemu_dolphin",
        SystemId.Xbox => "richemu_xemu",
        SystemId.Vita => "richemu_vita3k",
        SystemId.Ps2 => "richemu_pcsx2",
        SystemId.Ps3 => "richemu_rpcs3",
        _ => "richemu_ares",
    });

    public static string LibraryPath(string name) => Path.Combine(EngineFolder,
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? name + ".dll" : OperatingSystem.IsMacOS() ? $"lib{name}.dylib" : $"lib{name}.so");
}
