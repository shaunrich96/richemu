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
        string name = system == SystemId.Psp ? "richemu_ppsspp" : "richemu_ares";
        string file = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? name + ".dll" : $"lib{name}.dylib";
        return new NativeCore(system, Path.Combine(EngineFolder, file));
    }
}
