using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace RichEmu.App;

/// <summary>Loads pictures in the background and keeps the most recent ones in memory.</summary>
public sealed class Pictures
{
    private const int Limit = 300;
    private readonly Dictionary<string, (Bitmap Image, LinkedListNode<string> Use)> _ready = [];
    private readonly LinkedList<string> _uses = new();
    private readonly SemaphoreSlim _slots = new(3);

    public Bitmap? Ready(string path, int width)
    {
        if (!_ready.TryGetValue(Key(path, width), out var entry)) return null;
        _uses.Remove(entry.Use);
        _uses.AddFirst(entry.Use);
        return entry.Image;
    }

    public async Task<Bitmap?> LoadAsync(string path, int width)
    {
        if (Ready(path, width) is { } known) return known;
        string key = Key(path, width);
        await _slots.WaitAsync();
        Bitmap? image;
        try { image = await Task.Run(() => { using var file = File.OpenRead(path); return Bitmap.DecodeToWidth(file, width); }); }
        catch (Exception) { image = null; } // a damaged picture is treated as no picture
        finally { _slots.Release(); }
        Dispatcher.UIThread.VerifyAccess();
        if (image is null) return null;
        if (_ready.TryGetValue(key, out var other)) return other.Image;
        _ready[key] = (image, _uses.AddFirst(key));
        // Dropped pictures may still be on screen, so leave disposing them to the garbage collector.
        while (_ready.Count > Limit) { _ready.Remove(_uses.Last!.Value); _uses.RemoveLast(); }
        return image;
    }

    private static string Key(string path, int width)
    {
        try { return $"{path}|{width}|{File.GetLastWriteTimeUtc(path).Ticks}"; } catch (IOException) { return path; }
    }
}
