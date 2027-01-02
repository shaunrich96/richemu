using Avalonia;
using RichEmu.Core.Storage;
using RichEmu.Library;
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
        if (options.PlayFile is not null) return Play(FromFile(options.PlayFile), options, null);
        if (options.PlayId is not null) return PlayFromLibrary(options);
        if (options.Controls) { if (ControlsHost.Run(AppPaths.Default, options.Windowed) is { } problem) { PlayerHost.ShowError("RichEMU", problem); return 1; } return 0; }
        if (alone && StartUpdate()) return 0;
        return LibraryApp.Build().StartWithClassicDesktopLifetime([]);
    }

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

    private static int PlayFromLibrary(StartOptions options)
    {
        Game? game;
        using (var db = new LibraryDb(AppPaths.Default.Library)) game = db.Find(options.PlayId!);
        // The file was moved: open the library on this game, where it can be found again.
        if (game is not null && !File.Exists(game.Path) && Environment.GetEnvironmentVariable("RICHEMU_TEST_SCRIPT") is null)
        {
            LibraryWindow.StartWithMissing = game.Id;
            return LibraryApp.Build().StartWithClassicDesktopLifetime([]);
        }
        return Play(game, options, "This game is no longer in your RichEMU library.");
    }

    private static Game? FromFile(string path)
    {
        if (!File.Exists(path) || RomIdentifier.Identify(path) is not { } rom) return null;
        var facts = GameDatabase.Find(rom.System, rom.Keys);
        string title = facts is null ? rom.EmbeddedTitle ?? GameDatabase.DisplayTitle(Path.GetFileNameWithoutExtension(path)) : GameDatabase.DisplayTitle(facts.Name);
        return new Game { Id = rom.Id, System = rom.System, Path = Path.GetFullPath(path), Title = title, DatabaseName = facts?.Name ?? "" };
    }

    private static int Play(Game? game, StartOptions options, string? notFound)
    {
        string? problem = game is null ? notFound ?? "This file is not a game RichEMU can play."
            // Someone visiting another player's game saves nothing.
            : options.Coop is { IsHost: false } ? Run(null) : GameSaves.Around(game, AppPaths.Default, Run);
        string? Run((string, string)? notice) => PlayerHost.Run(new PlayRequest(game!, AppPaths.Default, Version, options.Windowed, Coop: options.Coop, Notice: notice));
        if (problem is null) return 0;
        TestScript.Report(problem);
        if (Environment.GetEnvironmentVariable("RICHEMU_TEST_SCRIPT") is null) PlayerHost.ShowError("RichEMU", problem);
        return 1;
    }
}
