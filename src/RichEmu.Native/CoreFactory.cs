using System.Runtime.InteropServices;
using RichEmu.Core;

namespace RichEmu.Native;

public static class CoreFactory
{
    /// <summary>Folder holding the engine libraries; next to the app unless RICHEMU_ENGINES says otherwise.</summary>
    public static string EngineFolder =>
        Environment.GetEnvironmentVariable("RICHEMU_ENGINES") ?? Path.Combine(AppContext.BaseDirectory, "engines");

    public static string ResourceFolder => Path.Combine(EngineFolder, "resources");

    public static IEmulatorCore Create(SystemId system)
    {
        string name = system switch
        {
            SystemId.Psp => "richemu_ppsspp",
            SystemId.GameBoy or SystemId.GameBoyColor or SystemId.Gba => "richemu_mgba",
            SystemId.Ds => "richemu_melonds",
            SystemId.Ps1 => "richemu_pcsx",
            SystemId.Saturn => "richemu_ymir",
            SystemId.Dreamcast => "richemu_flycast",
            SystemId.GameCube => "richemu_dolphin",
            _ => "richemu_ares",
        };
        return new NativeCore(system, LibraryPath(name));
    }

    public static string LibraryPath(string name) => Path.Combine(EngineFolder,
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? name + ".dll" : OperatingSystem.IsMacOS() ? $"lib{name}.dylib" : $"lib{name}.so");
}
