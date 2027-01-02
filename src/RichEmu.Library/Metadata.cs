using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RichEmu.Core;
using RichEmu.Core.Storage;

namespace RichEmu.Library;

public enum ArtKind { Box, Title, Screenshot }

/// <summary>Fetches artwork and descriptions. Sends only the game's public name, never anything about the person.</summary>
public sealed partial class MetadataService : IDisposable
{
    public const int MaxRequests = 4;
    private static readonly TimeSpan RetryMissingAfter = TimeSpan.FromDays(30);
    private static readonly Dictionary<SystemId, string> ThumbnailFolders = new()
    {
        [SystemId.Nes] = "Nintendo - Nintendo Entertainment System", [SystemId.Snes] = "Nintendo - Super Nintendo Entertainment System",
        [SystemId.Genesis] = "Sega - Mega Drive - Genesis", [SystemId.N64] = "Nintendo - Nintendo 64", [SystemId.Psp] = "Sony - PlayStation Portable",
        [SystemId.GameBoy] = "Nintendo - Game Boy", [SystemId.GameBoyColor] = "Nintendo - Game Boy Color", [SystemId.Gba] = "Nintendo - Game Boy Advance",
        [SystemId.Ds] = "Nintendo - Nintendo DS", [SystemId.Ps1] = "Sony - PlayStation", [SystemId.Saturn] = "Sega - Saturn",
        [SystemId.Dreamcast] = "Sega - Dreamcast", [SystemId.GameCube] = "Nintendo - GameCube", [SystemId.Xbox] = "Microsoft - Xbox",
        [SystemId.Vita] = "Sony - PlayStation Vita", [SystemId.Ps2] = "Sony - PlayStation 2", [SystemId.Ps3] = "Sony - PlayStation 3",
    };
    private static readonly string[] Regions = ["USA", "World", "USA, Europe", "Europe", "Japan, USA", "Japan"];

    private readonly HttpClient _http;
    private readonly string _artFolder;
    private readonly SemaphoreSlim _slots = new(MaxRequests);

    public MetadataService(string artFolder, string version, HttpMessageHandler? handler = null)
    {
        _artFolder = artFolder;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"RichEMU/{version}");
    }

    public string ArtPath(string gameId, ArtKind kind) => Path.Combine(_artFolder, gameId, kind.ToString().ToLowerInvariant() + ".png");

    /// <summary>The best picture already on disk, or null if the app should draw its own tile.</summary>
    public string? BestArt(string gameId)
    {
        string[] choices = [Path.Combine(_artFolder, gameId, "custom.png"), ArtPath(gameId, ArtKind.Box), Path.Combine(_artFolder, gameId, "icon.png"), ArtPath(gameId, ArtKind.Title)];
        return choices.FirstOrDefault(File.Exists);
    }

    public void RemoveCustomArt(string gameId) { string path = Path.Combine(_artFolder, gameId, "custom.png"); if (File.Exists(path)) File.Delete(path); }
    public void SetCustomArt(string gameId, byte[] image) => AtomicFile.Write(Path.Combine(_artFolder, gameId, "custom.png"), image);

    /// <summary>Forgets earlier "not found" answers, for when a match was corrected.</summary>
    public void Forget(string gameId)
    {
        string folder = Path.Combine(_artFolder, gameId);
        if (!Directory.Exists(folder)) return;
        foreach (var kind in Enum.GetValues<ArtKind>())
        {
            File.Delete(ArtPath(gameId, kind));
            File.Delete(Path.Combine(folder, kind + ".none"));
        }
        File.Delete(BoxAddressPath(gameId));
    }

    /// <summary>Fills in whatever is missing. Returns false if the network could not be reached.</summary>
    public async Task<bool> FetchAsync(Game game, LibraryDb db, CancellationToken cancel) =>
        await FetchEssentialsAsync(game, db, cancel) && await FetchArtAsync(game, ArtKind.Title, cancel) && await FetchArtAsync(game, ArtKind.Screenshot, cancel);

    /// <summary>Only what the shelf shows: the box and the description.</summary>
    public async Task<bool> FetchEssentialsAsync(Game game, LibraryDb db, CancellationToken cancel)
    {
        bool online = await FetchArtAsync(game, ArtKind.Box, cancel);
        if (game.Description.Length == 0 && game.DescriptionSource.Length == 0)
        {
            var (answer, text, source) = await FindDescriptionAsync(game.Title, cancel);
            online &= answer != Answer.Offline;
            if (answer == Answer.Found) db.SetDescription(game.Id, text, text.Length > 0 ? source : "none");
        }
        return online;
    }

    private async Task<bool> FetchArtAsync(Game game, ArtKind kind, CancellationToken cancel)
    {
        string path = ArtPath(game.Id, kind), none = Path.Combine(_artFolder, game.Id, kind + ".none");
        if (File.Exists(path) || game.DatabaseName.Length == 0) return true;
        if (File.Exists(none) && DateTime.UtcNow - File.GetLastWriteTimeUtc(none) < RetryMissingAfter) return true;
        var (online, url, data) = await FindArtAsync(game, kind, cancel);
        if (url is not null)
        {
            AtomicFile.Write(path, data!);
            if (kind == ArtKind.Box) AtomicFile.Write(BoxAddressPath(game.Id), Encoding.UTF8.GetBytes(url));
        }
        return online;
    }

    private string BoxAddressPath(string gameId) => Path.Combine(_artFolder, gameId, "box.url");

    /// <summary>Where the game's box art is on the web, for programs that fetch it themselves; null if there is none or it can't be reached.</summary>
    public async Task<string?> FindBoxAddressAsync(Game game, CancellationToken cancel)
    {
        string known = BoxAddressPath(game.Id), none = Path.Combine(_artFolder, game.Id, ArtKind.Box + ".none");
        if (File.Exists(known)) return await File.ReadAllTextAsync(known, cancel);
        if (game.DatabaseName.Length == 0 || File.Exists(none) && DateTime.UtcNow - File.GetLastWriteTimeUtc(none) < RetryMissingAfter) return null;
        var (_, url, _) = await FindArtAsync(game, ArtKind.Box, cancel);
        if (url is not null) AtomicFile.Write(known, Encoding.UTF8.GetBytes(url));
        return url;
    }

    /// <summary>Looks through the places a picture may be. Remembers when it is in none of them.</summary>
    private async Task<(bool Online, string? Url, byte[]? Data)> FindArtAsync(Game game, ArtKind kind, CancellationToken cancel)
    {
        string folder = kind switch { ArtKind.Box => "Named_Boxarts", ArtKind.Title => "Named_Titles", _ => "Named_Snaps" };
        string system = ThumbnailFolders[game.System];
        string main = $"https://raw.githubusercontent.com/libretro-thumbnails/{system.Replace(' ', '_')}/master/{folder}/";
        string backup = $"https://thumbnails.libretro.com/{Uri.EscapeDataString(system)}/{folder}/";
        string[] names = [.. ArtNames(game.DatabaseName)];
        foreach (string address in names.Select(n => main + Uri.EscapeDataString(n) + ".png").Append(backup + Uri.EscapeDataString(names[0]) + ".png"))
        {
            string url = address;
            var (answer, data) = await GetAsync(url, cancel);
            // Some entries only hold the name of another file that has the picture.
            if (data is { Length: > 4 and < 300 } && !IsPng(data) && Encoding.UTF8.GetString(data).Trim() is var other && other.EndsWith(".png") && !other.Contains('/'))
            {
                url = url[..(url.LastIndexOf('/') + 1)] + Uri.EscapeDataString(other);
                (answer, data) = await GetAsync(url, cancel);
            }
            if (answer == Answer.Offline) return (false, null, null);
            if (answer == Answer.Later) return (true, null, null); // leave no mark, so it is tried again another time
            if (data is not null && IsPng(data)) return (true, url, data);
        }
        AtomicFile.Write(Path.Combine(_artFolder, game.Id, kind + ".none"), []);
        return (true, null, null);
    }

    private static bool IsPng(byte[] data) => data.Length > 8 && data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G';

    /// <summary>The exact name first, then the same game without revision tags, then other regions.</summary>
    public static IEnumerable<string> ArtNames(string databaseName)
    {
        string Escape(string name) => Forbidden().Replace(name, "_");
        var names = new List<string> { databaseName };
        int tags = databaseName.IndexOf(" (", StringComparison.Ordinal);
        if (tags > 0)
        {
            string title = databaseName[..tags];
            var region = FirstTag().Match(databaseName);
            if (region.Success) names.Add($"{title} ({region.Groups[1].Value})");
            names.AddRange(Regions.Select(r => $"{title} ({r})"));
        }
        return names.Select(Escape).Distinct();
    }

    public async Task<(Answer Answer, string Text, string Source)> FindDescriptionAsync(string title, CancellationToken cancel)
    {
        foreach (string page in new[] { title, $"{title} (video game)" })
        {
            string url = "https://en.wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(page.Replace(' ', '_'));
            var (answer, data) = await GetAsync(url, cancel);
            if (answer != Answer.Found) return (answer, "", "");
            if (data is null) continue;
            try
            {
                using var json = JsonDocument.Parse(data);
                string Text(string name) => json.RootElement.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
                if (!Text("description").Contains("video game", StringComparison.OrdinalIgnoreCase) || Text("extract").Length == 0) continue;
                return (Answer.Found, Text("extract"), $"Wikipedia, \"{Text("title")}\", CC BY-SA 4.0");
            }
            catch (JsonException) { }
        }
        return (Answer.Found, "", "");
    }

    /// <summary>Found also covers "there is no such page", with no data.</summary>
    public enum Answer { Found, Later, Offline }

    private async Task<(Answer Answer, byte[]? Data)> GetAsync(string url, CancellationToken cancel)
    {
        await _slots.WaitAsync(cancel);
        try
        {
            using var response = await _http.GetAsync(url, cancel);
            if (response.StatusCode is HttpStatusCode.NotFound) return (Answer.Found, null);
            if (response.IsSuccessStatusCode) return (Answer.Found, await response.Content.ReadAsByteArrayAsync(cancel));
            // Asked to slow down: hold this slot for a moment, which slows everything else too.
            if (response.StatusCode is HttpStatusCode.TooManyRequests) await Task.Delay(TimeSpan.FromSeconds(5), cancel);
            return (Answer.Later, null);
        }
        catch (HttpRequestException) { return (Answer.Offline, null); }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { return (Answer.Later, null); }
        finally { _slots.Release(); }
    }

    public void Dispose() { _http.Dispose(); _slots.Dispose(); }

    [GeneratedRegex("[&*/:`<>?\\\\|\"]")] private static partial Regex Forbidden();
    [GeneratedRegex(@"\(([^)]*)\)")] private static partial Regex FirstTag();
}
