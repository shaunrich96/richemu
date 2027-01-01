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

    private string GameFolder(string gameId)
    {
        if (gameId.Length == 0 || !gameId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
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
