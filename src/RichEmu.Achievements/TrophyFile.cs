using System.Text.Json;
using RichEmu.Core.Storage;

namespace RichEmu.Achievements;

/// <summary>The last known trophies of each game, kept so the library can show them.</summary>
public static class TrophyFile
{
    private static string PathFor(AppPaths paths, string gameId) => Path.Combine(paths.Root, "trophies", gameId + ".json");

    /// <summary>Best effort: this is only a copy, so a failure is not worth bothering anyone with.</summary>
    public static void Save(AppPaths paths, string gameId, IReadOnlyList<Trophy> trophies)
    {
        try { AtomicFile.Write(PathFor(paths, gameId), JsonSerializer.SerializeToUtf8Bytes(trophies)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static IReadOnlyList<Trophy> Load(AppPaths paths, string gameId)
    {
        string path = PathFor(paths, gameId);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<List<Trophy>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }
}
