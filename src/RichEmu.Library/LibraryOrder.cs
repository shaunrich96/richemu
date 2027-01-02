using System.Text.RegularExpressions;
using RichEmu.Core.Storage;

namespace RichEmu.Library;

public static partial class LibraryOrder
{
    /// <summary>Games that an order says nothing about, such as ones never played, come last. Ties are sorted by title.</summary>
    public static IEnumerable<Game> Sorted(this IEnumerable<Game> games, GameOrder order)
    {
        var byTitle = games.OrderBy(g => Key(g.Title), StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Id, StringComparer.Ordinal);
        return order switch
        {
            GameOrder.RecentlyPlayed => byTitle.OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue),
            GameOrder.RecentlyAdded => byTitle.OrderByDescending(g => g.Added),
            GameOrder.MostPlayed => byTitle.OrderByDescending(g => g.PlayTime),
            GameOrder.Released => byTitle.OrderBy(g => g.Released.Length == 0).ThenBy(g => g.Released, StringComparer.Ordinal),
            GameOrder.Console => byTitle.OrderBy(g => g.System),
            _ => byTitle,
        };
    }

    /// <summary>"The Legend of Zelda" goes under L, and "Mega Man 2" before "Mega Man 10".</summary>
    internal static string Key(string title) => Number().Replace(Article().Replace(title, ""), n => n.Value.PadLeft(8, '0'));

    [GeneratedRegex(@"^\s*(the|an?)\s+(?=\S)", RegexOptions.IgnoreCase)]
    private static partial Regex Article();
    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();
}
