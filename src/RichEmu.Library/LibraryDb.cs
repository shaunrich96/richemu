using Microsoft.Data.Sqlite;
using RichEmu.Core;

namespace RichEmu.Library;

public sealed record Game
{
    public required string Id { get; init; }
    public required SystemId System { get; init; }
    public required string Path { get; init; }
    public required string Title { get; init; }
    /// <summary>The full database name, which artwork is filed under; empty if the game was not recognized.</summary>
    public string DatabaseName { get; init; } = "";
    public string Region { get; init; } = "";
    public string Developer { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Genre { get; init; } = "";
    public string Released { get; init; } = "";
    public string Players { get; init; } = "";
    public string Description { get; init; } = "";
    public string DescriptionSource { get; init; } = "";
    public bool Favorite { get; init; }
    public bool Missing { get; init; }
    public DateTime? LastPlayed { get; init; }
    public TimeSpan PlayTime { get; init; }
    /// <summary>Higher for games added later.</summary>
    public long Added { get; init; }
}

/// <summary>Games a person has put together under a name.</summary>
public sealed record Collection(long Id, string Name, IReadOnlySet<string> Games);

/// <summary>The library file. Values a person typed are kept apart from found ones, so a rescan never loses them.</summary>
public sealed class LibraryDb : IDisposable
{
    public static readonly IReadOnlyList<string> EditableFields =
        ["title", "database_name", "region", "developer", "publisher", "genre", "released", "players", "description"];
    private const string Columns =
        "title, database_name, region, developer, publisher, genre, released, players, description, description_source";

    private readonly SqliteConnection _db;
    private readonly Lock _lock = new();

    public LibraryDb(string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Run("PRAGMA journal_mode = WAL");
        Run("PRAGMA busy_timeout = 5000");
        Run("""
            CREATE TABLE IF NOT EXISTS games (
              id TEXT PRIMARY KEY, system INTEGER NOT NULL, path TEXT NOT NULL, size INTEGER NOT NULL, modified INTEGER NOT NULL,
              title TEXT NOT NULL, database_name TEXT NOT NULL DEFAULT '', region TEXT NOT NULL DEFAULT '', developer TEXT NOT NULL DEFAULT '',
              publisher TEXT NOT NULL DEFAULT '', genre TEXT NOT NULL DEFAULT '', released TEXT NOT NULL DEFAULT '', players TEXT NOT NULL DEFAULT '',
              description TEXT NOT NULL DEFAULT '', description_source TEXT NOT NULL DEFAULT '',
              favorite INTEGER NOT NULL DEFAULT 0, missing INTEGER NOT NULL DEFAULT 0, last_played INTEGER, play_seconds REAL NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS edits (id TEXT NOT NULL, field TEXT NOT NULL, value TEXT NOT NULL, PRIMARY KEY (id, field));
            CREATE TABLE IF NOT EXISTS folders (path TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS collections (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS collection_games (collection INTEGER NOT NULL, game TEXT NOT NULL, PRIMARY KEY (collection, game));
            CREATE TABLE IF NOT EXISTS passed_over (path TEXT PRIMARY KEY, size INTEGER NOT NULL, modified INTEGER NOT NULL, rules INTEGER NOT NULL, game TEXT);
            """);
    }

    public IReadOnlyList<string> Folders
    {
        get { lock (_lock) { return Query("SELECT path FROM folders ORDER BY path", r => r.GetString(0)); } }
    }
    public void AddFolder(string path) => Execute("INSERT OR IGNORE INTO folders VALUES ($p)", ("$p", System.IO.Path.GetFullPath(path)));
    public void RemoveFolder(string path) => Execute("DELETE FROM folders WHERE path = $p", ("$p", path));

    public IReadOnlyList<Game> Games()
    {
        lock (_lock)
        {
            var edits = Query("SELECT id, field, value FROM edits", r => (Id: r.GetString(0), Field: r.GetString(1), Value: r.GetString(2))).ToLookup(e => e.Id);
            return Query($"SELECT id, system, path, {Columns}, favorite, missing, last_played, play_seconds, rowid FROM games", r => Read(r, edits))
                .Sorted(Core.Storage.GameOrder.Title).ToList();
        }
    }

    public Game? Find(string id) => Games().FirstOrDefault(g => g.Id == id);

    private static Game Read(SqliteDataReader r, ILookup<string, (string Id, string Field, string Value)> edits)
    {
        string id = r.GetString(0);
        var mine = edits[id].ToDictionary(e => e.Field, e => e.Value);
        string Field(int column) => mine.TryGetValue(r.GetName(column), out string? value) ? value : r.GetString(column);
        return new Game
        {
            Id = id, System = (SystemId)r.GetInt32(1), Path = r.GetString(2),
            Title = Field(3), DatabaseName = Field(4), Region = Field(5), Developer = Field(6), Publisher = Field(7), Genre = Field(8),
            Released = Field(9), Players = Field(10), Description = Field(11), DescriptionSource = mine.ContainsKey("description") ? "" : r.GetString(12),
            Favorite = r.GetBoolean(13), Missing = r.GetBoolean(14),
            LastPlayed = r.IsDBNull(15) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(15)).LocalDateTime,
            PlayTime = TimeSpan.FromSeconds(r.GetDouble(16)), Added = r.GetInt64(17),
        };
    }

    /// <summary>True if this file is already known and has not changed.</summary>
    public bool IsCurrent(string path, long size, long modified)
    {
        lock (_lock)
            return Query("SELECT 1 FROM games WHERE path = $p AND size = $s AND modified = $m AND missing = 0", _ => 1, ("$p", path), ("$s", size), ("$m", modified)).Count > 0;
    }

    /// <summary>Adds a game or refreshes what was found about it. A second copy of a game doesn't replace one that still exists.</summary>
    public void Save(RomIdentity rom, string path, long size, long modified, string title, GameFacts? facts)
    {
        var known = Find(rom.Id);
        if (known is not null && known.Path != path && File.Exists(known.Path)) return;
        Execute("""
            INSERT INTO games (id, system, path, size, modified, title, database_name, region, developer, publisher, genre, released, players)
            VALUES ($id, $system, $path, $size, $modified, $title, $name, $region, $developer, $publisher, $genre, $released, $players)
            ON CONFLICT (id) DO UPDATE SET path = $path, size = $size, modified = $modified, title = $title, database_name = $name, region = $region,
              developer = $developer, publisher = $publisher, genre = $genre, released = $released, players = $players, missing = 0
            """,
            ("$id", rom.Id), ("$system", (int)rom.System), ("$path", path), ("$size", size), ("$modified", modified), ("$title", title),
            ("$name", facts?.Name ?? ""), ("$region", facts?.Region ?? ""), ("$developer", facts?.Developer ?? ""), ("$publisher", facts?.Publisher ?? ""),
            ("$genre", facts?.Genre ?? ""), ("$released", facts?.Released ?? ""), ("$players", facts?.Players ?? ""));
    }

    // ---- packed files that gave no game of their own. Opening them again at every start would take long.

    /// <summary>Goes up when RichEMU learns to recognize more, so that files passed over before get another look.</summary>
    private const int Rules = 1;

    /// <param name="game">The game it is a second copy of, or null if it is no game.</param>
    public void PassOver(string path, long size, long modified, string? game) =>
        Execute("INSERT OR REPLACE INTO passed_over VALUES ($p, $s, $m, $r, $g)", ("$p", path), ("$s", size), ("$m", modified), ("$r", Rules), ("$g", (object?)game ?? DBNull.Value));

    /// <summary>True if this file was opened before and is still no use. A second copy is, once the first is gone.</summary>
    public bool WasPassedOver(string path, long size, long modified)
    {
        List<string?> first;
        lock (_lock)
            first = Query("SELECT p.game, g.path FROM passed_over p LEFT JOIN games g ON g.id = p.game WHERE p.path = $p AND p.size = $s AND p.modified = $m AND p.rules = $r",
                r => r.IsDBNull(0) ? null : r.IsDBNull(1) ? "" : r.GetString(1), ("$p", path), ("$s", size), ("$m", modified), ("$r", Rules));
        return first.Count > 0 && (first[0] is not { } copy || copy != path && File.Exists(copy));
    }

    public void ForgetPassedOver() => Execute("DELETE FROM passed_over");

    // ---- collections

    public IReadOnlyList<Collection> Collections()
    {
        lock (_lock)
        {
            var games = Query("SELECT collection, game FROM collection_games", r => (Id: r.GetInt64(0), Game: r.GetString(1))).ToLookup(g => g.Id, g => g.Game);
            return Query("SELECT id, name FROM collections", r => new Collection(r.GetInt64(0), r.GetString(1), games[r.GetInt64(0)].ToHashSet()))
                .OrderBy(c => LibraryOrder.Key(c.Name), StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>Returns null if the name is empty or another collection has it.</summary>
    public long? AddCollection(string name)
    {
        if (!IsFree(name, null)) return null;
        lock (_lock) return Query("INSERT INTO collections (name) VALUES ($n) RETURNING id", r => r.GetInt64(0), ("$n", name.Trim())).Single();
    }

    public bool RenameCollection(long id, string name)
    {
        if (!IsFree(name, id)) return false;
        Execute("UPDATE collections SET name = $n WHERE id = $id", ("$n", name.Trim()), ("$id", id));
        return true;
    }

    private bool IsFree(string name, long? except) =>
        !string.IsNullOrWhiteSpace(name) && !Collections().Any(c => c.Id != except && c.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Takes the collection away, not its games.</summary>
    public void DeleteCollection(long id)
    {
        Execute("DELETE FROM collection_games WHERE collection = $id", ("$id", id));
        Execute("DELETE FROM collections WHERE id = $id", ("$id", id));
    }

    public void SetInCollection(long id, string game, bool inside) =>
        Execute(inside ? "INSERT OR IGNORE INTO collection_games VALUES ($id, $g)" : "DELETE FROM collection_games WHERE collection = $id AND game = $g", ("$id", id), ("$g", game));

    public void SetDescription(string id, string text, string source) =>
        Execute("UPDATE games SET description = $t, description_source = $s WHERE id = $id", ("$t", text), ("$s", source), ("$id", id));

    public void Edit(string id, string field, string value)
    {
        if (!EditableFields.Contains(field)) throw new ArgumentException("This can't be edited.", nameof(field));
        Execute("INSERT INTO edits VALUES ($id, $f, $v) ON CONFLICT (id, field) DO UPDATE SET value = $v", ("$id", id), ("$f", field), ("$v", value));
    }

    public void UndoEdits(string id) => Execute("DELETE FROM edits WHERE id = $id", ("$id", id));

    /// <summary>Uses a different database entry for a game that was matched wrongly or not at all.</summary>
    public void Rematch(string id, GameFacts facts)
    {
        string[] values = [GameDatabase.DisplayTitle(facts.Name), facts.Name, facts.Region, facts.Developer, facts.Publisher, facts.Genre, facts.Released, facts.Players];
        for (int i = 0; i < values.Length; i++) Edit(id, EditableFields[i], values[i]);
        SetDescription(id, "", "");
    }

    /// <summary>The ROM was moved by hand; point the game at its new place.</summary>
    public void Relocate(string id, string path)
    {
        var info = new FileInfo(path);
        Execute("UPDATE games SET path = $p, size = $s, modified = $m, missing = 0 WHERE id = $id",
            ("$p", path), ("$s", info.Length), ("$m", info.LastWriteTimeUtc.Ticks), ("$id", id));
    }

    public void SetFavorite(string id, bool favorite) => Execute("UPDATE games SET favorite = $f WHERE id = $id", ("$f", favorite), ("$id", id));
    public void SetMissing(string id, bool missing) => Execute("UPDATE games SET missing = $m WHERE id = $id", ("$m", missing), ("$id", id));
    public void AddPlayTime(string id, TimeSpan time) =>
        Execute("UPDATE games SET play_seconds = play_seconds + $s, last_played = $now WHERE id = $id",
            ("$s", time.TotalSeconds), ("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds()), ("$id", id));

    public void Dispose() => _db.Dispose();

    private void Run(string sql) { using var command = _db.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        lock (_lock)
        {
            using var command = _db.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            command.ExecuteNonQuery();
        }
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        using var command = _db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }
}
