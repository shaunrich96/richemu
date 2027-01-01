using System.IO.Compression;
using System.Text.RegularExpressions;
using RichEmu.Core;

namespace RichEmu.Library;

public sealed record GameFacts(string Name, string Region, string Developer, string Publisher, string Genre, string Released, string Players);

/// <summary>The bundled names and details, from libretro-database.</summary>
public static partial class GameDatabase
{
    private static readonly Dictionary<SystemId, Lazy<Dictionary<string, GameFacts>>> Tables =
        Enum.GetValues<SystemId>().ToDictionary(s => s, s => new Lazy<Dictionary<string, GameFacts>>(() => Load(s)));

    public static GameFacts? Find(SystemId system, IEnumerable<string> keys)
    {
        foreach (string key in keys) if (Tables[system].Value.TryGetValue(key, out var facts)) return facts;
        return null;
    }

    /// <summary>For correcting a wrong match: every game whose name contains all the words.</summary>
    public static IReadOnlyList<GameFacts> Search(SystemId system, string text, int limit = 50)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return [];
        return [.. Tables[system].Value.Values.Distinct()
            .Where(f => words.All(w => f.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => f.Name.Length).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Take(limit)];
    }

    /// <summary>"Legend of Zelda, The - A Link to the Past (USA) (Rev 1)" becomes "The Legend of Zelda: A Link to the Past".</summary>
    public static string DisplayTitle(string name)
    {
        string title = Tags().Replace(name, "").Replace('_', ' ').Trim();
        title = Article().Replace(title, m => $"{m.Groups[2].Value} {m.Groups[1].Value}{m.Groups[3].Value}");
        title = title.Replace(" - ", ": ");
        title = Spaces().Replace(title, " ").Trim();
        return title.Length > 0 ? title : name;
    }

    [GeneratedRegex(@"\s*(\([^)]*\)|\[[^\]]*\])")] private static partial Regex Tags();
    [GeneratedRegex(@"^(.*?), (The|A|An|Die|Der|Das|Le|La|Les|El|Los)( - .*)?$")] private static partial Regex Article();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    private static Dictionary<string, GameFacts> Load(SystemId system)
    {
        var table = new Dictionary<string, GameFacts>();
        using var resource = typeof(GameDatabase).Assembly.GetManifestResourceStream(system.ToString().ToLowerInvariant() + ".tsv.gz")
            ?? throw new InvalidOperationException("The game database is missing from this build.");
        using var reader = new StreamReader(new GZipStream(resource, CompressionMode.Decompress));
        while (reader.ReadLine() is { } line)
        {
            string[] f = line.Split('\t');
            if (f.Length < 8) continue;
            var facts = new GameFacts(f[1], f[2], f[3], f[4], f[5], f[6], f[7]);
            foreach (string key in f[0].Split(' ')) table.TryAdd(key, facts);
        }
        return table;
    }
}
