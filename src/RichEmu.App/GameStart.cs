using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Player;

namespace RichEmu.App;

/// <summary>Plays one game or opens the controls, and returns when the player is done. Each time in a fresh process, because an engine can only be used once.</summary>
public static class GameStart
{
    /// <param name="findAgain">Given a game whose file was moved; opens the library on it.</param>
    public static int Run(StartOptions options, Func<Game, int> findAgain)
    {
        if (options.PlayFile is not null) return Play(FromFile(options.PlayFile), options, null);
        if (options.PlayId is not null) return PlayFromLibrary(options, findAgain);
        if (ControlsHost.Run(AppPaths.Default, options.Windowed) is not { } problem) return 0;
        PlayerHost.ShowError("RichEMU", problem);
        return 1;
    }

    private static int PlayFromLibrary(StartOptions options, Func<Game, int> findAgain)
    {
        Game? game;
        using (var db = new LibraryDb(AppPaths.Default.Library)) game = db.Find(options.PlayId!);
        if (game is not null && !File.Exists(game.Path) && Environment.GetEnvironmentVariable("RICHEMU_TEST_SCRIPT") is null) return findAgain(game);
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
        string? Run((string, string)? notice) => PlayerHost.Run(new PlayRequest(game!, AppPaths.Default, Program.Version, options.Windowed, Coop: options.Coop, Notice: notice));
        if (problem is null) return 0;
        TestScript.Report(problem);
        if (Environment.GetEnvironmentVariable("RICHEMU_TEST_SCRIPT") is null) PlayerHost.ShowError("RichEMU", problem);
        return 1;
    }
}
