using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using RichEmu.Core;
using RichEmu.Library;

namespace RichEmu.App;

public enum FirmwareResult { Ready, Offline, Failed }

/// <summary>
/// Fetches the console files that may be downloaded: the system software of the PlayStation 3 and PS Vita from Sony's own server,
/// where Sony offers it to everyone, and OpenPS2BIOS, a free replacement for the PlayStation 2's BIOS, from its makers' releases.
/// The real BIOS of a PlayStation 2 or an Xbox is offered by nobody who may, so those only come from the person.
/// </summary>
public sealed partial class Firmware(string folder, HttpMessageHandler? handler = null) : IDisposable
{
    private const long Largest = 1L << 30;

    /// <param name="Mark">The eighth byte of the file, which tells the two consoles' files apart.</param>
    /// <param name="Page">Sony's own page, which links to the newest file.</param>
    /// <param name="Known">The link it had when this was written, for when the page can't be read.</param>
    private sealed record Source(string File, byte Mark, string Page, string Known);

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler()) { Timeout = Timeout.InfiniteTimeSpan };

    private static Source? For(SystemId system) => system switch
    {
        SystemId.Ps3 => new("PS3UPDAT.PUP", 0, "https://www.playstation.com/en-us/support/hardware/ps3/system-software/",
            "http://dus01.ps3.update.playstation.net/update/ps3/image/us/2026_0318_a2b60b6ac1d2e49e230144345616927c/PS3UPDAT.PUP"),
        SystemId.Vita => new("PSVUPDAT.PUP", 1, "https://www.playstation.com/en-us/support/hardware/psvita/system-software/",
            "http://dus01.psv.update.playstation.net/update/psv/image/2022_0209/rel_f2c7b12fe85496ec88a0391b514d6e3b/PSVUPDAT.PUP"),
        _ => null,
    };

    /// <summary>The fonts of the PS Vita, which only some games use. Sony has them on the same server, without a page of their own.</summary>
    private static readonly Source Fonts = new("PSP2UPDAT.PUP", 1, "", "http://dus01.psp2.update.playstation.net/update/psp2/image/2022_0209/sd_59dcf059d3328fb67be7e51f8aa33418/PSP2UPDAT.PUP");

    private const string OpenPs2Releases = "https://api.github.com/repos/TamaribaEmu/OpenPS2BIOS/releases/latest";

    /// <summary>The page about the file, for people who want to read it or its terms.</summary>
    public static string? Page(SystemId system) => system == SystemId.Ps2 ? "https://github.com/TamaribaEmu/OpenPS2BIOS" : For(system)?.Page;

    public static bool CanDownload(SystemId system) => system is SystemId.Ps2 or SystemId.Ps3 or SystemId.Vita;

    // The link names the file's MD5, and comes from Sony's page over a secure connection. That makes up for the file itself coming over a plain one.
    [GeneratedRegex(@"https?://[a-z0-9.]+\.update\.playstation\.net/[\w/]+[_/]([0-9a-f]{32})/(\w+\.PUP)")]
    private static partial Regex Link();

    /// <summary>Whether a game for this console can't start before its files are there.</summary>
    public bool Needed(SystemId system) => For(system) is { } source ? !Has(source) : BiosFiles.IsMissing(system, BiosFiles.Installed(folder));

    private bool Has(Source source)
    {
        try
        {
            if (!Directory.Exists(folder)) return false;
            return Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true })
                .Any(f => f.EndsWith(".pup", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(f).Equals(Fonts.File, StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length > 1 << 20 && IsFor(f, source));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsFor(string path, Source source)
    {
        Span<byte> start = stackalloc byte[8];
        using var file = File.OpenRead(path);
        return file.ReadAtLeast(start, 8, throwOnEndOfStream: false) == 8 && start[..5].SequenceEqual("SCEUF"u8) && start[7] == source.Mark;
    }

    private async Task<(string Address, string Md5)> FindAsync(Source source, CancellationToken cancel)
    {
        if (source.Page != "") try
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            patience.CancelAfter(TimeSpan.FromSeconds(15));
            string page = await _http.GetStringAsync(source.Page, patience.Token);
            if (Link().Matches(page).FirstOrDefault(m => m.Groups[2].Value == source.File) is { } found) return (found.Value, found.Groups[1].Value);
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
        return (source.Known, Link().Match(source.Known).Groups[1].Value);
    }

    /// <summary>The newest OpenPS2BIOS, with the SHA-256 that GitHub reports for it. Null if the answer isn't understood.</summary>
    private async Task<(string Address, string Sha256)?> FindOpenPs2Async(CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, OpenPs2Releases);
        request.Headers.UserAgent.ParseAdd("RichEMU"); // GitHub turns down requests without one
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _http.SendAsync(request, patience.Token);
        response.EnsureSuccessStatusCode();
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(patience.Token));
            foreach (var asset in json.RootElement.GetProperty("assets").EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "", digest = asset.GetProperty("digest").GetString() ?? "", address = asset.GetProperty("browser_download_url").GetString() ?? "";
                if (name.StartsWith("OpenPS2BIOS") && name.EndsWith(".bin") && digest.StartsWith("sha256:") && address.StartsWith("https://github.com/")) return (address, digest[7..].ToLowerInvariant());
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
        return null;
    }

    /// <summary>Downloads the file into the BIOS folder, where the emulator finds and installs it. Progress runs from 0 to 1.</summary>
    public async Task<FirmwareResult> DownloadAsync(SystemId system, IProgress<double>? progress, CancellationToken cancel)
    {
        if (system == SystemId.Ps2)
            return await FetchAsync(BiosFiles.OpenPs2, FindOpenPs2Async, HashAlgorithmName.SHA256, file => BiosFiles.Recognize(file)?.Kind == BiosKind.Ps2, progress, cancel);
        if (For(system) is not { } source) return FirmwareResult.Failed;
        Task<FirmwareResult> Sony(Source source) => FetchAsync(source.File, async c => await FindAsync(source, c), HashAlgorithmName.MD5, file => IsFor(file, source), progress, cancel);
        var result = await Sony(source);
        if (result == FirmwareResult.Ready && system == SystemId.Vita) await Sony(Fonts); // games start without them too
        return result;
    }

    private async Task<FirmwareResult> FetchAsync(string name, Func<CancellationToken, Task<(string Address, string Sum)?>> find, HashAlgorithmName kind, Func<string, bool> isRight, IProgress<double>? progress, CancellationToken cancel)
    {
        string part = Path.Combine(folder, name + ".part");
        try
        {
            Directory.CreateDirectory(folder);
            if (await find(cancel) is not var (address, sum)) return FirmwareResult.Failed;
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            patience.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, patience.Token);
            response.EnsureSuccessStatusCode();
            long size = response.Content.Headers.ContentLength ?? 0, done = 0;
            using var hash = IncrementalHash.CreateHash(kind);
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await using var stream = await response.Content.ReadAsStreamAsync(patience.Token);
                var buffer = new byte[1 << 17];
                while (true)
                {
                    patience.CancelAfter(TimeSpan.FromSeconds(30)); // only a connection that stands still is given up
                    int read = await stream.ReadAsync(buffer, patience.Token);
                    if (read == 0) break;
                    if ((done += read) > Largest) return FirmwareResult.Failed;
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancel);
                    if (size > 0) progress?.Report(Math.Min(1, (double)done / size));
                }
            }
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != sum || !isRight(part)) return FirmwareResult.Failed;
            File.Move(part, Path.Combine(folder, name), true);
            return FirmwareResult.Ready;
        }
        catch (HttpRequestException) { return FirmwareResult.Offline; }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return FirmwareResult.Offline; }
        catch (HttpIOException) { return FirmwareResult.Offline; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return FirmwareResult.Failed; }
        finally { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    public void Dispose() => _http.Dispose();
}
