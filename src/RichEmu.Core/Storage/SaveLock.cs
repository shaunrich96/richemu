using System.Diagnostics;

namespace RichEmu.Core.Storage;

/// <summary>Keeps the saves of a running game from being replaced. Any number of games may hold it, but only while no save is being replaced. Ends with the process, however that ends.</summary>
public sealed class SaveLock : IDisposable
{
    private readonly FileStream _file;
    private SaveLock(FileStream file) => _file = file;
    public void Dispose() => _file.Dispose();

    /// <summary>For a game. Null if saves are still being replaced after the wait.</summary>
    public static SaveLock? ForGame(AppPaths paths, TimeSpan wait) => Take(Path.Combine(paths.Root, "saves.lock"), FileAccess.Read, FileShare.Read, wait);
    /// <summary>For replacing saves. Null while a game runs.</summary>
    internal static SaveLock? ForChanges(AppPaths paths) => Take(Path.Combine(paths.Root, "saves.lock"), FileAccess.ReadWrite, FileShare.None, TimeSpan.FromMilliseconds(200));
    /// <summary>Only one copy of RichEMU compares backups at a time.</summary>
    internal static SaveLock? ForSync(AppPaths paths, TimeSpan wait) => Take(Path.Combine(paths.Sync, "sync.lock"), FileAccess.ReadWrite, FileShare.None, wait);

    private static SaveLock? Take(string path, FileAccess access, FileShare share, TimeSpan wait)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        for (long start = Stopwatch.GetTimestamp(); ; Thread.Sleep(50))
        {
            try { return new SaveLock(new FileStream(path, FileMode.OpenOrCreate, access, share)); }
            catch (IOException) when (Stopwatch.GetElapsedTime(start) < wait) { }
            catch (IOException) { return null; }
        }
    }
}
