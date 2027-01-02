using Avalonia;
using RichEmu.Core.Storage;
using RichEmu.Player;

namespace RichEmu.App;

public static class Program
{
    public static string Version { get; } = typeof(Program).Assembly.GetName().Version!.ToString(3);

    [STAThread]
    public static int Main(string[] args)
    {
        var options = StartOptions.Parse(args);
        bool alone = RunningMark.Set();
        if (options.Error is not null) { PlayerHost.ShowError("RichEMU", options.Error); return 2; }
        // The file was moved: open the library on this game, where it can be found again.
        if (options.PlayFile is not null || options.PlayId is not null || options.Controls) return GameStart.Run(options, game => { LibraryView.StartWithMissing = game.Id; return OpenLibrary(); });
        if (alone && StartUpdate()) return 0;
        return OpenLibrary();
    }

    private static int OpenLibrary() => AppBuilder.Configure<LibraryApp>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);

    /// <summary>Installs an update that was downloaded earlier. Only done as the library opens, never around a game.</summary>
    private static bool StartUpdate()
    {
        if (!Updates.Available || !AppSettings.Load(AppPaths.Default.Settings).AutoUpdate) return false;
        using var updates = new Updates(AppPaths.Default, Version);
        if (updates.ReadyVersion is null || !RunningMark.Release()) return false;
        if (updates.Install(asked: false)) return true;
        RunningMark.Set();
        return false;
    }

    /// <summary>How to start this program again: the .exe itself, or "dotnet RichEMU.dll" during development.</summary>
    public static (string Program, string[] Arguments) Self()
    {
        string program = Environment.ProcessPath!;
        bool development = Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        return (program, development ? [typeof(Program).Assembly.Location] : []);
    }
}
