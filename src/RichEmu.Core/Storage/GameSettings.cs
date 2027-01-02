using System.Text.Json;

namespace RichEmu.Core.Storage;

/// <summary>What the person chose for one game only. Anything left null follows their choice for every game, in <see cref="AppSettings"/>.</summary>
public sealed record GameSettings
{
    public ScaleMode? Scale { get; init; }
    public bool? Smooth { get; init; }
    public ScreenFilter? Filter { get; init; }
    /// <summary>How many times the console's own resolution, for the consoles in <see cref="AppSettings.DetailFor"/>.</summary>
    public int? Detail { get; init; }
    public bool? SnesAccurate { get; init; }
    public bool? Widescreen { get; init; }
    public bool? SixtyFps { get; init; }
    public bool? HdTextures { get; init; }

    /// <summary>Whether the game has its own choice for anything that can be changed while it runs.</summary>
    public bool HasPicture => Scale is not null || Smooth is not null || Filter is not null;
    public GameSettings WithPicture(GameSettings from) => this with { Scale = from.Scale, Smooth = from.Smooth, Filter = from.Filter };
}

/// <summary>One small file per game, so a game being played and the library never overwrite each other's choices for different games.</summary>
public sealed class GameSettingsStore(string folder)
{
    public GameSettings Load(string gameId)
    {
        string path = PathOf(gameId);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<GameSettings>(File.ReadAllText(path), AppSettings.Json) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    /// <summary>Changes some of a game's choices and keeps the rest. Returns false if the file could not be written.</summary>
    public bool Change(string gameId, Func<GameSettings, GameSettings> change)
    {
        string path = PathOf(gameId);
        var settings = change(Load(gameId));
        try
        {
            if (settings == new GameSettings()) File.Delete(path);
            else AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(settings, AppSettings.Json));
            return true;
        }
        catch (DirectoryNotFoundException) { return true; } // nothing was ever chosen, so there is nothing to delete
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private string PathOf(string gameId)
    {
        if (gameId.Length == 0 || !gameId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) throw new ArgumentException("Not a game id.", nameof(gameId));
        return Path.Combine(folder, gameId + ".json");
    }
}
