using System.Text.Json;
using RichEmu.Core.Storage;

namespace RichEmu.Achievements;

/// <summary>The last known trophies of each game, kept so the library can show them.</summary>
public static class TrophyFile
{
    private static string PathFor(AppPaths paths, string gameId) => Path.Combine(paths.Root, "trophies", gameId + ".json");

    public static void Save(AppPaths paths, string gameId, IReadOnlyList<Trophy> trophies) =>
        AtomicFile.Write(PathFor(paths, gameId), JsonSerializer.SerializeToUtf8Bytes(trophies));

    public static IReadOnlyList<Trophy> Load(AppPaths paths, string gameId)
    {
        string path = PathFor(paths, gameId);
        try { return File.Exists(path) ? JsonSerializer.Deserialize<List<Trophy>>(File.ReadAllText(path)) ?? [] : []; }
        catch (JsonException) { return []; }
    }
}
