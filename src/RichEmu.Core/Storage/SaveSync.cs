using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RichEmu.Core.Storage;

public enum SyncOutcome
{
    Done,
    /// <summary>A game is running, or another copy of RichEMU is comparing. Nothing was changed; the next try catches up.</summary>
    Busy,
    /// <summary>The backup folder isn't there, for example because its drive is unplugged.</summary>
    FolderMissing,
}

/// <summary>A save that went on separately on two computers.</summary>
/// <param name="Choices">The different saves, each once. All of them stay in the backup folder, whichever is chosen.</param>
/// <param name="Here">The one in use on this computer, if it is among them.</param>
public sealed record SaveConflict(SaveUnit Unit, IReadOnlyList<SaveVersion> Choices, SaveVersion? Here);

public sealed record SyncReport(SyncOutcome Outcome, int Sent = 0, int Received = 0, IReadOnlyList<SaveConflict>? Conflicts = null, IReadOnlyList<string>? Problems = null)
{
    public IReadOnlyList<SaveConflict> Conflicts { get; init; } = Conflicts ?? [];
    /// <summary>The keys of saves that could not be read or written this time.</summary>
    public IReadOnlyList<string> Problems { get; init; } = Problems ?? [];
}

/// <summary>
/// Backs saves up to a folder and brings them to the person's other computers. Something else, such as OneDrive, carries the folder between them.
/// Nothing in this class may lose a save. These rules see to that:
/// a save is only replaced when exactly what is here is in a backup already; when two computers changed the same save, both are kept and the person chooses;
/// backups are never changed; a save that disappears here stays in the backups and on the other computers; and replacing one either finishes, if need be at the next start, or doesn't begin.
/// </summary>
public sealed class SaveSync(AppPaths paths, string folder)
{
    public const string FolderName = "RichEMU saves";
    /// <summary>How many backups to keep of each save, besides any that the person may still have to choose from.</summary>
    public const int Kept = 10, KeptLarge = 3;
    private const long Large = 8 << 20;
    private static readonly TimeSpan KeepUnchosen = TimeSpan.FromDays(30);
    private const string Manifest = "richemu-save.json", CardFormat = "card-format.bin", FilesFolder = "files/";

    /// <summary>What this computer's copy of a save was when it last matched a backup.</summary>
    private sealed record Base(string Id, int Step, string Content);
    private sealed record FileMark(string Name, long Size, long Modified);
    private sealed record Seen(List<FileMark> Files, string Content);
    private sealed class State
    {
        /// <summary>The backup folder that the rest is about.</summary>
        public string Folder { get; set; } = "";
        public Dictionary<string, Base> Saves { get; set; } = [];
        /// <summary>Spares reading every save each time.</summary>
        public Dictionary<string, Seen> Read { get; set; } = [];
    }
    private sealed record PackedFile(string Name, long Size, DateTime Modified, string Hash);
    private sealed record Packed(int Format, string Key, string Computer, List<PackedFile> Files);
    /// <summary>A save that is fully here and checked, and only has to be moved into place.</summary>
    private sealed record Arrival(string Folder, string Key, Base Base, List<string> Files);

    private readonly string _root = folder;
    private State _state = new();

    private static string StatePath(AppPaths paths) => Path.Combine(paths.Sync, "saves.json");
    private static string ArrivalPath(AppPaths paths) => Path.Combine(paths.Sync, "arrival.json");
    private static string IncomingFolder(AppPaths paths) => Path.Combine(paths.Sync, "incoming");

    // ---- what others use

    /// <summary>Compares every save, or those asked for, with the backup folder, and brings both up to date. Takes a while if saves have to be downloaded, so not for the window's own thread.</summary>
    public SyncReport Run(Func<SaveUnit, bool>? only = null, TimeSpan wait = default, CancellationToken cancel = default)
    {
        using var mine = SaveLock.ForSync(paths, wait);
        if (mine is null) return new(SyncOutcome.Busy);
        IReadOnlyList<SaveUnit> units;
        try
        {
            if (!Directory.Exists(_root)) return new(SyncOutcome.FolderMissing);
            if (!Open()) return new(SyncOutcome.Busy);
            units = Units();
        }
        catch (Exception e) when (IsExpected(e)) { return new(SyncOutcome.FolderMissing); }

        int sent = 0, received = 0;
        List<SaveConflict> conflicts = [];
        List<string> problems = [];
        foreach (var unit in units.Where(u => only?.Invoke(u) ?? true))
        {
            if (cancel.IsCancellationRequested) break;
            try
            {
                var step = Compare(unit, cancel);
                if (step is null) return new(SyncOutcome.Busy, sent, received, conflicts, problems);
                if (step.Sent) sent++;
                if (step.Received) received++;
                if (step.Conflict is { } conflict) conflicts.Add(conflict);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) when (IsExpected(e)) { problems.Add(unit.Key); }
        }
        try { Keep(); } catch (Exception e) when (IsExpected(e)) { } // the next time compares anew
        return new(SyncOutcome.Done, sent, received, conflicts, problems);
    }

    /// <summary>The backups of one save, newest first.</summary>
    public IReadOnlyList<SaveVersion> Versions(SaveUnit unit)
    {
        string place = PlaceOf(unit);
        if (!Directory.Exists(place)) return [];
        return [.. Directory.EnumerateFiles(place, "*.zip").Select(f => SaveVersion.Parse(Path.GetFileName(f))).OfType<SaveVersion>()
            .DistinctBy(v => v.Id).OrderByDescending(v => v.Step).ThenByDescending(v => v.Saved).ThenBy(v => v.Id, StringComparer.Ordinal)];
    }

    /// <summary>Every save that is here or in the backup folder.</summary>
    public IReadOnlyList<SaveUnit> Units()
    {
        var found = SaveUnit.Local(paths).ToDictionary(u => u.Key);
        foreach (string group in SaveUnit.Groups)
        {
            string shelf = Path.Combine(_root, group);
            if (!Directory.Exists(shelf)) continue;
            foreach (string place in Directory.EnumerateDirectories(shelf))
                if (SaveUnit.FromKey(paths, $"{group}/{Path.GetFileName(place)}") is { } unit) found.TryAdd(unit.Key, unit);
        }
        return [.. found.Values.OrderBy(u => u.Key, StringComparer.Ordinal)];
    }

    /// <summary>Goes on with the chosen save on every computer. The others stay in the backups. Returns false if that isn't possible right now; then nothing has changed.</summary>
    /// <param name="latestHere">If the choice is this computer's own save and that has changed since, take it as it is now.</param>
    public bool Use(SaveUnit unit, SaveVersion chosen, bool latestHere = false, CancellationToken cancel = default)
    {
        using var mine = SaveLock.ForSync(paths, TimeSpan.FromSeconds(10));
        if (mine is null || !Directory.Exists(_root) || !Open()) return false;
        try
        {
            bool isHere = _state.Saves.TryGetValue(unit.Key, out var before) && before.Content == chosen.Content;
            // First of all, what is here has to be in a backup.
            if (Compare(unit, cancel, receive: false) is null) return false;
            var versions = Versions(unit);
            if (latestHere && isHere) chosen = versions.FirstOrDefault(v => v.Id == _state.Saves[unit.Key].Id) ?? chosen;
            var newest = SaveVersion.Newest(versions);
            string? here = Look(unit)?.Content;
            if (here == chosen.Content && newest.All(v => v.Content == chosen.Content)) return true;

            var arrival = Fetch(unit, chosen, cancel);
            var next = SaveVersion.Create(Math.Max(chosen.Step, newest.Max(v => v.Step)) + 1, chosen.Saved, chosen.Content, newest.Select(v => v.Id)) with { Computer = chosen.Computer };
            string source = Path.Combine(PlaceOf(unit), chosen.FileName), target = Path.Combine(PlaceOf(unit), next.FileName);
            // The choice is recorded first. Should the rest fail, it is simply the newest backup, which the next comparison brings here.
            AtomicFile.Write(target, stream => { using var from = Read(source); from.CopyTo(stream); });
            var settled = new Base(next.Id, next.Step, next.Content);
            if (here == chosen.Content) { _state.Saves[unit.Key] = settled; Keep(); }
            else Receive(unit, arrival with { Base = settled }, here);
            return true;
        }
        catch (Exception e) when (IsExpected(e) || e is OperationCanceledException) { return false; }
    }

    /// <summary>Finishes replacing a save if that was cut short. False if it can't be finished yet; then no game may start, because its save could be half old and half new.</summary>
    public static bool FinishArrival(AppPaths paths)
    {
        if (!File.Exists(ArrivalPath(paths))) return true;
        using var mine = SaveLock.ForSync(paths, TimeSpan.FromSeconds(10));
        return mine is not null && new SaveSync(paths, "").Open();
    }

    // ---- comparing

    private sealed record Step(bool Sent = false, bool Received = false, SaveConflict? Conflict = null);
    private sealed record Found(string Content, DateTime Saved);

    /// <summary>Brings one save and its backups together. Null if a game is running.</summary>
    private Step? Compare(SaveUnit unit, CancellationToken cancel, bool receive = true)
    {
        Found? here;
        using (var still = SaveLock.ForChanges(paths))
        {
            if (still is null) return null;
            here = Look(unit);
        }
        var versions = Versions(unit);
        var newest = SaveVersion.Newest(versions);
        var last = _state.Saves.GetValueOrDefault(unit.Key);
        // Nothing is remembered, but what is here is a backup that is known: then this computer is at that point.
        if (last is null && here is not null && versions.FirstOrDefault(v => v.Content == here.Content) is { } known)
            _state.Saves[unit.Key] = last = new(known.Id, known.Step, known.Content);
        bool sent = false, received = false;
        string? wanted = null; // the newest backup to take over, if any

        bool IsNews(SaveVersion v) => last is null || v.Id != last.Id && v.Content != last.Content
            && (v.Follows(last.Id, versions) || v.Step > last.Step && versions.All(x => x.Id != last.Id)); // ours was cleared away as an old one

        if (here is null)
        {
            // With several to choose from, play goes on from one of them; the person can still choose.
            // A save that was here and is gone is not brought back by itself, nor deleted anywhere else.
            wanted = newest.FirstOrDefault(IsNews)?.Id;
        }
        else if (newest.FirstOrDefault(v => v.Content == here.Content) is { } same)
        {
            if (last?.Id != same.Id) _state.Saves[unit.Key] = new(same.Id, same.Step, same.Content);
        }
        else
        {
            var news = last is not null && last.Content == here.Content ? newest.Where(IsNews).ToList() : [];
            if (news.Count > 0)
            {
                if (news.DistinctBy(v => v.Content).Count() == 1) wanted = news[0].Id;
            }
            else
            {
                // It changed here, or isn't in this folder yet.
                var before = versions.Where(v => v.Id == last?.Id || newest.Contains(v) && v.Content == last?.Content).ToList();
                var parents = before.Select(v => v.Id).ToList();
                if (last is not null && !parents.Contains(last.Id)) parents.Insert(0, last.Id);
                int step = Math.Max(last?.Step ?? 0, before.Select(v => v.Step).DefaultIfEmpty(0).Max()) + 1;
                if (Send(unit, here, step, parents, cancel) is not { } version) return null;
                _state.Saves[unit.Key] = new(version.Id, version.Step, version.Content);
                Keep();
                (sent, versions) = (true, [version, .. versions]);
                newest = SaveVersion.Newest(versions);
            }
        }

        if (wanted is not null && receive)
        {
            var version = newest.First(v => v.Id == wanted);
            if (!Receive(unit, Fetch(unit, version, cancel), here?.Content)) return null;
            received = true;
        }
        if (newest.DistinctBy(v => v.Content).Count() > 1)
        {
            string? now = _state.Saves.GetValueOrDefault(unit.Key)?.Content;
            var choices = newest.DistinctBy(v => v.Content).ToList();
            return new(sent, received, new SaveConflict(unit, choices, choices.FirstOrDefault(v => v.Content == now)));
        }
        if (sent) ClearOld(unit, versions);
        return new(sent, received);
    }

    /// <summary>Deletes backups there are newer ones of. Only oldest first: a backup left without the ones that follow it would look like the newest.</summary>
    private void ClearOld(SaveUnit unit, IReadOnlyList<SaveVersion> versions)
    {
        string PathOf(SaveVersion v) => Path.Combine(PlaceOf(unit), v.FileName);
        try
        {
            var ordered = versions.OrderByDescending(v => v.Step).ToList();
            int keep = new FileInfo(PathOf(ordered[0])).Length > Large ? KeptLarge : Kept;
            var stay = SaveVersion.Newest(versions).Concat(ordered.Take(keep)).Select(v => v.Id).ToHashSet();
            // What wasn't chosen stays for a while, in case the choice was wrong.
            foreach (var settled in versions.Where(v => v.Parents.Count > 1))
                foreach (var option in versions.Where(v => settled.Parents.Contains(v.Id) && File.GetLastWriteTimeUtc(PathOf(settled)) > DateTime.UtcNow - KeepUnchosen)) stay.Add(option.Id);
            var left = versions.Select(v => v.Id).ToHashSet();
            foreach (var old in versions.Where(v => !stay.Contains(v.Id)).OrderBy(v => v.Step))
            {
                if (old.Parents.Any(left.Contains)) continue;
                File.Delete(PathOf(old));
                left.Remove(old.Id);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a few too many are kept
    }

    // ---- to the backup folder

    private SaveVersion? Send(SaveUnit unit, Found expected, int step, List<string> parents, CancellationToken cancel)
    {
        Directory.CreateDirectory(paths.Sync);
        string package = Path.Combine(paths.Sync, "outgoing.zip");
        try
        {
            string content;
            using (var still = SaveLock.ForChanges(paths))
            {
                if (still is null) return null;
                content = Pack(unit, package, cancel);
            }
            cancel.ThrowIfCancellationRequested();
            var version = SaveVersion.Create(step, expected.Saved, content, parents);
            string target = Path.Combine(PlaceOf(unit), version.FileName);
            AtomicFile.Write(target, stream => { using var from = File.OpenRead(package); from.CopyTo(stream); });
            // Believe only what can be read back.
            if (!Hash(target).SequenceEqual(Hash(package))) { File.Delete(target); throw new IOException("The backup was not written correctly."); }
            return version;
        }
        finally { File.Delete(package); }
    }

    /// <summary>Returns the checksum of what really went in.</summary>
    private static string Pack(SaveUnit unit, string package, CancellationToken cancel)
    {
        var files = new List<PackedFile>();
        using var zip = new ZipArchive(new FileStream(package, FileMode.Create, FileAccess.ReadWrite), ZipArchiveMode.Create);
        foreach (var (name, path) in unit.Files())
        {
            cancel.ThrowIfCancellationRequested();
            using var from = Read(path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            using (var to = zip.CreateEntry(FilesFolder + name, CompressionLevel.Fastest).Open())
            {
                var buffer = new byte[1 << 16];
                for (int n; (n = from.Read(buffer)) > 0; size += n) { hash.AppendData(buffer, 0, n); to.Write(buffer, 0, n); }
            }
            files.Add(new(name, size, File.GetLastWriteTimeUtc(path), Convert.ToHexStringLower(hash.GetHashAndReset())));
        }
        if (files.Count == 0) throw new IOException("The save is gone.");
        if (unit.CardFormat() is { } format) using (var to = zip.CreateEntry(CardFormat).Open()) to.Write(format);
        using (var to = zip.CreateEntry(Manifest).Open()) JsonSerializer.Serialize(to, new Packed(1, unit.Key, SaveVersion.ThisComputer, files));
        return ContentOf(files.Select(f => (f.Name, f.Size, f.Hash)));
    }

    // ---- from the backup folder

    /// <summary>Unpacks a backup next to the saves and checks every byte. Nothing in use is touched.</summary>
    private Arrival Fetch(SaveUnit unit, SaveVersion version, CancellationToken cancel)
    {
        string incoming = IncomingFolder(paths);
        if (Directory.Exists(incoming)) Directory.Delete(incoming, recursive: true);
        Directory.CreateDirectory(incoming);
        using var zip = new ZipArchive(Read(Path.Combine(PlaceOf(unit), version.FileName)), ZipArchiveMode.Read);
        Packed packed;
        using (var from = (zip.GetEntry(Manifest) ?? throw new InvalidDataException("This is no backup.")).Open())
            packed = JsonSerializer.Deserialize<Packed>(from) ?? throw new InvalidDataException("This is no backup.");
        if (packed.Format != 1 || packed.Key != unit.Key || packed.Files is not { Count: > 0 }) throw new InvalidDataException("This backup is for something else.");
        var found = new List<(string, long, string)>();
        for (int i = 0; i < packed.Files.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var file = packed.Files[i];
            if (file?.Name is null || unit.Target(file.Name) is null) throw new InvalidDataException("This backup holds a file that is no part of the save.");
            string path = Path.Combine(incoming, i.ToString());
            using (var from = (zip.GetEntry(FilesFolder + file.Name) ?? throw new InvalidDataException("This backup is incomplete.")).Open())
            using (var to = new FileStream(path, FileMode.Create, FileAccess.Write)) { from.CopyTo(to); to.Flush(flushToDisk: true); }
            File.SetLastWriteTimeUtc(path, file.Modified.Year is > 1980 and < 2100 ? file.Modified : version.Saved);
            found.Add((file.Name, new FileInfo(path).Length, Convert.ToHexStringLower(Hash(path))));
        }
        if (ContentOf(found) != version.Content) throw new InvalidDataException("This backup is damaged.");
        if (zip.GetEntry(CardFormat) is { } format)
        {
            using var from = format.Open();
            using var to = File.Create(Path.Combine(incoming, CardFormat));
            from.CopyTo(to);
        }
        return new Arrival(_state.Folder, unit.Key, new(version.Id, version.Step, version.Content), [.. packed.Files.Select(f => f.Name)]);
    }

    /// <summary>Puts a fetched save into place, provided that what is here is still what was compared. False if a game is running or the save has changed.</summary>
    private bool Receive(SaveUnit unit, Arrival arrival, string? expected)
    {
        using var still = SaveLock.ForChanges(paths);
        if (still is null || Look(unit)?.Content != expected) return false;
        AtomicFile.Write(ArrivalPath(paths), JsonSerializer.SerializeToUtf8Bytes(arrival)); // from here on it will be finished, if not now then later
        PutInPlace(unit, arrival);
        return true;
    }

    /// <summary>Can be repeated from any point where it was cut short.</summary>
    private void PutInPlace(SaveUnit unit, Arrival arrival)
    {
        string incoming = IncomingFolder(paths), format = Path.Combine(incoming, CardFormat);
        for (int i = 0; i < arrival.Files.Count; i++)
        {
            string from = Path.Combine(incoming, i.ToString()), to = unit.Target(arrival.Files[i])!;
            if (!File.Exists(from)) continue; // moved before the interruption
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            Patiently(() => File.Move(from, to, overwrite: true));
        }
        foreach (var (name, path) in unit.Files())
            if (!arrival.Files.Contains(name) && path == unit.Target(name)) Patiently(() => File.Delete(path));
        if (File.Exists(format)) unit.FormatCard(File.ReadAllBytes(format));
        _state.Saves[unit.Key] = arrival.Base;
        _state.Read.Remove(unit.Key);
        Keep();
        File.Delete(ArrivalPath(paths));
        Directory.Delete(incoming, recursive: true);
    }

    /// <summary>Virus scanners and search indexes hold new files for a moment.</summary>
    private static void Patiently(Action action)
    {
        for (int i = 0; ; i++)
        {
            try { action(); return; }
            catch (Exception e) when (i < 10 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(50); }
        }
    }

    // ---- what is here

    /// <summary>Reads what was last known, and finishes what was cut short. False if that isn't possible while a game runs.</summary>
    private bool Open()
    {
        try { _state = File.Exists(StatePath(paths)) ? JsonSerializer.Deserialize<State>(File.ReadAllBytes(StatePath(paths))) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { _state = new(); } // everything is compared anew, which is slower but safe
        if (File.Exists(ArrivalPath(paths)))
        {
            using var still = SaveLock.ForChanges(paths);
            if (still is null) return false;
            try
            {
                var arrival = JsonSerializer.Deserialize<Arrival>(File.ReadAllBytes(ArrivalPath(paths)));
                if (arrival is null || SaveUnit.FromKey(paths, arrival.Key) is not { } unit || arrival.Files.Any(f => unit.Target(f) is null)) File.Delete(ArrivalPath(paths));
                else if (Directory.Exists(IncomingFolder(paths))) PutInPlace(unit, arrival);
                else File.Delete(ArrivalPath(paths));
            }
            catch (JsonException) { File.Delete(ArrivalPath(paths)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        // What was compared with one folder says nothing about another.
        if (_root.Length > 0 && _state.Folder != _root) { _state.Folder = _root; _state.Saves.Clear(); Keep(); }
        return true;
    }

    private void Keep() => AtomicFile.Write(StatePath(paths), JsonSerializer.SerializeToUtf8Bytes(_state));

    /// <summary>The save as it is on this computer now.</summary>
    private Found? Look(SaveUnit unit)
    {
        var files = unit.Files();
        if (files.Count == 0) return null;
        var marks = files.Select(f => { var info = new FileInfo(f.Path); return new FileMark(f.Name, info.Length, info.LastWriteTimeUtc.Ticks); }).ToList();
        var saved = new DateTime(marks.Max(m => m.Modified), DateTimeKind.Utc);
        // A file written moments ago could change again within the same tick of the disk's clock.
        bool settled = DateTime.UtcNow - saved > TimeSpan.FromSeconds(3);
        if (settled && _state.Read.TryGetValue(unit.Key, out var seen) && seen.Files.SequenceEqual(marks)) return new(seen.Content, saved);
        string content = ContentOf(files.Select((f, i) => (f.Name, marks[i].Size, Convert.ToHexStringLower(Hash(f.Path)))));
        if (settled) _state.Read[unit.Key] = new(marks, content);
        return new(content, saved);
    }

    private static string ContentOf(IEnumerable<(string Name, long Size, string Hash)> files)
    {
        string list = string.Concat(files.OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => $"{f.Name}\n{f.Size}\n{f.Hash}\n"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(list)).AsSpan(0, 8));
    }

    private static byte[] Hash(string path) { using var file = Read(path); return SHA256.HashData(file); }
    private static FileStream Read(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    private string PlaceOf(SaveUnit unit) => Path.Combine(_root, Path.Combine(unit.Key.Split('/')));
    private static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or NotSupportedException;
}
