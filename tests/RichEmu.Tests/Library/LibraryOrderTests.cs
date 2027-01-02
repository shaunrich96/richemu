using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Library;

public class LibraryOrderTests
{
    private static Game Game(string title, SystemId system = SystemId.Nes, string released = "", double hours = 0, int? playedDaysAgo = null, long added = 0) => new()
    {
        Id = title, System = system, Path = "/" + title, Title = title, Released = released, PlayTime = TimeSpan.FromHours(hours), Added = added,
        LastPlayed = playedDaysAgo is { } days ? new DateTime(2027, 1, 1).AddDays(-days) : null,
    };
    private static string Sorted(GameOrder order, params Game[] games) => string.Join("|", games.Sorted(order).Select(g => g.Title));

    [Fact]
    public void Titles_sort_the_way_a_shelf_would() =>
        Assert.Equal("Kirby|The Legend of Zelda|Mega Man 2|Mega Man 10|A Nightmare|The|zoo",
            Sorted(GameOrder.Title, Game("zoo"), Game("Mega Man 10"), Game("The"), Game("A Nightmare"), Game("The Legend of Zelda"), Game("Mega Man 2"), Game("Kirby")));

    [Fact]
    public void Released_puts_the_oldest_first_and_unknown_last() =>
        Assert.Equal("B|C|A|D", Sorted(GameOrder.Released, Game("D"), Game("A", released: "1994-03"), Game("C", released: "1990-11"), Game("B", released: "1990")));

    [Fact]
    public void Recently_played_puts_games_never_played_last_by_title() =>
        Assert.Equal("New|Old|A|B", Sorted(GameOrder.RecentlyPlayed, Game("B"), Game("Old", playedDaysAgo: 9), Game("A"), Game("New", playedDaysAgo: 1)));

    [Fact]
    public void Most_played_recently_added_and_console()
    {
        Assert.Equal("Long|Short|Never", Sorted(GameOrder.MostPlayed, Game("Never"), Game("Short", hours: 1), Game("Long", hours: 5)));
        Assert.Equal("Newest|Older", Sorted(GameOrder.RecentlyAdded, Game("Older", added: 1), Game("Newest", added: 2)));
        Assert.Equal("Z|A|B", Sorted(GameOrder.Console, Game("B", SystemId.N64), Game("Z", SystemId.Nes), Game("A", SystemId.N64)));
    }

    [Fact]
    public void The_order_is_remembered()
    {
        using var folder = new TempFolder();
        string path = Path.Combine(folder.Path, "settings.json");
        Assert.Equal(GameOrder.Title, AppSettings.Load(path).LibraryOrder);
        new AppSettings { LibraryOrder = GameOrder.Released }.Save(path);
        Assert.Equal(GameOrder.Released, AppSettings.Load(path).LibraryOrder);
    }
}

public sealed class CollectionTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private LibraryDb _db;
    public CollectionTests() => _db = Open();
    private LibraryDb Open() => new(Path.Combine(_folder.Path, "library.db"));
    public void Dispose() { _db.Dispose(); _folder.Dispose(); }
    private void Add(string id) => _db.Save(new RomIdentity(SystemId.Nes, id, [], null, null), "/" + id, 1, 1, id, null);

    [Fact]
    public void Hold_games_and_are_kept()
    {
        Add("nes-1"); Add("nes-2");
        long id = _db.AddCollection(" Couch co-op ")!.Value;
        _db.SetInCollection(id, "nes-2", true);
        _db.SetInCollection(id, "nes-2", true); // twice does no harm
        _db.Dispose();
        _db = Open();
        var kept = Assert.Single(_db.Collections());
        Assert.Equal((id, "Couch co-op"), (kept.Id, kept.Name));
        Assert.Equal(["nes-2"], kept.Games);
        _db.SetInCollection(id, "nes-2", false);
        Assert.Empty(_db.Collections().Single().Games);
    }

    [Fact]
    public void Need_a_name_of_their_own()
    {
        long? first = _db.AddCollection("Racing");
        Assert.Null(_db.AddCollection("racing"));
        Assert.Null(_db.AddCollection("  "));
        long second = _db.AddCollection("Puzzle")!.Value;
        Assert.False(_db.RenameCollection(second, "RACING"));
        Assert.True(_db.RenameCollection(second, "puzzle")); // only its capitals change
        Assert.Equal(["puzzle", "Racing"], _db.Collections().Select(c => c.Name));
        Assert.NotNull(first);
    }

    [Fact]
    public void Deleting_one_keeps_its_games()
    {
        Add("nes-1");
        long id = _db.AddCollection("Old")!.Value;
        _db.SetInCollection(id, "nes-1", true);
        _db.DeleteCollection(id);
        Assert.Empty(_db.Collections());
        Assert.Single(_db.Games());
        _db.AddCollection("Old");
        Assert.Empty(_db.Collections().Single().Games); // a new one of the same name starts empty
    }

    [Fact]
    public void Games_know_the_order_they_were_added_in()
    {
        Add("nes-b"); Add("nes-a"); Add("nes-b"); // found again on a rescan
        Assert.Equal(["nes-a", "nes-b"], _db.Games().Sorted(GameOrder.RecentlyAdded).Select(g => g.Id));
    }
}
