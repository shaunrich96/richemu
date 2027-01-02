using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Library;

namespace RichEmu.App;

public enum PackSearch { Added, None, TooLarge, Offline, Busy, Failed }

/// <summary>Where a game's pack came from. Without a page, nobody had made one when RichEMU last looked.</summary>
public sealed record PackSource(string? Page, string? Author, DateTime Looked);

/// <summary>
/// Looks on GitHub, where many authors keep their texture packs, for one made for a game, and installs it from the author's own page.
/// Packs name the game by its number, so that is what is searched for. What is found only counts if its files are named the way the console's engine names textures.
/// </summary>
public sealed partial class TexturePackFinder(AppPaths paths, HttpMessageHandler? handler = null, TimeSpan? pause = null) : IDisposable
{
    private const string Api = "https://api.github.com/";
    private static readonly TimeSpan LookAgain = TimeSpan.FromDays(14), Stalled = TimeSpan.FromMinutes(1);
    private readonly HttpClient _http = Client(handler);
    private readonly TimeSpan _pause = pause ?? TimeSpan.FromSeconds(6.5); // GitHub allows ten searches a minute
    private DateTime _searched;

    /// <summary>When GitHub will answer again, after <see cref="PackSearch.Busy"/>.</summary>
    public DateTime Free { get; private set; }

    private static HttpClient Client(HttpMessageHandler? handler)
    {
        var http = new HttpClient(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RichEMU");
        return http;
    }

    private string SourceFile(Game game) => Path.Combine(paths.EngineFiles, "texture-sources", game.Id + ".json");

    public PackSource? Source(Game game)
    {
        try { return JsonSerializer.Deserialize<PackSource>(File.ReadAllText(SourceFile(game))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void Remember(Game game, PackSource source)
    {
        try { AtomicFile.Write(SourceFile(game), JsonSerializer.SerializeToUtf8Bytes(source)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Forgets where a pack came from, after it was deleted or replaced by hand.</summary>
    public void Forget(Game game)
    {
        try { File.Delete(SourceFile(game)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Whether there is a reason to look: the game has no pack, and nobody looked lately.</summary>
    public bool ShouldLook(Game game)
    {
        try { return TexturePacks.FolderFor(game, paths) is { } folder && !TexturePacks.Has(folder) && !(Source(game) is { Page: null } last && DateTime.UtcNow - last.Looked < LookAgain); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <param name="largest">In bytes. Larger packs are left alone.</param>
    /// <param name="spare">How much of the disk stays free.</param>
    /// <param name="progress">Told how many megabytes have arrived.</param>
    public async Task<PackSearch> GetAsync(Game game, long largest, long spare, IProgress<int>? progress, CancellationToken cancel)
    {
        if (TexturePacks.FolderFor(game, paths) is not { } folder) return PackSearch.None;
        string file = Path.Combine(paths.Cache, $"textures-{game.Id}.part");
        bool large = false;
        try
        {
            foreach (var repository in await SearchAsync(game, cancel))
            {
                if (await PackAsync(game, repository, cancel) is not { } pack) continue;
                Directory.CreateDirectory(paths.Cache);
                // The download and the unpacked files are on the disk together for a moment.
                long room = Math.Min(largest, (new DriveInfo(Path.GetFullPath(paths.Cache)).AvailableFreeSpace - spare) / 2);
                string download = file + (pack.Address.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ? ".7z" : ".zip");
                try
                {
                    if (pack.Size > room || !await DownloadAsync(pack.Address, download, room, progress, cancel)) { large = true; continue; }
                    int added = await Task.Run(() => TexturePacks.Fits(game, TexturePacks.Names(download)) ? TexturePacks.Add(game, folder, download, null, cancel) : 0, cancel);
                    if (added == 0) { TexturePacks.Remove(folder); continue; }
                    Remember(game, new(repository.Page, repository.Author, DateTime.UtcNow));
                    return PackSearch.Added;
                }
                catch (InvalidDataException) { TexturePacks.Remove(folder); } // damaged; maybe the next one is not
                catch { TexturePacks.Remove(folder); throw; } // half a pack would look like a whole one
                finally { File.Delete(download); }
            }
            if (large) return PackSearch.TooLarge;
            Remember(game, new(null, null, DateTime.UtcNow));
            return PackSearch.None;
        }
        catch (BusyException) { return PackSearch.Busy; }
        catch (Exception e) when (e is HttpRequestException or HttpIOException or TimeoutException) { return PackSearch.Offline; }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return PackSearch.Offline; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or NotSupportedException) { return PackSearch.Failed; }
    }

    private sealed record Repository(string Name, string Author, string Page, string Branch, string Words, bool Numbered);
    private sealed record Pack(string Address, long Size);
    private sealed class BusyException : Exception;

    private async Task<List<Repository>> SearchAsync(Game game, CancellationToken cancel)
    {
        List<Repository> found = [];
        // A Dreamcast game's number can be any short number, which says nothing by itself.
        if (game.System != SystemId.Dreamcast) found.AddRange(await AskAsync($"\"{TexturePacks.Number(game)}\" in:name,description,readme", true));
        string title = Plain(game.Title);
        if (title.Length > 2) found.AddRange((await AskAsync($"{title} texture in:name,description,topics", false)).Where(r => SameTitle(title, r.Words) && r.Words.Contains(" texture")));
        return [.. found.DistinctBy(r => r.Name)];

        async Task<IEnumerable<Repository>> AskAsync(string query, bool numbered)
        {
            var wait = _searched + _pause - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancel);
            _searched = DateTime.UtcNow;
            var answer = await ReadAsync($"search/repositories?per_page=5&q={Uri.EscapeDataString(query)}", cancel);
            return [.. answer!.Value.GetProperty("items").EnumerateArray().Select(r => new Repository(Text(r, "full_name"), Text(r.GetProperty("owner"), "login"), Text(r, "html_url"), Text(r, "default_branch"),
                " " + Plain($"{Text(r, "name")} {Text(r, "description")} {string.Join(' ', r.TryGetProperty("topics", out var topics) ? topics.EnumerateArray().Select(t => t.GetString()) : [])}"), numbered))
                .Where(r => RepositoryName().IsMatch(r.Name) && r.Page == "https://github.com/" + r.Name)];
        }
    }

    /// <summary>What to download from a repository: all of it if the textures lie in it openly, otherwise its newest release. Null if it is no pack for this game.</summary>
    private async Task<Pack?> PackAsync(Game game, Repository repository, CancellationToken cancel)
    {
        if (await ReadAsync($"repos/{repository.Name}/git/trees/{Uri.EscapeDataString(repository.Branch)}?recursive=1", cancel) is not { } tree) return null;
        var files = tree.GetProperty("tree").EnumerateArray().Where(f => Text(f, "type") == "blob").Select(f => (Name: Text(f, "path"), Size: f.TryGetProperty("size", out var size) ? size.GetInt64() : 0)).ToList();
        if (TexturePacks.Fits(game, [.. files.Select(f => f.Name)])) return new($"{Api}repos/{repository.Name}/zipball/{Uri.EscapeDataString(repository.Branch)}", files.Sum(f => f.Size));
        // Anything can mention a game's number. Without textures to see, it has to say that it is about them.
        if (!repository.Words.Contains(" texture") && !repository.Words.Contains(" hd ") || await ReadAsync($"repos/{repository.Name}/releases/latest", cancel) is not { } release) return null;
        string number = TexturePacks.Number(game);
        return release.GetProperty("assets").EnumerateArray().Select(a => (Name: Text(a, "name"), Pack: new Pack(Text(a, "browser_download_url"), a.GetProperty("size").GetInt64())))
            .Where(a => Path.GetExtension(a.Name).ToLowerInvariant() is ".zip" or ".7z" && a.Pack.Address.StartsWith($"https://github.com/{repository.Name}/releases/", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.Name.Contains(number, StringComparison.OrdinalIgnoreCase)).ThenByDescending(a => a.Pack.Size).Select(a => a.Pack).FirstOrDefault();
    }

    private static string Text(JsonElement of, string name) => of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    /// <summary>Null if there is no such thing.</summary>
    private async Task<JsonElement?> ReadAsync(string path, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Stalled);
        using var answer = await _http.GetAsync(Api + path, limit.Token);
        if (answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.UnavailableForLegalReasons) return null;
        if (answer.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            long reset = answer.Headers.TryGetValues("x-ratelimit-reset", out var at) && long.TryParse(at.First(), out long second) ? second : 0;
            var free = DateTime.UtcNow + (answer.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            if (reset > 0 && answer.Headers.RetryAfter is null) free = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(reset, 0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600)).UtcDateTime;
            Free = free;
            throw new BusyException();
        }
        answer.EnsureSuccessStatusCode();
        return await answer.Content.ReadFromJsonAsync<JsonElement>(limit.Token);
    }

    /// <summary>Returns false if there is more than there is room for.</summary>
    private async Task<bool> DownloadAsync(string address, string file, long room, IProgress<int>? progress, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Stalled);
        using var answer = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        answer.EnsureSuccessStatusCode();
        if (answer.Content.Headers.ContentLength > room) return false;
        await using var from = await answer.Content.ReadAsStreamAsync(limit.Token);
        await using var to = File.Create(file);
        var buffer = new byte[1 << 18];
        long done = 0;
        while (true)
        {
            limit.CancelAfter(Stalled);
            int count = await from.ReadAsync(buffer, limit.Token);
            if (count == 0) return true;
            if ((done += count) > room) return false;
            await to.WriteAsync(buffer.AsMemory(0, count), cancel);
            progress?.Report((int)(done >> 20));
        }
    }

    private static string Plain(string text) => Separators().Replace(text.ToLowerInvariant().Replace("'", "").Replace("’", ""), " ").Trim();

    /// <summary>Every word of the title is there, and no number that would make it a sequel.</summary>
    public static bool SameTitle(string title, string words)
    {
        static HashSet<string> Numbers(string text) => [.. text.Split(' ').Where(w => Sequel().IsMatch(w))];
        return (words + " ").Contains($" {title} ") && Numbers(words).IsSubsetOf(Numbers(title));
    }

    [GeneratedRegex("[^a-z0-9]+")] private static partial Regex Separators();
    [GeneratedRegex("^([2-9]|1[0-9]|ii|iii|iv|v|vi|vii|viii|ix|x)$")] private static partial Regex Sequel();
    [GeneratedRegex(@"^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$")] private static partial Regex RepositoryName();

    public void Dispose() => _http.Dispose();
}
