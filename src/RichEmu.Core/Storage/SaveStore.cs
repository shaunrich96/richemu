namespace RichEmu.Core.Storage;

public static class AtomicFile
{
    /// <summary>Replaces a file so that a crash leaves either the old or the new content, never a mix.</summary>
    public static void Write(string path, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    public static void Write(string path, byte[] data) => Write(path, stream => stream.Write(data));
}

public sealed record StateInfo(int Slot, DateTime Saved, string PicturePath);

/// <summary>Battery saves and save states, one folder per game.</summary>
public sealed class SaveStore(string folder)
{
    public const int Slots = 10;

    public string SavePath(string gameId) => Path.Combine(GameFolder(gameId), "battery.sav");
    private string StatePath(string gameId, int slot) => Path.Combine(GameFolder(gameId), $"slot{slot}.state");
    private string PicturePath(string gameId, int slot) => Path.Combine(GameFolder(gameId), $"slot{slot}.png");

    public void Write(string gameId, byte[] data) => AtomicFile.Write(SavePath(gameId), data);

    public byte[] Read(string gameId)
    {
        string path = SavePath(gameId);
        return File.Exists(path) ? File.ReadAllBytes(path) : [];
    }

    public void WriteState(string gameId, int slot, byte[] state, byte[] picturePng)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, Slots);
        AtomicFile.Write(StatePath(gameId, slot), state);
        AtomicFile.Write(PicturePath(gameId, slot), picturePng);
    }

    public byte[]? ReadState(string gameId, int slot)
    {
        string path = StatePath(gameId, slot);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    public IReadOnlyList<StateInfo?> States(string gameId) =>
        [.. Enumerable.Range(0, Slots).Select(slot =>
        {
            string path = StatePath(gameId, slot);
            return File.Exists(path) ? new StateInfo(slot, File.GetLastWriteTime(path), PicturePath(gameId, slot)) : null;
        })];

    // ---- one memory card for all discs of a game. It is the battery save of one disc; the other discs' folders say which.

    private string PointerPath(string gameId) => Path.Combine(GameFolder(gameId), "shared-card.txt");

    /// <summary>The game whose battery save is the card of these discs, given in order.</summary>
    public string CardOwner(IReadOnlyList<string> ids)
    {
        string owner = ids.FirstOrDefault(id => PointsTo(id) is not null) ?? ids[0];
        for (int i = 0; i < 10 && PointsTo(owner) is { } next; i++) owner = next;
        return owner;
    }

    private string? PointsTo(string gameId)
    {
        string path = PointerPath(gameId);
        if (!File.Exists(path)) return null;
        string owner = File.ReadAllText(path).Trim();
        return owner != gameId && IsGameId(owner) ? owner : null;
    }

    /// <summary>
    /// Makes these discs share a card, which gets the saves that each had on a card of its own. The old cards are kept under another name.
    /// Returns the discs whose saves could not be added. Theirs stay as they are, and the next call tries again.
    /// </summary>
    public IReadOnlyList<string> JoinCards(IReadOnlyList<string> ids)
    {
        string owner = CardOwner(ids);
        var apart = new List<string>();
        foreach (string id in ids.Distinct().Where(id => id != owner))
        {
            string path = SavePath(id), shared = SavePath(owner);
            byte[] own = Read(id), card = Read(owner);
            if (own.Length > 0)
            {
                byte[]? joined = card.Length == 0 ? own : MemoryCard.Join(card, own, File.GetLastWriteTimeUtc(path) > File.GetLastWriteTimeUtc(shared));
                if (joined is null) apart.Add(id);
                else
                {
                    if (card.Length > 0 && !card.AsSpan().SequenceEqual(joined)) AtomicFile.Write(Unused(owner), card);
                    // In this order, so that being interrupted never loses a save: at worst the card is added again.
                    Write(owner, joined);
                    File.Move(path, Unused(id));
                }
            }
            if (PointsTo(id) != owner) AtomicFile.Write(PointerPath(id), System.Text.Encoding.ASCII.GetBytes(owner));
        }
        return apart;
    }

    private string Unused(string gameId)
    {
        string Name(int number) => Path.Combine(GameFolder(gameId), $"battery-before-sharing{(number > 1 ? "-" + number : "")}.sav");
        int free = 1;
        while (File.Exists(Name(free))) free++;
        return Name(free);
    }

    private static bool IsGameId(string text) => text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private string GameFolder(string gameId)
    {
        if (!IsGameId(gameId))
            throw new ArgumentException("Not a game id.", nameof(gameId));
        return Path.Combine(folder, gameId);
    }
}

/// <summary>Writes the battery save soon after the game changes it.</summary>
public sealed class AutoSaver(Func<byte[]> read, Action<byte[]> write, byte[] current)
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private byte[] _written = [.. current];
    private TimeSpan _next = Interval;

    public void Tick(TimeSpan now)
    {
        if (now < _next) return;
        _next = now + Interval;
        Flush();
    }

    /// <summary>Why the last write failed, or null if everything is saved.</summary>
    public string? Problem { get; private set; }

    /// <summary>Saves now if anything changed. Returns false if it could not be written; the next call tries again.</summary>
    public bool Flush()
    {
        byte[] data = read();
        if (data.AsSpan().SequenceEqual(_written)) { Problem = null; return true; }
        try { write(data); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Problem = e.Message; return false; }
        _written = [.. data];
        Problem = null;
        return true;
    }
}
