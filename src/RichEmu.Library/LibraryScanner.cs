namespace RichEmu.Library;

public sealed record ScanProgress(int Done, int Total, string File);
public sealed record ScanResult(int Found, int Skipped, IReadOnlyList<string> Unreadable);

public sealed class LibraryScanner(LibraryDb db, string artFolder)
{
    /// <summary>Looks through the folders for games. Only ever reads the files in them.</summary>
    public Task<ScanResult> ScanAsync(IEnumerable<string> folders, IProgress<ScanProgress>? progress, CancellationToken cancel) => Task.Run(() =>
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        int found = 0, skipped = 0;
        PackedGames.CleanUp();
        var unreadable = new List<string>();
        var all = new HashSet<string>();
        foreach (string folder in folders.Where(Directory.Exists))
        {
            // A network or USB drive can vanish while it is being listed.
            try { foreach (string file in Directory.EnumerateFiles(folder, "*", options)) if (RomIdentifier.MayBeGame(file)) all.Add(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unreadable.Add(folder); }
        }
        string[] files = [.. all];
        for (int i = 0; i < files.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            string path = files[i];
            progress?.Report(new ScanProgress(i, files.Length, Path.GetFileName(path)));
            try
            {
                var info = new FileInfo(path);
                if (db.IsCurrent(path, info.Length, info.LastWriteTimeUtc.Ticks)) { found++; continue; }
                if (PackedGames.IsPacked(path) && db.WasPassedOver(path, info.Length, info.LastWriteTimeUtc.Ticks)) { skipped++; continue; }
                if (RomIdentifier.Identify(path, cancel) is not { } rom)
                {
                    if (PackedGames.IsPacked(path)) db.PassOver(path, info.Length, info.LastWriteTimeUtc.Ticks, null);
                    skipped++;
                    continue;
                }
                var facts = GameDatabase.Find(rom.System, rom.Keys);
                string title = facts is not null ? GameDatabase.DisplayTitle(facts.Name)
                    : !string.IsNullOrWhiteSpace(rom.EmbeddedTitle) ? rom.EmbeddedTitle
                    : GameDatabase.DisplayTitle(Path.GetFileNameWithoutExtension(path));
                db.Save(rom, path, info.Length, info.LastWriteTimeUtc.Ticks, title, facts);
                if (PackedGames.IsPacked(path) && db.Find(rom.Id)?.Path != path) db.PassOver(path, info.Length, info.LastWriteTimeUtc.Ticks, rom.Id);
                if (rom.EmbeddedIcon is { Length: > 0 } icon)
                    Core.Storage.AtomicFile.Write(Path.Combine(artFolder, rom.Id, "icon.png"), icon);
                found++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                unreadable.Add(path); // one bad file must never stop the rest
            }
        }
        foreach (var game in db.Games())
        {
            bool missing = !File.Exists(game.Path);
            if (missing != game.Missing) db.SetMissing(game.Id, missing);
        }
        progress?.Report(new ScanProgress(files.Length, files.Length, ""));
        return new ScanResult(found, skipped, unreadable);
    }, cancel);
}
